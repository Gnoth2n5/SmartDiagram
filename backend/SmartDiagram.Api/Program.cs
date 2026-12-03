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

app.MapFallbackToFile("index.html");

app.Run();

public sealed record ParseRequest(string? Sql, string? Dialect = "tsql", bool? IncludeCommentedBlocks = true);

public sealed record DetectDialectRequest(string? Sql);

public sealed record WorkspaceParseRequest(IReadOnlyList<WorkspaceFileInput>? Files);

public partial class Program { }
