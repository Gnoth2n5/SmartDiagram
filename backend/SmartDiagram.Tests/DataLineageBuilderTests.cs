using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class DataLineageBuilderTests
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
        throw new FileNotFoundException("procedure.sql not found");
    }

    [Fact]
    public void BuildLineage_OnRealProcedureSql_GroupsClustersAndTracesDataFlow()
    {
        var parser = new TSqlScriptDomParser();
        var doc = parser.Parse(LoadProcedureSql());

        Assert.NotNull(doc.Lineage);
        var lineage = doc.Lineage!;

        var clusterNames = lineage.Clusters.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Local DB", clusterNames);
        Assert.Contains("WVNDOOR", clusterNames);
        Assert.Contains("WVNFACESYNC", clusterNames);
        Assert.Contains("WVNCARD", clusterNames);
        Assert.Contains("WVNCAR", clusterNames);

        // Verify key flow: ww_hcm_currentemp_temp -> DSP_DL_MEMBERS_MID -> co_tempemployees -> co_employees
        bool HasEdge(string srcTable, string dstTable, TableOperation op)
        {
            return lineage.Edges.Any(e =>
            {
                var src = lineage.Tables.First(t => t.Id == e.SourceTableId);
                var dst = lineage.Tables.First(t => t.Id == e.TargetTableId);
                return string.Equals(src.TableName, srcTable, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(dst.TableName, dstTable, StringComparison.OrdinalIgnoreCase) &&
                       e.Operation == op;
            });
        }

        Assert.True(HasEdge("ww_hcm_currentemp_temp", "DSP_DL_MEMBERS_MID", TableOperation.Insert));
        Assert.True(HasEdge("DSP_DL_MEMBERS_MID", "co_tempemployees", TableOperation.Insert));
        Assert.True(HasEdge("co_tempemployees", "co_employees", TableOperation.Insert));
        Assert.True(HasEdge("co_tempemployees", "syn_emp_dev", TableOperation.Insert));
    }
}
