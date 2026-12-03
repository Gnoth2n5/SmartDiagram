using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.MySql;
using SmartDiagram.Core.Parsing.Oracle;
using SmartDiagram.Core.Parsing.PostgreSql;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class OracleAnonymousBlockAndIndirectLineageTests
{
    [Fact]
    public void OracleAnonymousBlock_ParsesAllStatementsAndBuildsConditionGuardLineage()
    {
        const string sql = """
            DECLARE
              v_order_id VARCHAR2(100) := 'ORD-1001';
              v_cnt1     NUMBER;
              v_cnt2     NUMBER;
              v_upd1     NUMBER;
              v_upd2     NUMBER;
            BEGIN
              IF v_order_id IS NULL OR TRIM(v_order_id) = '' THEN
                RAISE_APPLICATION_ERROR(-20001, 'order_id is required');
              END IF;

              SELECT count(*)
                INTO v_cnt1
                FROM app.orders a
               WHERE a.order_id = v_order_id
                 AND a.status = 'Open';

              SELECT count(*)
                INTO v_cnt2
                FROM app.shipments a
               WHERE a.order_id = v_order_id
                 AND a.status = 'Open';

              IF v_cnt1 = 1 AND v_cnt2 = 1 THEN
                UPDATE app.orders a
                   SET a.status = 'Pending'
                 WHERE a.order_id = v_order_id
                   AND a.status = 'Open';
                v_upd1 := SQL%ROWCOUNT;

                UPDATE app.shipments a
                   SET a.status = 'Assign'
                 WHERE a.order_id = v_order_id
                   AND a.status = 'Open';
                v_upd2 := SQL%ROWCOUNT;

                DBMS_OUTPUT.PUT_LINE('Updated orders: ' || v_upd1 || ', shipments: ' || v_upd2);
              ELSE
                DBMS_OUTPUT.PUT_LINE('Skipped');
              END IF;

            EXCEPTION
              WHEN OTHERS THEN
                DBMS_OUTPUT.PUT_LINE('Error: ' || SQLERRM);
            END;
            /
            """;

        var parser = new OraclePlSqlParser();
        var doc = parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var obj = Assert.Single(doc.Objects);
        Assert.Equal("AnonymousBlock", obj.Kind);

        Assert.Equal(2, doc.Nodes.Count(n => n.Kind == FlowNodeKind.Select));
        Assert.Equal(2, doc.Nodes.Count(n => n.Kind == FlowNodeKind.IfCondition));
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Throw);
        Assert.Equal(2, doc.Nodes.Count(n => n.Kind == FlowNodeKind.Update));
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Print);
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.CatchBlock);

        Assert.NotNull(doc.Lineage);
        var ordersTbl = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "orders");
        var shipmentsTbl = Assert.Single(doc.Lineage.Tables, t => t.TableName == "shipments");

        Assert.Equal(new[] { TableOperation.Read, TableOperation.Update }, ordersTbl.Operations);
        Assert.Equal(2, ordersTbl.ReferenceCount);
        Assert.Equal(new[] { TableOperation.Read, TableOperation.Update }, shipmentsTbl.Operations);
        Assert.Equal(2, shipmentsTbl.ReferenceCount);

        var guardEdges = doc.Lineage.Edges
            .Where(e => e.EdgeKind == LineageEdgeKind.ConditionGuard)
            .ToList();
        Assert.Equal(2, guardEdges.Count);

        var ordersToShipments = Assert.Single(guardEdges,
            e => e.SourceTableId == ordersTbl.Id && e.TargetTableId == shipmentsTbl.Id && e.Operation == TableOperation.Update);
        Assert.Contains("v_cnt1", ordersToShipments.ViaVariables!, StringComparer.OrdinalIgnoreCase);

        var shipmentsToOrders = Assert.Single(guardEdges,
            e => e.SourceTableId == shipmentsTbl.Id && e.TargetTableId == ordersTbl.Id && e.Operation == TableOperation.Update);
        Assert.Contains("v_cnt2", shipmentsToOrders.ViaVariables!, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OracleSelectIntoVariable_UsedInDownstreamUpdate_EmitsVariableDataEdge()
    {
        const string sql = """
            DECLARE
              v_rate NUMBER;
            BEGIN
              SELECT tax_rate INTO v_rate FROM app.tax_config WHERE region = 'APAC';
              UPDATE app.invoices SET tax = amount * v_rate WHERE region = 'APAC';
            END;
            """;

        var parser = new OraclePlSqlParser();
        var doc = parser.Parse(sql);

        Assert.NotNull(doc.Lineage);
        var srcTbl = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "tax_config");
        var dstTbl = Assert.Single(doc.Lineage.Tables, t => t.TableName == "invoices");

        var varEdge = Assert.Single(doc.Lineage.Edges,
            e => e.SourceTableId == srcTbl.Id &&
                 e.TargetTableId == dstTbl.Id &&
                 e.EdgeKind == LineageEdgeKind.VariableData &&
                 e.Operation == TableOperation.Update);
        Assert.Contains("v_rate", varEdge.ViaVariables!, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TSqlVariableAssignmentAndSelectIntoTemp_DistinguishesVariableDataFromDirectInsert()
    {
        const string sql = """
            CREATE PROCEDURE dbo.usp_SyncRates
            AS
            BEGIN
                DECLARE @rate DECIMAL(10, 4);
                SELECT @rate = RateValue FROM dbo.ExchangeRates WHERE Currency = 'USD';
                UPDATE dbo.OrderTotals SET RateApplied = @rate WHERE Currency = 'USD';

                SELECT OrderId, RateApplied INTO #tmpOrders FROM dbo.OrderTotals;
            END;
            """;

        var parser = new TSqlScriptDomParser();
        var doc = parser.Parse(sql);

        Assert.NotNull(doc.Lineage);
        var ratesTbl = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "ExchangeRates");
        var totalsTbl = Assert.Single(doc.Lineage.Tables, t => t.TableName == "OrderTotals");
        var tmpTbl = Assert.Single(doc.Lineage.Tables, t => t.TableName == "#tmpOrders");

        var varEdge = Assert.Single(doc.Lineage.Edges,
            e => e.SourceTableId == ratesTbl.Id &&
                 e.TargetTableId == totalsTbl.Id &&
                 e.EdgeKind == LineageEdgeKind.VariableData &&
                 e.Operation == TableOperation.Update);
        Assert.Contains("@rate", varEdge.ViaVariables!, StringComparer.OrdinalIgnoreCase);

        var tempInsertEdge = Assert.Single(doc.Lineage.Edges,
            e => e.SourceTableId == totalsTbl.Id &&
                 e.TargetTableId == tmpTbl.Id &&
                 e.Operation == TableOperation.Insert);
        Assert.Equal(LineageEdgeKind.Direct, tempInsertEdge.EdgeKind);
    }

    [Fact]
    public void AdHocMultiStatement_PostgreSqlAndMySql_PreservesSemicolonsAcrossStatements()
    {
        const string pgSql = """
            SELECT count(*) FROM public.accounts;
            UPDATE public.accounts SET active = true WHERE id = 1;
            """;
        var pgDoc = new PostgreSqlParser().Parse(pgSql);
        Assert.Contains(pgDoc.Nodes, n => n.Kind == FlowNodeKind.Select);
        Assert.Contains(pgDoc.Nodes, n => n.Kind == FlowNodeKind.Update);
        var pgAcct = Assert.Single(pgDoc.Lineage!.Tables, t => t.TableName == "accounts");
        Assert.Equal(new[] { TableOperation.Read, TableOperation.Update }, pgAcct.Operations);
        Assert.Equal(2, pgAcct.ReferenceCount);

        const string mySql = """
            SELECT count(*) FROM app_orders;
            UPDATE app_orders SET status = 'DONE' WHERE id = 1;
            """;
        var myDoc = new MySqlParser().Parse(mySql);
        Assert.Contains(myDoc.Nodes, n => n.Kind == FlowNodeKind.Select);
        Assert.Contains(myDoc.Nodes, n => n.Kind == FlowNodeKind.Update);
        var myOrd = Assert.Single(myDoc.Lineage!.Tables, t => t.TableName == "app_orders");
        Assert.Equal(new[] { TableOperation.Read, TableOperation.Update }, myOrd.Operations);
        Assert.Equal(2, myOrd.ReferenceCount);
    }

    [Fact]
    public void OracleExpressionWithDivisionSlash_DoesNotSplitStatement()
    {
        const string sql = """
            SELECT total_cost / total_qty AS unit_cost FROM app.metrics;
            UPDATE app.metrics SET processed = 1;
            """;

        var parser = new OraclePlSqlParser();
        var doc = parser.Parse(sql);

        Assert.Single(doc.Objects);
        var selectNode = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.Select);
        Assert.Contains("total_cost / total_qty", selectNode.SqlSnippet);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Update);
    }
}
