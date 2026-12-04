using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class DmlJoinGraphTests
{
    [Fact]
    public void UpdateAndDeleteWithTargetAlias_ResolvesPhysicalTargetAndExtractsSetColumns()
    {
        const string sql = """
            CREATE PROCEDURE dbo.P_SyncEmployees
            AS
            BEGIN
                UPDATE A
                SET A.status = B.status,
                    A.dept_name = C.descr
                FROM dbo.co_employees A
                INNER JOIN dbo.co_tempemployees B ON A.emp_id = B.emp_id
                LEFT JOIN dbo.departments C ON A.dept_id = C.dept_id;

                DELETE A
                FROM dbo.co_employees A
                INNER JOIN dbo.staging_resign B ON A.emp_id = B.emp_id;
            END;
            """;

        var parser = new TSqlScriptDomParser();
        var doc = parser.Parse(sql);

        Assert.NotNull(doc.JoinGraph);
        var jg = doc.JoinGraph!;

        // Must never emit phantom alias table "A"
        Assert.DoesNotContain(jg.Tables, t => string.Equals(t.TableName, "A", StringComparison.OrdinalIgnoreCase));

        var empTable = Assert.Single(jg.Tables, t => string.Equals(t.TableName, "co_employees", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(empTable.DmlOperations);
        Assert.Contains("update", empTable.DmlOperations!);
        Assert.Contains("delete", empTable.DmlOperations!);

        Assert.NotNull(jg.Branches);
        Assert.Equal(2, jg.Branches!.Count);
        Assert.Contains(jg.Branches, b => b.StatementKind == "update" && b.TargetTable == "co_employees");
        Assert.Contains(jg.Branches, b => b.StatementKind == "delete" && b.TargetTable == "co_employees");

        Assert.NotNull(jg.Projections);
        var updProj = Assert.Single(jg.Projections!, p => p.OperationKind == "update");
        Assert.Equal("dbo.co_employees", updProj.ViewName);
        Assert.Contains(updProj.Columns, c => c.OutputName == "status" && c.SourceTable == "co_tempemployees" && c.SourceColumn == "status");
        Assert.Contains(updProj.Columns, c => c.OutputName == "dept_name" && c.SourceTable == "departments" && c.SourceColumn == "descr");
    }

    [Fact]
    public void InsertWithDerivedTableUnionAndMerge_ExtractsDerivedJoinsAndDmlProjections()
    {
        const string sql = """
            CREATE PROCEDURE dbo.P_LoadSummary
            AS
            BEGIN
                INSERT INTO dbo.target_summary (emp_id, supv_lvl_id, dept_name)
                SELECT a.emp_id, sub.supv_lvl_id, dept.descr
                FROM dbo.emp_jobs a
                LEFT JOIN (
                    SELECT s.emp_id, s.supv_lvl_id
                    FROM dbo.emp_supervisors s
                    INNER JOIN (
                        SELECT emp_id, MAX(batch_id) AS batch_id
                        FROM dbo.emp_supervisors
                        GROUP BY emp_id
                    ) m ON s.emp_id = m.emp_id AND s.batch_id = m.batch_id
                ) sub ON a.emp_id = sub.emp_id
                LEFT JOIN (
                    SELECT dept_id, descr FROM dbo.org_local
                    UNION
                    SELECT dept_id, descr FROM dbo.org_global
                ) dept ON a.dept_id = dept.dept_id;

                MERGE INTO dbo.target_summary t
                USING dbo.emp_staging s ON t.emp_id = s.emp_id
                WHEN MATCHED THEN UPDATE SET t.dept_name = s.dept_name;
            END;
            """;

        var parser = new TSqlScriptDomParser();
        var doc = parser.Parse(sql);

        Assert.NotNull(doc.JoinGraph);
        var jg = doc.JoinGraph!;

        bool HasEdge(string left, string right, JoinEdgeKind kind, string col) =>
            jg.Edges.Any(e =>
                string.Equals(jg.Tables.First(t => t.Id == e.SourceTableId).TableName, left, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(jg.Tables.First(t => t.Id == e.TargetTableId).TableName, right, StringComparison.OrdinalIgnoreCase) &&
                e.JoinKind == kind &&
                e.ColumnPairs.Any(p =>
                    string.Equals(p.LeftColumn, col, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.RightColumn, col, StringComparison.OrdinalIgnoreCase)));

        Assert.True(HasEdge("emp_jobs", "emp_supervisors", JoinEdgeKind.Left, "emp_id"));
        Assert.True(HasEdge("emp_jobs", "org_local", JoinEdgeKind.Left, "dept_id"));
        Assert.True(HasEdge("emp_jobs", "org_global", JoinEdgeKind.Left, "dept_id"));
        Assert.True(HasEdge("emp_staging", "target_summary", JoinEdgeKind.Inner, "emp_id"));

        var insertProj = Assert.Single(jg.Projections!, p => p.OperationKind == "insert");
        Assert.Equal(3, insertProj.Columns.Count);
        Assert.Contains(insertProj.Columns, c => c.OutputName == "emp_id" && c.SourceTable == "emp_jobs");
        Assert.Contains(insertProj.Columns, c => c.OutputName == "supv_lvl_id" && c.SourceTable == "emp_supervisors");

        var mergeTarget = Assert.Single(jg.Tables, t => string.Equals(t.TableName, "target_summary", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("merge", mergeTarget.DmlOperations ?? Array.Empty<string>());
    }
}
