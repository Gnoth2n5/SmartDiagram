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
}
