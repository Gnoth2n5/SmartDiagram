using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class ProcedureSqlIntegrationTests
{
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
    public void ParseRealProcedureSql_SucceedsWithFullStructureAndZeroErrors()
    {
        var sql = LoadProcedureSql();
        var parser = new TSqlScriptDomParser();

        var doc = parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.True(doc.Metrics.ParseTimeMs < 2000, $"Expected fast parse, took {doc.Metrics.ParseTimeMs}ms");

        Assert.Contains(doc.Objects, o => o.Kind == "Procedure" && o.Name.Contains("P_EmpSyn_new_v250625", StringComparison.OrdinalIgnoreCase));

        var ifNodes = doc.Nodes.Where(n => n.Kind == FlowNodeKind.IfCondition).ToList();
        Assert.True(ifNodes.Count >= 2, $"Expected >= 2 IF nodes, got {ifNodes.Count}");

        var whileNodes = doc.Nodes.Where(n => n.Kind == FlowNodeKind.WhileCondition).ToList();
        Assert.Equal(2, whileNodes.Count);

        var execNode = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.Exec);
        Assert.Contains("P_EmpSyn_PlantControl_v25062501", execNode.Details?.ExecTarget ?? string.Empty);

        // Verify all 5 external servers/databases appear (4-part linked servers + 3-part cross-DB references)
        var externalQualifiers = doc.Tables
            .Select(t => t.Server ?? t.Database)
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("WVNDOOR", externalQualifiers);
        Assert.Contains("WVNFACESYNC", externalQualifiers);
        Assert.Contains("WVNFACE", externalQualifiers);
        Assert.Contains("WVNCARD", externalQualifiers);
        Assert.Contains("WVNCAR", externalQualifiers);

        // Verify alias target resolution: no DML node should report a 1-letter alias or 'emp' as its target table
        var bogusAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b", "c", "emp" };
        foreach (var dmlNode in doc.Nodes.Where(n => n.Kind is FlowNodeKind.Insert or FlowNodeKind.Update or FlowNodeKind.Delete))
        {
            Assert.NotNull(dmlNode.TargetTable);
            Assert.False(
                bogusAliases.Contains(dmlNode.TargetTable!.TableName),
                $"Node {dmlNode.Id} (line {dmlNode.Span.StartLine}) resolved target table to alias '{dmlNode.TargetTable.TableName}'");
        }

        // Verify commented-out legacy blocks (including lines 300-437) were detected
        Assert.NotEmpty(doc.CommentedBlocks);
        Assert.Contains(doc.CommentedBlocks, b => b.LineCount >= 100);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.CommentedBlock);
    }
}
