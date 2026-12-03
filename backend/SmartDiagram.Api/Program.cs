using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Json;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing;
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

public sealed record SampleSqlResponse(string Name, string Dialect, string Sql);

public partial class Program { }
