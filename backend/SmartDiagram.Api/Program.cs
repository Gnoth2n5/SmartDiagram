using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Json;
using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing;
using SmartDiagram.Core.Parsing.MySql;
using SmartDiagram.Core.Parsing.Oracle;
using SmartDiagram.Core.Parsing.PostgreSql;
using SmartDiagram.Core.Parsing.TSql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

builder.Services.AddSingleton<ISqlParser, TSqlScriptDomParser>();
builder.Services.AddSingleton<ISqlParser, PostgreSqlParser>();
builder.Services.AddSingleton<ISqlParser, MySqlParser>();
builder.Services.AddSingleton<ISqlParser, OraclePlSqlParser>();
builder.Services.AddSingleton<SqlParserRegistry>();

var app = builder.Build();

app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", timestamp = DateTimeOffset.UtcNow }));

app.MapGet("/api/dialects", (SqlParserRegistry registry) =>
{
    return Results.Ok(registry.ListDialects());
});

app.MapPost("/api/detect-dialect", (DetectDialectRequest request, SqlParserRegistry registry) =>
{
    var detected = registry.DetectDialect(request.Sql);
    return Results.Ok(new { dialect = detected });
});

app.MapGet("/api/sample", (IWebHostEnvironment env) =>
{
    var samplePath = FindSampleSqlPath(env.ContentRootPath);
    if (samplePath is null)
    {
        return Results.NotFound(new { error = "procedure.sql not found" });
    }

    var sql = File.ReadAllText(samplePath);
    return Results.Ok(new SampleSqlResponse("procedure.sql", "tsql", sql));
});

app.MapPost("/api/parse", (ParseRequest request, SqlParserRegistry registry) =>
{
    var parser = registry.Resolve(request.Dialect);
    if (parser is null)
    {
        return Results.BadRequest(new { error = $"Unsupported SQL dialect '{request.Dialect}'." });
    }

    var options = new ParseOptions(request.IncludeCommentedBlocks ?? true);
    var doc = parser.Parse(request.Sql ?? string.Empty, options);
    return Results.Ok(doc);
});

app.MapPost("/api/workspace/parse", (WorkspaceParseRequest request, SqlParserRegistry registry) =>
{
    var fileResults = new List<WorkspaceFileResult>();
    foreach (var file in request.Files ?? Array.Empty<WorkspaceFileInput>())
    {
        var parser = registry.Resolve(file.Dialect);
        if (parser is null)
        {
            return Results.BadRequest(new { error = $"Unsupported SQL dialect '{file.Dialect}' in file '{file.FileName}'." });
        }

        var doc = parser.Parse(file.Sql ?? string.Empty, new ParseOptions(IncludeCommentedBlocks: true));
        fileResults.Add(new WorkspaceFileResult(file.FileId, file.FileName, parser.Dialect, doc));
    }

    var links = CrossObjectLinker.Link(fileResults);
    var globalLineage = DataLineageBuilder.BuildGlobal(fileResults);
    return Results.Ok(new WorkspaceParseResult(fileResults, links, globalLineage));
});

app.MapGet("/api/sample-workspace", (IWebHostEnvironment env) =>
{
    var samplePath = FindSampleSqlPath(env.ContentRootPath);
    if (samplePath is null)
    {
        return Results.NotFound(new { error = "procedure.sql not found" });
    }

    var mainSql = File.ReadAllText(samplePath);
    var childProcSql = """
        CREATE PROCEDURE [dbo].[P_EmpSyn_PlantControl_v25062501]
        AS
        BEGIN
            -- Sync plant-specific face recognition access from as_para
            IF EXISTS (SELECT 1 FROM dbo.tmp_emp_dev WHERE status = 0 AND flag = 4)
            BEGIN
                INSERT INTO [WVNFACESYNC].[WVNFACESYNC].dbo.syn_emp_dev
                    (EmpNo, EmpCh, EmpStatus, Dev_Use, Dev_Type, ICNo, HireDate, ResignDate, InsertTime, sync_state)
                SELECT DISTINCT
                    a.EmpNo, a.ChName, '1', b.description, b.description,
                    a.ICNo, ISNULL(a.HireDate, GETDATE()), '2099-01-01', GETDATE(), 0
                FROM dbo.co_tempemployees a
                INNER JOIN dbo.as_para b ON a.PlantID = b.ParaValue AND b.ParaName = 'PlantFaceGroup'
                WHERE ISNULL(a.IsResign, '') = '';

                UPDATE dbo.tmp_emp_dev
                SET status = 7, processtime = GETDATE()
                WHERE status = 0 AND flag = 4;
            END
        END;
        """;

    var triggerSql = """
        CREATE TRIGGER [dbo].[TR_co_employees_Audit]
        ON [dbo].[co_employees]
        AFTER INSERT, UPDATE
        AS
        BEGIN
            INSERT INTO dbo.co_employees_audit (EmpNo, ICNo, ActionType, ChangedAt)
            SELECT
                i.EmpNo,
                i.ICNo,
                CASE WHEN d.EmpNo IS NULL THEN 'INSERT' ELSE 'UPDATE' END,
                GETDATE()
            FROM INSERTED i
            LEFT JOIN DELETED d ON i.EmpNo = d.EmpNo;
        END;
        """;

    var files = new List<WorkspaceFileInput>
    {
        new("tab-main", "P_EmpSyn_new_v250625.sql", "tsql", mainSql),
        new("tab-plant", "P_EmpSyn_PlantControl_v25062501.sql", "tsql", childProcSql),
        new("tab-trigger", "TR_co_employees_Audit.sql", "tsql", triggerSql),
    };

    return Results.Ok(new SampleWorkspaceResponse("Employee Sync Workspace", files));
});

app.MapFallbackToFile("index.html");

app.Run();

static string? FindSampleSqlPath(string contentRoot)
{
    var dir = new DirectoryInfo(contentRoot);
    while (dir is not null)
    {
        var candidate = Path.Combine(dir.FullName, "procedure.sql");
        if (File.Exists(candidate))
        {
            return candidate;
        }
        dir = dir.Parent;
    }

    var baseCandidate = Path.Combine(AppContext.BaseDirectory, "procedure.sql");
    return File.Exists(baseCandidate) ? baseCandidate : null;
}

public sealed record ParseRequest(string? Sql, string? Dialect = "tsql", bool? IncludeCommentedBlocks = true);

public sealed record DetectDialectRequest(string? Sql);

public sealed record WorkspaceParseRequest(IReadOnlyList<WorkspaceFileInput>? Files);

public sealed record SampleSqlResponse(string Name, string Dialect, string Sql);

public sealed record SampleWorkspaceResponse(string Name, IReadOnlyList<WorkspaceFileInput> Files);

public partial class Program { }
