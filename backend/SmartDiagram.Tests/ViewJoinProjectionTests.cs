using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.Oracle;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class ViewJoinProjectionTests
{
    [Fact]
    public void OracleViewWithNestedInlineViewsUnionAndNotExists_ExtractsAllTablesJoinsAndProjections()
    {
        const string sql = """
            CREATE OR REPLACE VIEW V_HOLD_REPORT
            (hold_type, order_no, part_no, geo, asn_date)
            AS
            SELECT "HOLDTYPE", a.mo "MO", "PN", "GEO", "ASN_DATE"
            FROM (
                SELECT hold.holdtype, hold.mo, ppu.pn, sh.region GEO, asn.createdate ASN_DATE
                FROM (
                    SELECT DECODE(L.mo, NULL, DECODE(L.usn, NULL, 'PN', 'USN'), 'MO') holdtype, L.mo, L.usn, L.pn, L.plant
                    FROM core_hold L
                    WHERE L.plant = 'P1'
                ) hold,
                ship_item ppu, deliv_hdr dh, asn_ctrl asn, sales_hdr sh
                WHERE hold.usn = ppu.usn(+)
                  AND hold.plant = ppu.plant(+)
                  AND ppu.plant = dh.plant(+)
                  AND ppu.dn = dh.dn(+)
                  AND dh.pack_no = asn.pack_no(+)
                  AND dh.so = sh.so(+)
                  AND NOT EXISTS (
                      SELECT 0 FROM deliv_hdr a, deliv_item b
                      WHERE a.plant = b.plant AND a.dn = b.dn AND b.pn = hold.pn
                  )
                UNION
                -- 2.0 CTO Flow
                SELECT hold.holdtype, hold.mo, ppu.pn, sh.region GEO, asn.createdate ASN_DATE
                FROM (
                    SELECT DECODE(L.mo, NULL, DECODE(L.usn, NULL, 'PN', 'USN'), 'MO') holdtype, L.mo, L.usn, L.pn, L.plant
                    FROM core_hold L
                    WHERE L.plant = 'P1'
                ) hold,
                sfc_pack ppu, deliv_hdr dh, asn_ctrl asn, sales_hdr sh
                WHERE hold.usn = ppu.usn
                  AND hold.plant = ppu.plant
                  AND ppu.so = dh.so(+)
                  AND dh.pack_no = asn.pack_no(+)
                  AND dh.so = sh.so(+)
            ) a, sfc_pack b, sfc_pack c
            WHERE a.usn = b.usn(+)
              AND a.mo = c.mo(+);
            """;

        var parser = new OraclePlSqlParser();
        var doc = parser.Parse(sql);

        // Flow should split wrapped UNION into 2 inner branches + 1 Outer SELECT node
        var selectNodes = doc.Nodes.Where(n => n.Kind == FlowNodeKind.Select).ToList();
        Assert.Equal(3, selectNodes.Count);
        Assert.Contains(selectNodes, n => n.Label.StartsWith("2.0 CTO Flow"));
        Assert.Contains(selectNodes, n => n.Label.StartsWith("Outer SELECT"));

        Assert.NotNull(doc.Lineage);
        var lineageTables = doc.Lineage!.Tables.Select(t => t.TableName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("core_hold", lineageTables);
        Assert.Contains("ship_item", lineageTables);
        Assert.Contains("sfc_pack", lineageTables);
        Assert.Contains("deliv_hdr", lineageTables);
        Assert.Contains("deliv_item", lineageTables);
        Assert.Contains("asn_ctrl", lineageTables);
        Assert.Contains("sales_hdr", lineageTables);

        Assert.NotNull(doc.JoinGraph);
        var jg = doc.JoinGraph!;

        bool HasJoin(string left, string right, JoinEdgeKind? kind = null, string? col = null)
        {
            return jg.Edges.Any(e =>
            {
                var s = jg.Tables.First(t => t.Id == e.SourceTableId).TableName;
                var d = jg.Tables.First(t => t.Id == e.TargetTableId).TableName;
                var matchTables = string.Equals(s, left, StringComparison.OrdinalIgnoreCase) &&
                                  string.Equals(d, right, StringComparison.OrdinalIgnoreCase);
                var matchKind = kind is null || e.JoinKind == kind.Value;
                var matchCol = col is null || e.ColumnPairs.Any(p =>
                    string.Equals(p.LeftColumn, col, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.RightColumn, col, StringComparison.OrdinalIgnoreCase));
                return matchTables && matchKind && matchCol;
            });
        }

        Assert.True(HasJoin("core_hold", "ship_item", JoinEdgeKind.Left, "usn"));
        Assert.True(HasJoin("ship_item", "deliv_hdr", JoinEdgeKind.Left, "dn"));
        Assert.True(HasJoin("deliv_hdr", "asn_ctrl", JoinEdgeKind.Left, "pack_no"));
        Assert.True(HasJoin("deliv_hdr", "sales_hdr", JoinEdgeKind.Left, "so"));
        Assert.True(HasJoin("deliv_hdr", "deliv_item", JoinEdgeKind.Inner, "dn"));
        Assert.True(HasJoin("core_hold", "sfc_pack", JoinEdgeKind.Left, "usn"));
        Assert.True(HasJoin("sfc_pack", "deliv_hdr", JoinEdgeKind.Left, "so"));

        // Inner subquery alias 'a, b' must never leak to outer 'WHERE a.usn = b.usn(+)'
        Assert.False(HasJoin("deliv_hdr", "deliv_item", col: "usn"));

        // Filter-subquery isolation & non-leaked aliases
        var coreHoldNode = Assert.Single(jg.Tables, t => t.TableName == "core_hold");
        var delivHdrNode = Assert.Single(jg.Tables, t => t.TableName == "deliv_hdr");
        var delivItemNode = Assert.Single(jg.Tables, t => t.TableName == "deliv_item");
        Assert.False(coreHoldNode.IsFilterOnly);
        Assert.DoesNotContain("a", coreHoldNode.Aliases, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("a", delivHdrNode.Aliases, StringComparer.OrdinalIgnoreCase);
        Assert.True(delivItemNode.IsFilterOnly);

        var filterEdge = Assert.Single(jg.Edges, e =>
            e.SourceTableId == delivHdrNode.Id && e.TargetTableId == delivItemNode.Id);
        Assert.True(filterEdge.IsFilterSubquery);

        // Branches metadata
        Assert.NotNull(jg.Branches);
        Assert.Equal(3, jg.Branches!.Count);

        // Verify View output column projections resolved through nested subqueries & view header
        Assert.NotNull(jg.Projections);
        var proj = Assert.Single(jg.Projections!, p => p.ViewName == "V_HOLD_REPORT");
        Assert.Equal(5, proj.Columns.Count);
        Assert.Equal(new[] { "hold_type", "order_no", "part_no", "geo", "asn_date" }, proj.Columns.Select(c => c.OutputName).ToArray());

        var holdTypeCol = proj.Columns.Single(c => c.OutputName == "hold_type");
        Assert.True(holdTypeCol.IsComputed);
        Assert.Contains("DECODE", holdTypeCol.Expression, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("core_hold", holdTypeCol.SourceTable, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("mo", holdTypeCol.SourceColumns!, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("usn", holdTypeCol.SourceColumns!, StringComparer.OrdinalIgnoreCase);

        var geoCol = proj.Columns.Single(c => c.OutputName == "geo");
        Assert.Equal("sales_hdr", geoCol.SourceTable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("region", geoCol.SourceColumn, StringComparer.OrdinalIgnoreCase);

        var asnCol = proj.Columns.Single(c => c.OutputName == "asn_date");
        Assert.Equal("asn_ctrl", asnCol.SourceTable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("createdate", asnCol.SourceColumn, StringComparer.OrdinalIgnoreCase);

        var salesJoinNode = Assert.Single(jg.Tables, t => t.TableName == "sales_hdr");
        Assert.Contains("region", salesJoinNode.SelectedColumns!, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(salesJoinNode.SelectedColumnMappings!,
            m => string.Equals(m.SourceColumn, "region", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(m.OutputName, "geo", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TSqlCreateViewWithColumnHeader_ExtractsProjectionsAndTableSelectedColumns()
    {
        const string sql = """
            CREATE VIEW dbo.v_OrderSummary (OrderNo, CustomerName, TotalAmt)
            AS
            SELECT o.OrderNumber, c.FullName, o.Amount
            FROM dbo.Orders o
            INNER JOIN dbo.Customers c ON o.CustomerId = c.Id;
            """;

        var parser = new TSqlScriptDomParser();
        var doc = parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.NotNull(doc.JoinGraph?.Projections);

        var proj = Assert.Single(doc.JoinGraph!.Projections!);
        Assert.Equal("dbo.v_OrderSummary", proj.ViewName);
        Assert.Equal(new[] { "OrderNo", "CustomerName", "TotalAmt" }, proj.Columns.Select(c => c.OutputName).ToArray());
        Assert.Equal("Orders", proj.Columns[0].SourceTable);
        Assert.Equal("OrderNumber", proj.Columns[0].SourceColumn);
        Assert.Equal("Customers", proj.Columns[1].SourceTable);
        Assert.Equal("FullName", proj.Columns[1].SourceColumn);

        var custNode = Assert.Single(doc.JoinGraph.Tables, t => t.TableName == "Customers");
        Assert.Contains("FullName", custNode.SelectedColumns!, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TSqlAndPostgreSqlViewWithCte_IncludesCteEndpointsJoinsAndViewProjectionSources()
    {
        const string tsql = """
            CREATE VIEW dbo.v_sales_summary AS
            WITH active_orders AS (
              SELECT o.order_id, o.customer_id, o.amount
              FROM dbo.orders o
              INNER JOIN dbo.order_status s ON o.status_id = s.id
              WHERE s.is_active = 1
            ),
            cust_totals AS (
              SELECT c.customer_id, c.name, SUM(ao.amount) AS total_amt
              FROM dbo.customers c
              LEFT JOIN active_orders ao ON c.customer_id = ao.customer_id
              GROUP BY c.customer_id, c.name
            )
            SELECT ct.customer_id, ct.name, ct.total_amt, r.region_name
            FROM cust_totals ct
            INNER JOIN dbo.regions r ON ct.customer_id = r.customer_id;
            """;

        var tsqlDoc = new TSqlScriptDomParser().Parse(tsql);
        Assert.Empty(tsqlDoc.Diagnostics);
        Assert.NotNull(tsqlDoc.JoinGraph);
        Assert.Contains(tsqlDoc.JoinGraph!.Tables, t => t.TableName == "active_orders" && t.IsCte);
        Assert.Contains(tsqlDoc.JoinGraph.Tables, t => t.TableName == "cust_totals" && t.IsCte);
        Assert.Contains(tsqlDoc.JoinGraph.Tables, t => t.TableName == "customers");
        Assert.Contains(tsqlDoc.JoinGraph.Tables, t => t.TableName == "regions");
        Assert.True(tsqlDoc.JoinGraph.Edges.Count >= 3);

        var tsqlProj = Assert.Single(tsqlDoc.JoinGraph.Projections!);
        Assert.Equal("dbo.v_sales_summary", tsqlProj.ViewName);
        Assert.Equal("cust_totals", tsqlProj.Columns[0].SourceTable);
        Assert.Equal("regions", tsqlProj.Columns[3].SourceTable);

        // Ensure Data Lineage still wires physical base tables into the View node
        var tsqlViewLin = Assert.Single(tsqlDoc.Lineage!.Tables, t => t.TableName == "v_sales_summary" && t.IsView);
        var custLin = Assert.Single(tsqlDoc.Lineage.Tables, t => t.TableName == "customers");
        Assert.Contains(tsqlDoc.Lineage.Edges, e => e.SourceTableId == custLin.Id && e.TargetTableId == tsqlViewLin.Id);

        const string pgsql = """
            CREATE OR REPLACE VIEW public.v_active_staff AS
            WITH base AS (
              SELECT e.id, e.dept_id
              FROM public.employees e
              INNER JOIN public.roles r ON e.role_id = r.id
            )
            SELECT b.id, d.name
            FROM base b
            JOIN public.departments d ON b.dept_id = d.id;
            """;

        var pgDoc = new SmartDiagram.Core.Parsing.PostgreSql.PostgreSqlParser().Parse(pgsql);
        Assert.Empty(pgDoc.Diagnostics);
        Assert.NotNull(pgDoc.JoinGraph);
        Assert.Contains(pgDoc.JoinGraph!.Tables, t => t.TableName == "base" && t.IsCte);
        Assert.Contains(pgDoc.JoinGraph.Tables, t => t.TableName == "departments");
        Assert.True(pgDoc.JoinGraph.Edges.Count >= 2);
        var pgProj = Assert.Single(pgDoc.JoinGraph.Projections!);
        Assert.Equal("base", pgProj.Columns[0].SourceTable);
        Assert.Equal("departments", pgProj.Columns[1].SourceTable);
    }
}
