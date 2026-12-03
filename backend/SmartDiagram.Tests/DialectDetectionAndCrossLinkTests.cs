using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing;
using SmartDiagram.Core.Parsing.MySql;
using SmartDiagram.Core.Parsing.Oracle;
using SmartDiagram.Core.Parsing.PostgreSql;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class DialectDetectionAndCrossLinkTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    [Fact]
    public async Task DialectsEndpoint_ListsAllFourSqlDialects()
    {
        var client = factory.CreateClient();
        var dialects = await client.GetFromJsonAsync<List<SqlDialectDescriptor>>("/api/dialects", JsonOpts);

        Assert.NotNull(dialects);
        Assert.Contains(dialects!, d => d.Id == "tsql" && d.Available);
        Assert.Contains(dialects!, d => d.Id == "pgsql" && d.Available);
        Assert.Contains(dialects!, d => d.Id == "mysql" && d.Available);
        Assert.Contains(dialects!, d => d.Id == "oracle" && d.Available);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.P1 AS BEGIN DECLARE @x INT = 1; END", "tsql")]
    [InlineData("CREATE FUNCTION fn() RETURNS VOID AS $$ BEGIN RAISE NOTICE 'hi'; END $$ LANGUAGE plpgsql;", "pgsql")]
    [InlineData("DELIMITER // CREATE PROCEDURE sp() BEGIN DECLARE EXIT HANDLER FOR SQLEXCEPTION ROLLBACK; END //", "mysql")]
    [InlineData("CREATE OR REPLACE PACKAGE BODY PKG IS PROCEDURE P IS BEGIN DBMS_OUTPUT.PUT_LINE('x'); END; END;", "oracle")]
    public void DetectDialect_IdentifiesCorrectDialect(string sql, string expected)
    {
        var registry = new SqlParserRegistry([
            new TSqlScriptDomParser(),
            new PostgreSqlParser(),
            new MySqlParser(),
            new OraclePlSqlParser()
        ]);

        Assert.Equal(expected, registry.DetectDialect(sql));
    }

    [Fact]
    public void CrossObjectLinker_WorksForPostgreSqlAndMySqlRoutines()
    {
        var pg = new PostgreSqlParser();
        var my = new MySqlParser();

        var pgCaller = pg.Parse("CREATE PROCEDURE public.p_main() LANGUAGE plpgsql AS $$ BEGIN CALL public.p_sub(); END $$;");
        var pgCallee = pg.Parse("CREATE PROCEDURE public.p_sub() LANGUAGE plpgsql AS $$ BEGIN INSERT INTO public.t1 VALUES (1); END $$;");

        var pgLinks = CrossObjectLinker.Link([
            new("f1", "main.sql", "pgsql", pgCaller),
            new("f2", "sub.sql", "pgsql", pgCallee)
        ]);
        Assert.Contains(pgLinks, l => l.Kind == CrossObjectLinkKind.ExecCall && l.TargetFileId == "f2");

        var myCaller = my.Parse("DELIMITER // CREATE PROCEDURE sp_a() BEGIN CALL sp_b(); END //");
        var myCallee = my.Parse("DELIMITER // CREATE PROCEDURE sp_b() BEGIN UPDATE t2 SET c=1; END //");
        var myLinks = CrossObjectLinker.Link([
            new("m1", "a.sql", "mysql", myCaller),
            new("m2", "b.sql", "mysql", myCallee)
        ]);
        Assert.Contains(myLinks, l => l.Kind == CrossObjectLinkKind.ExecCall && l.TargetFileId == "m2");
    }
}
