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

    [Fact]
    public async Task HealthAndDialectsAndSample_ReturnOk()
    {
        var client = factory.CreateClient();

        var health = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var dialects = await client.GetFromJsonAsync<List<SqlDialectDescriptor>>("/api/dialects", JsonOpts);
        Assert.NotNull(dialects);
        Assert.Contains(dialects!, d => d.Id == "tsql" && d.Available);

        var sample = await client.GetFromJsonAsync<SampleSqlResponse>("/api/sample", JsonOpts);
        Assert.NotNull(sample);
        Assert.Equal("procedure.sql", sample!.Name);
        Assert.Contains("P_EmpSyn_new_v250625", sample.Sql);

        var parseResp = await client.PostAsJsonAsync("/api/parse", new ParseRequest(sample.Sql, "tsql"));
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
    public async Task SampleWorkspaceAndWorkspaceParse_LinkExecAndTrigger()
    {
        var client = factory.CreateClient();
        var sampleWs = await client.GetFromJsonAsync<SampleWorkspaceResponse>("/api/sample-workspace", JsonOpts);
        Assert.NotNull(sampleWs);
        Assert.Equal(3, sampleWs!.Files.Count);

        var parseResp = await client.PostAsJsonAsync("/api/workspace/parse", new WorkspaceParseRequest(sampleWs.Files));
        Assert.Equal(HttpStatusCode.OK, parseResp.StatusCode);

        var wsResult = await parseResp.Content.ReadFromJsonAsync<WorkspaceParseResult>(JsonOpts);
        Assert.NotNull(wsResult);
        Assert.Equal(3, wsResult!.Files.Count);
        Assert.Contains(wsResult.Links, l => l.Kind == CrossObjectLinkKind.ExecCall && l.TargetObjectName.Contains("P_EmpSyn_PlantControl_v25062501"));
        Assert.Contains(wsResult.Links, l => l.Kind == CrossObjectLinkKind.TriggerFire && l.TargetObjectName.Contains("TR_co_employees_Audit"));
        Assert.True(wsResult.GlobalLineage.Clusters.Count >= 5);
    }
}
