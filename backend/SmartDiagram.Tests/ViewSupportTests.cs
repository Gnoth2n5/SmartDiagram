using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing;
using SmartDiagram.Core.Parsing.MySql;
using SmartDiagram.Core.Parsing.Oracle;
using SmartDiagram.Core.Parsing.PostgreSql;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class ViewSupportTests
{
    [Fact]
    public void TSqlCreateOrAlterView_WithCteUnionAllAndLinkedServer_BuildsFlowAndLineage()
    {
        const string sql = """
            CREATE OR ALTER VIEW [dbo].[v_EmployeeConsolidated]
            AS
            WITH ActiveLocal AS (
                SELECT EmpNo, FullName, DeptId
                FROM dbo.co_employees
                WHERE IsActive = 1
            ),
            ActiveWithDept AS (
                SELECT a.EmpNo, a.FullName, d.DeptName
                FROM ActiveLocal a
                INNER JOIN dbo.Departments d ON a.DeptId = d.DeptId
            )
            SELECT EmpNo, FullName, DeptName, 'LOCAL' AS SourceSystem
            FROM ActiveWithDept
            UNION ALL
            SELECT EmpNo, ChName AS FullName, DeptName, 'HR_LINKED' AS SourceSystem
            FROM [HR_SRV].[HR_DB].dbo.hr_external_employees
            WHERE Status = 'ACTIVE';
            """;

        var parser = new TSqlScriptDomParser();
        var doc = parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var viewObj = Assert.Single(doc.Objects);
        Assert.Equal("View", viewObj.Kind);
        Assert.Equal("dbo.v_EmployeeConsolidated", viewObj.Name);

        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Start && n.Label.Contains("VIEW dbo.v_EmployeeConsolidated"));
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Select && n.Label == "CTE ActiveLocal");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Select && n.Label == "CTE ActiveWithDept");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Select && n.Label.StartsWith("Branch 1"));
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Select && n.Label.StartsWith("Branch 2"));

        // Verify CTE dependency edge: ActiveLocal -> ActiveWithDept
        var cte1 = doc.Nodes.Single(n => n.Label == "CTE ActiveLocal");
        var cte2 = doc.Nodes.Single(n => n.Label == "CTE ActiveWithDept");
        Assert.Contains(doc.Edges, e => e.Source == cte1.Id && e.Target == cte2.Id);

        // Verify Data Lineage: base tables + linked server flow INTO the View node
        Assert.NotNull(doc.Lineage);
        var viewLineageNode = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "v_EmployeeConsolidated");
        Assert.True(viewLineageNode.IsView);

        var empTable = Assert.Single(doc.Lineage.Tables, t => t.TableName == "co_employees");
        var extTable = Assert.Single(doc.Lineage.Tables, t => t.TableName == "hr_external_employees" && t.Server == "HR_SRV");
        Assert.Contains(doc.Lineage.Edges, e => e.SourceTableId == empTable.Id && e.TargetTableId == viewLineageNode.Id);
        Assert.Contains(doc.Lineage.Edges, e => e.SourceTableId == extTable.Id && e.TargetTableId == viewLineageNode.Id);
    }

    [Fact]
    public void CrossObjectLinker_LinksProcedureToViewAndChainsGlobalLineage()
    {
        const string procSql = """
            CREATE PROCEDURE dbo.usp_SyncFromView
            AS
            BEGIN
                INSERT INTO dbo.Orders_Summary (EmpNo, DeptName)
                SELECT EmpNo, DeptName
                FROM dbo.v_EmployeeConsolidated;
            END;
            """;

        const string viewSql = """
            ALTER VIEW dbo.v_EmployeeConsolidated
            AS
            SELECT e.EmpNo, d.DeptName
            FROM dbo.co_employees e
            INNER JOIN dbo.Departments d ON e.DeptId = d.DeptId;
            """;

        var parser = new TSqlScriptDomParser();
        var procDoc = parser.Parse(procSql);
        var viewDoc = parser.Parse(viewSql);

        var files = new List<WorkspaceFileResult>
        {
            new("tab-proc", "usp_SyncFromView.sql", "tsql", procDoc),
            new("tab-view", "v_EmployeeConsolidated.sql", "tsql", viewDoc),
        };

        var links = CrossObjectLinker.Link(files);
        var viewLink = Assert.Single(links, l => l.Kind == CrossObjectLinkKind.ViewRef);
        Assert.Equal("tab-proc", viewLink.SourceFileId);
        Assert.Equal("tab-view", viewLink.TargetFileId);
        Assert.Equal("dbo.v_EmployeeConsolidated", viewLink.TargetObjectName);

        var global = DataLineageBuilder.BuildGlobal(files);
        var emp = Assert.Single(global.Tables, t => t.TableName == "co_employees");
        var vw = Assert.Single(global.Tables, t => t.TableName == "v_EmployeeConsolidated");
        var summary = Assert.Single(global.Tables, t => t.TableName == "Orders_Summary");

        Assert.True(vw.IsView);
        Assert.Contains(global.Edges, e => e.SourceTableId == emp.Id && e.TargetTableId == vw.Id);
        Assert.Contains(global.Edges, e => e.SourceTableId == vw.Id && e.TargetTableId == summary.Id && e.Operation == TableOperation.Insert);
    }

    [Fact]
    public void MultiDialectParsers_PostgreSqlMySqlOracle_ParseViewsCorrectly()
    {
        // PostgreSQL normal view + materialized view
        const string pgSql = """
            CREATE OR REPLACE VIEW public.v_active_staff AS
            WITH base AS (SELECT id, dept_id FROM public.employees WHERE active = true)
            SELECT b.id, d.name FROM base b JOIN public.departments d ON b.dept_id = d.id;

            CREATE MATERIALIZED VIEW analytics.mv_daily_orders AS
            SELECT order_date, COUNT(*) AS cnt FROM public.orders GROUP BY order_date;
            """;
        var pgDoc = new PostgreSqlParser().Parse(pgSql);
        Assert.Empty(pgDoc.Diagnostics);
        Assert.Equal(2, pgDoc.Objects.Count(o => o.Kind == "View"));
        Assert.Contains(pgDoc.Lineage!.Tables, t => t.TableName == "v_active_staff" && t.IsView);
        Assert.Contains(pgDoc.Lineage!.Tables, t => t.TableName == "mv_daily_orders" && t.IsView);

        // MySQL view
        const string mysqlSql = """
            CREATE OR REPLACE VIEW `v_order_totals` AS
            SELECT o.id, c.name FROM `orders` o LEFT JOIN `customers` c ON o.customer_id = c.id;
            """;
        var myDoc = new MySqlParser().Parse(mysqlSql);
        Assert.Empty(myDoc.Diagnostics);
        Assert.Contains(myDoc.Objects, o => o.Kind == "View" && o.Name == "v_order_totals");
        Assert.Contains(myDoc.Lineage!.Tables, t => t.TableName == "v_order_totals" && t.IsView);

        // Oracle view with DBLink
        const string oraSql = """
            CREATE OR REPLACE FORCE VIEW HR.V_EMP_SYNC AS
            SELECT e.emp_id, r.dept_code
            FROM hr_employees e
            JOIN hr_remote_depts@ERP_DBLINK r ON e.dept_id = r.dept_id;
            """;
        var oraDoc = new OraclePlSqlParser().Parse(oraSql);
        Assert.Empty(oraDoc.Diagnostics);
        Assert.Contains(oraDoc.Objects, o => o.Kind == "View" && o.Name == "HR.V_EMP_SYNC");
        Assert.Contains(oraDoc.Lineage!.Tables, t => t.TableName == "V_EMP_SYNC" && t.IsView);
        Assert.Contains(oraDoc.Lineage!.Tables, t => t.TableName == "hr_remote_depts" && t.Server == "ERP_DBLINK");
    }

    [Fact]
    public void OracleClassicView_WithWrappedParensCommaFromAndOuterJoinPlus_ParsesAllTablesAndJoins()
    {
        const string sql = """
            CREATE OR REPLACE VIEW V_ORDER_REPORT AS
            (
                SELECT DISTINCT
                    a.id,
                    DECODE(a.flag, 1, 'Y', 'N') AS flag_label,
                    c.item_name,
                    d.country_name
                FROM
                    ORD_HDR a,
                    ORD_LINE b,
                    schema1.ITEM_MSTR c,
                    schema2.COUNTRY d
                WHERE
                    a.id = b.id
                    AND b.item_id = c.id
                    AND a.country = d.code(+)
                    AND a.created_at >= SYSDATE - 365
            );
            """;

        var registry = new SqlParserRegistry([new OraclePlSqlParser(), new TSqlScriptDomParser()]);
        Assert.Equal("oracle", registry.DetectDialect(sql));

        var doc = registry.Resolve("oracle")!.Parse(sql);
        Assert.Empty(doc.Diagnostics);

        var obj = Assert.Single(doc.Objects);
        Assert.Equal("View", obj.Kind);
        Assert.Equal("V_ORDER_REPORT", obj.Name);

        var selectNode = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.Select);
        Assert.Contains("LEFT JOIN (+) schema2.COUNTRY d", selectNode.Details!.Joins);
        Assert.Contains(selectNode.Details.Joins, j => j.StartsWith("INNER JOIN (WHERE)", StringComparison.Ordinal));

        Assert.NotNull(doc.Lineage);
        var vw = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "V_ORDER_REPORT" && t.IsView);
        foreach (var srcName in new[] { "ORD_HDR", "ORD_LINE", "ITEM_MSTR", "COUNTRY" })
        {
            var src = Assert.Single(doc.Lineage.Tables, t => t.TableName == srcName);
            Assert.Contains(doc.Lineage.Edges, e => e.SourceTableId == src.Id && e.TargetTableId == vw.Id);
        }

        // Verify JoinGraph for Oracle classic WHERE & (+) outer joins
        Assert.NotNull(doc.JoinGraph);
        Assert.Equal(4, doc.JoinGraph!.Tables.Count);
        var ordHdr = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "ORD_HDR");
        var ordLine = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "ORD_LINE");
        var itemMstr = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "ITEM_MSTR");
        var country = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "COUNTRY");

        Assert.Contains("a", ordHdr.Aliases);
        Assert.Contains("d", country.Aliases);
        Assert.Contains("code", country.JoinColumns);

        Assert.Contains(doc.JoinGraph.Edges, e =>
            e.SourceTableId == ordHdr.Id &&
            e.TargetTableId == ordLine.Id &&
            e.JoinKind == JoinEdgeKind.Inner &&
            e.ColumnPairs.Any(p => p.LeftColumn == "id" && p.RightColumn == "id"));

        Assert.Contains(doc.JoinGraph.Edges, e =>
            e.SourceTableId == ordLine.Id &&
            e.TargetTableId == itemMstr.Id &&
            e.JoinKind == JoinEdgeKind.Inner &&
            e.ColumnPairs.Any(p => p.LeftColumn == "item_id" && p.RightColumn == "id"));

        Assert.Contains(doc.JoinGraph.Edges, e =>
            e.SourceTableId == ordHdr.Id &&
            e.TargetTableId == country.Id &&
            e.JoinKind == JoinEdgeKind.Left &&
            e.IsOracleOuterPlus &&
            e.ColumnPairs.Any(p => p.LeftColumn == "country" && p.RightColumn == "code"));
    }

    [Fact]
    public void TSqlJoinGraph_ExtractsExplicitInnerAndLeftJoinKeyColumns()
    {
        const string sql = """
            CREATE PROCEDURE dbo.usp_BuildOrderSummary
            AS
            BEGIN
                SELECT o.OrderId, c.CustomerName, w.WarehouseName
                FROM dbo.Orders o
                INNER JOIN dbo.Customers c ON o.CustomerId = c.Id
                LEFT JOIN dbo.Warehouses w ON o.PlantId = w.PlantId AND o.WhCode = w.Code;
            END;
            """;

        var doc = new TSqlScriptDomParser().Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.NotNull(doc.JoinGraph);
        Assert.Equal(3, doc.JoinGraph!.Tables.Count);
        var orders = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "Orders");
        var customers = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "Customers");
        var warehouses = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "Warehouses");

        Assert.Contains(doc.JoinGraph.Edges, e =>
            e.SourceTableId == orders.Id &&
            e.TargetTableId == customers.Id &&
            e.JoinKind == JoinEdgeKind.Inner &&
            e.ColumnPairs.Any(p => p.LeftColumn == "CustomerId" && p.RightColumn == "Id"));

        Assert.Contains(doc.JoinGraph.Edges, e =>
            e.SourceTableId == orders.Id &&
            e.TargetTableId == warehouses.Id &&
            e.JoinKind == JoinEdgeKind.Left &&
            e.ColumnPairs.Count == 2);
    }
}
