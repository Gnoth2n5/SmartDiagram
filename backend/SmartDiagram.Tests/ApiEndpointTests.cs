using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing;

namespace SmartDiagram.Tests;

public class ApiEndpointTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static string LoadProcedureSql()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "procedure.sql");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }
            var movedCandidate = Path.Combine(dir.FullName, "SQL-Test", "t-sql_procedure.sql");
            if (File.Exists(movedCandidate))
            {
                return File.ReadAllText(movedCandidate);
            }
            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate procedure.sql in repository hierarchy.");
    }

    [Fact]
    public async Task HealthAndDialectsAndParse_ReturnOk()
    {
        var client = factory.CreateClient();

        var health = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var dialects = await client.GetFromJsonAsync<List<SqlDialectDescriptor>>("/api/dialects", JsonOpts);
        Assert.NotNull(dialects);
        Assert.Contains(dialects!, d => d.Id == "tsql" && d.Available);

        var sql = LoadProcedureSql();
        var parseResp = await client.PostAsJsonAsync("/api/parse", new ParseRequest(sql, "tsql"));
        Assert.Equal(HttpStatusCode.OK, parseResp.StatusCode);

        var doc = await parseResp.Content.ReadFromJsonAsync<FlowGraphDocument>(JsonOpts);
        Assert.NotNull(doc);
        Assert.Empty(doc!.Diagnostics);
        Assert.True(doc.Nodes.Count > 30);
    }

    [Fact]
    public async Task Parse_WithUnknownDialect_ReturnsBadRequest()
    {
        var client = factory.CreateClient();
        var resp = await client.PostAsJsonAsync("/api/parse", new ParseRequest("SELECT 1", "cobol"));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task WorkspaceParse_LinksExecAndTriggerAndBuildsGlobalLineage()
    {
        var client = factory.CreateClient();
        var mainSql = LoadProcedureSql();
        const string childProcSql = """
            CREATE PROCEDURE [dbo].[P_EmpSyn_PlantControl_v25062501]
            AS
            BEGIN
                IF EXISTS (SELECT 1 FROM dbo.tmp_emp_dev WHERE status = 0 AND flag = 4)
                BEGIN
                    INSERT INTO [WVNFACESYNC].[WVNFACESYNC].dbo.syn_emp_dev (EmpNo, EmpStatus)
                    SELECT a.EmpNo, '1' FROM dbo.co_tempemployees a;
                END
            END;
            """;
        const string triggerSql = """
            CREATE TRIGGER [dbo].[TR_co_employees_Audit]
            ON [dbo].[co_employees]
            AFTER INSERT, UPDATE
            AS
            BEGIN
                INSERT INTO dbo.co_employees_audit (EmpNo, ActionType)
                SELECT i.EmpNo, CASE WHEN d.EmpNo IS NULL THEN 'INSERT' ELSE 'UPDATE' END
                FROM INSERTED i LEFT JOIN DELETED d ON i.EmpNo = d.EmpNo;
            END;
            """;

        var files = new List<WorkspaceFileInput>
        {
            new("tab-main", "P_EmpSyn_new_v250625.sql", "tsql", mainSql),
            new("tab-plant", "P_EmpSyn_PlantControl_v25062501.sql", "tsql", childProcSql),
            new("tab-trigger", "TR_co_employees_Audit.sql", "tsql", triggerSql),
        };

        var parseResp = await client.PostAsJsonAsync("/api/workspace/parse", new WorkspaceParseRequest(files));
        Assert.Equal(HttpStatusCode.OK, parseResp.StatusCode);

        var wsResult = await parseResp.Content.ReadFromJsonAsync<WorkspaceParseResult>(JsonOpts);
        Assert.NotNull(wsResult);
        Assert.Equal(3, wsResult!.Files.Count);
        Assert.Contains(wsResult.Links, l => l.Kind == CrossObjectLinkKind.ExecCall && l.TargetObjectName.Contains("P_EmpSyn_PlantControl_v25062501"));
        Assert.Contains(wsResult.Links, l => l.Kind == CrossObjectLinkKind.TriggerFire && l.TargetObjectName.Contains("TR_co_employees_Audit"));
        Assert.True(wsResult.GlobalLineage.Clusters.Count >= 5);
    }
}
