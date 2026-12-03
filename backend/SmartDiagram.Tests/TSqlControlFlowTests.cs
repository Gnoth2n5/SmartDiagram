using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class TSqlControlFlowTests
{
    private readonly TSqlScriptDomParser _parser = new();

    [Fact]
    public void If_ElseIf_Else_CreatesDecisionAndConverges()
    {
        const string sql = """
            CREATE PROCEDURE dbo.TestIf
            AS
            BEGIN
                IF @x > 0
                BEGIN
                    INSERT INTO dbo.Logs(Msg) VALUES('pos');
                    UPDATE dbo.Stats SET Hits = Hits + 1;
                END
                ELSE IF @x = 0
                BEGIN
                    PRINT 'zero';
                END
                ELSE
                BEGIN
                    DELETE FROM dbo.TempErrors WHERE Id = 1;
                END
                SELECT 1;
            END
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var ifNodes = doc.Nodes.Where(n => n.Kind == FlowNodeKind.IfCondition).ToList();
        Assert.Equal(2, ifNodes.Count);

        var firstIf = ifNodes[0];
        var outgoing = doc.Edges.Where(e => e.Source == firstIf.Id).ToList();
        Assert.Contains(outgoing, e => e.Kind == FlowEdgeKind.TrueBranch && e.Label == "True");
        Assert.Contains(outgoing, e => e.Kind == FlowEdgeKind.FalseBranch && e.Label == "False");

        var selectNode = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Select);
        var incomingToSelect = doc.Edges.Where(e => e.Target == selectNode.Id).ToList();
        Assert.Equal(3, incomingToSelect.Count); // True branch, Else-If True branch, Else branch
    }

    [Fact]
    public void While_WithBreakAndContinue_WiresLoopBackAndBreakExit()
    {
        const string sql = """
            CREATE PROCEDURE dbo.TestWhile
            AS
            BEGIN
                WHILE @i < 10
                BEGIN
                    IF @i = 5
                        BREAK;
                    IF @i = 2
                        CONTINUE;
                    SET @i = @i + 1;
                END
                INSERT INTO dbo.DoneLog(DoneAt) VALUES(GETDATE());
            END
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var whileNode = doc.Nodes.Single(n => n.Kind == FlowNodeKind.WhileCondition);
        var whileGroup = doc.Groups.Single(g => g.Kind == FlowGroupKind.WhileLoop);
        Assert.Equal(whileGroup.Id, whileNode.ParentGroupId);

        // Normal SET and CONTINUE both loop back to WHILE
        var loopBacks = doc.Edges.Where(e => e.Target == whileNode.Id && e.Kind == FlowEdgeKind.LoopBack).ToList();
        Assert.Equal(2, loopBacks.Count);

        // Both WHILE Done and BREAK connect to DoneLog insert
        var doneInsert = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Insert);
        var incomingDone = doc.Edges.Where(e => e.Target == doneInsert.Id).ToList();
        Assert.Contains(incomingDone, e => e.Source == whileNode.Id && e.Kind == FlowEdgeKind.FalseBranch);
        Assert.Contains(incomingDone, e => e.Kind == FlowEdgeKind.BreakExit);
    }

    [Fact]
    public void TryCatch_WiresCatchBranchAndConverges()
    {
        const string sql = """
            CREATE PROCEDURE dbo.TestTryCatch
            AS
            BEGIN
                BEGIN TRY
                    BEGIN TRANSACTION;
                    INSERT INTO dbo.Orders(Id) VALUES(1);
                    COMMIT TRANSACTION;
                END TRY
                BEGIN CATCH
                    ROLLBACK TRANSACTION;
                    INSERT INTO dbo.ErrorLog(Err) VALUES('failed');
                END CATCH
                PRINT 'after';
            END
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.TryBlock);
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.CatchBlock);
        Assert.Contains(doc.Edges, e => e.Kind == FlowEdgeKind.CatchBranch && e.Label == "On Error");

        var afterPrint = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Print);
        var incomingAfter = doc.Edges.Where(e => e.Target == afterPrint.Id).ToList();
        Assert.Equal(2, incomingAfter.Count);
    }

    [Fact]
    public void ReturnStatement_WiresToEndWithoutFallthrough()
    {
        const string sql = """
            CREATE PROCEDURE dbo.TestReturn
            AS
            BEGIN
                IF @bad = 1
                BEGIN
                    RETURN -1;
                END
                INSERT INTO dbo.Audit(Ok) VALUES(1);
            END
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var retNode = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Return);
        var endNode = doc.Nodes.Single(n => n.Kind == FlowNodeKind.End);

        var retEdges = doc.Edges.Where(e => e.Source == retNode.Id).ToList();
        Assert.Single(retEdges);
        Assert.Equal(endNode.Id, retEdges[0].Target);
        Assert.Equal(FlowEdgeKind.ReturnExit, retEdges[0].Kind);
    }

    [Fact]
    public void CreateTrigger_DetectsTargetTableAndVirtualInsertedDeletedTables()
    {
        const string sql = """
            CREATE TRIGGER dbo.TR_Employees_Audit
            ON dbo.co_employees
            AFTER INSERT, UPDATE
            AS
            BEGIN
                INSERT INTO dbo.co_employees_his(EmpNo, ActionType)
                SELECT i.EmpNo, CASE WHEN d.EmpNo IS NULL THEN 'INS' ELSE 'UPD' END
                FROM INSERTED i
                LEFT JOIN DELETED d ON i.EmpNo = d.EmpNo;
            END
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var triggerEntry = doc.Nodes.Single(n => n.Kind == FlowNodeKind.TriggerEntry);
        Assert.Equal("dbo.co_employees", triggerEntry.Details?.TriggerTable);
        Assert.Contains("INSERT", triggerEntry.Details!.TriggerEvents!);
        Assert.Contains("UPDATE", triggerEntry.Details!.TriggerEvents!);

        var insNode = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Insert);
        Assert.Contains(insNode.Tables, t => t.TableName == "INSERTED" && t.IsVirtualTriggerTable);
        Assert.Contains(insNode.Tables, t => t.TableName == "DELETED" && t.IsVirtualTriggerTable);
    }

    [Fact]
    public void UpdateAndDeleteWithAlias_ResolvesActualFourPartTargetTable()
    {
        const string sql = """
            UPDATE A
            SET A.ICNO = B.ICNo, A.TranTime = GETDATE()
            FROM [WVNDOOR].[WIN-PAK PRO].DBO.co_employees A
            INNER JOIN dbo.co_tempemployees B ON A.EMPNO = B.EMPNO;

            DELETE d
            FROM [WVNFACESYNC].[WVNFACESYNC].dbo.co_employees d
            INNER JOIN dbo.co_tempemployees t ON d.EmpNo = t.EmpNo;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var upd = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Update);
        Assert.NotNull(upd.TargetTable);
        Assert.Equal("WVNDOOR", upd.TargetTable!.Server);
        Assert.Equal("WIN-PAK PRO", upd.TargetTable.Database);
        Assert.Equal("DBO", upd.TargetTable.Schema);
        Assert.Equal("co_employees", upd.TargetTable.TableName);
        Assert.DoesNotContain(upd.Tables, t => string.Equals(t.TableName, "A", StringComparison.OrdinalIgnoreCase));

        var del = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Delete);
        Assert.NotNull(del.TargetTable);
        Assert.Equal("WVNFACESYNC", del.TargetTable!.Server);
        Assert.Equal("co_employees", del.TargetTable.TableName);
        Assert.DoesNotContain(del.Tables, t => string.Equals(t.TableName, "d", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MergeAndCteAndTempTable_ExtractsCorrectRoles()
    {
        const string sql = """
            CREATE TABLE #Staging (Id INT);
            WITH ActiveSrc AS (SELECT Id FROM dbo.SourceTbl)
            MERGE INTO dbo.TargetTbl AS T
            USING ActiveSrc AS S ON T.Id = S.Id
            WHEN MATCHED THEN UPDATE SET T.Id = S.Id;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var ddl = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Ddl);
        Assert.Contains(ddl.Tables, t => t.TableName == "#Staging" && t.IsTempTable);

        var merge = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Merge);
        Assert.Equal("TargetTbl", merge.TargetTable?.TableName);
        Assert.Contains(merge.Tables, t => t.TableName == "ActiveSrc" && t.IsCte);
        Assert.Contains(merge.Tables, t => t.TableName == "SourceTbl" && t.Operation == TableOperation.Read);
    }

    [Fact]
    public void ExecProcedureAndDynamicSql_DetectsTargetsAndWarning()
    {
        const string sql = """
            EXEC dbo.P_EmpSyn_PlantControl_v25062501;
            EXEC(@dynamicSql);
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var execNodes = doc.Nodes.Where(n => n.Kind == FlowNodeKind.Exec).ToList();
        Assert.Equal(2, execNodes.Count);
        Assert.Equal("dbo.P_EmpSyn_PlantControl_v25062501", execNodes[0].Details?.ExecTarget);
        Assert.False(execNodes[0].Details?.IsDynamicSql);
        Assert.True(execNodes[1].Details?.IsDynamicSql);
    }

    [Fact]
    public void AdHocSqlBatch_ParsesWithoutCreateProcedure()
    {
        const string sql = """
            INSERT INTO dbo.Staging(Id) SELECT Id FROM dbo.RawInput;
            IF EXISTS (SELECT 1 FROM dbo.Staging)
                UPDATE dbo.Staging SET Processed = 1;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Objects, o => o.Kind == "Batch");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Insert);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.IfCondition);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Update);
    }

    [Fact]
    public void SyntaxError_ReturnsLineAndColumnDiagnostics()
    {
        const string sql = """
            CREATE PROCEDURE dbo.BadProc
            AS
            BEGIN
                SELECT FROM WHERE
            END
            """;

        var doc = _parser.Parse(sql);

        Assert.NotEmpty(doc.Diagnostics);
        Assert.All(doc.Diagnostics, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.True(d.Line >= 1);
            Assert.True(d.Column >= 1);
        });
    }

    [Fact]
    public void UpdateWithAlias_ShadowedInWhereSubquery_ResolvesOuterFromTarget()
    {
        const string sql = """
            UPDATE b
            SET b.PlantID = a.plant, b.LaborType = a.labor_type
            FROM dbo.SrcEmp a
            INNER JOIN dbo.TargetEmp b ON a.emplid = b.EmpNo
            WHERE batch_id IN (
                SELECT MAX(batch_id) FROM dbo.SrcEmp b
            ) AND plant IS NOT NULL;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var upd = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Update);
        Assert.NotNull(upd.TargetTable);
        Assert.Equal("TargetEmp", upd.TargetTable!.TableName);
        Assert.Equal(TableOperation.Update, upd.TargetTable.Operation);

        Assert.Contains(upd.Tables, t => t.TableName == "SrcEmp" && t.Operation == TableOperation.Read);
        Assert.DoesNotContain(upd.Tables, t => t.TableName == "SrcEmp" && t.Operation == TableOperation.Update);

        Assert.NotNull(doc.Lineage);
        var srcTbl = doc.Lineage!.Tables.Single(t => t.TableName == "SrcEmp");
        var dstTbl = doc.Lineage.Tables.Single(t => t.TableName == "TargetEmp");
        Assert.Contains(doc.Lineage.Edges, e =>
            e.SourceTableId == srcTbl.Id &&
            e.TargetTableId == dstTbl.Id &&
            e.Operation == TableOperation.Update);
        Assert.True(srcTbl.SelfOperations is null || srcTbl.SelfOperations.Count == 0);
    }

    [Fact]
    public void SelfReferencingUpdate_MarksSelfOperationsInLineage()
    {
        const string sql = """
            UPDATE a
            SET a.Status = 1
            FROM dbo.Orders a
            INNER JOIN dbo.Orders b ON a.ParentId = b.Id;

            UPDATE dbo.Orders
            SET Status = 2
            WHERE Id IN (SELECT Id FROM dbo.Orders WHERE Status = 0);
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.NotNull(doc.Lineage);
        var orders = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "Orders");
        Assert.Contains(TableOperation.Read, orders.Operations);
        Assert.Contains(TableOperation.Update, orders.Operations);
        Assert.NotNull(orders.SelfOperations);
        Assert.Contains(TableOperation.Update, orders.SelfOperations!);
        Assert.DoesNotContain(doc.Lineage.Edges, e => e.SourceTableId == orders.Id && e.TargetTableId == orders.Id);
    }

    [Fact]
    public void InsertWithLeftJoinIsNullAntiJoin_DoesNotMarkSelfInsert()
    {
        const string sql = """
            INSERT INTO AS_PARA (ParaName, Description, ParaValue)
            SELECT 'KQTWINSID' AS ParaName, A.empno, 'N' AS ParaValue
            FROM special_recv_clock_tmp A
            LEFT JOIN as_para b ON a.empno = b.Description AND ParaName = 'KQTWINSID'
            WHERE a.attCategory = 'DOOR'
              AND DATEDIFF(DD, GETDATE(), bgn_dt) <= 0
              AND DATEDIFF(DD, GETDATE(), end_dt) >= 0
              AND b.Description IS NULL;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var ins = doc.Nodes.Single(n => n.Kind == FlowNodeKind.Insert);
        var asParaRead = Assert.Single(ins.Tables, t => t.TableName.Equals("as_para", StringComparison.OrdinalIgnoreCase) && t.Operation == TableOperation.Read);
        Assert.True(asParaRead.IsFilterOnly);

        Assert.NotNull(doc.Lineage);
        var asPara = Assert.Single(doc.Lineage!.Tables, t => t.TableName.Equals("AS_PARA", StringComparison.OrdinalIgnoreCase));
        var clockTmp = Assert.Single(doc.Lineage.Tables, t => t.TableName.Equals("special_recv_clock_tmp", StringComparison.OrdinalIgnoreCase));

        Assert.True(asPara.SelfOperations is null || asPara.SelfOperations.Count == 0);
        Assert.Contains(doc.Lineage.Edges, e =>
            e.SourceTableId == clockTmp.Id &&
            e.TargetTableId == asPara.Id &&
            e.Operation == TableOperation.Insert);
    }

    [Fact]
    public void InsertWithWhereNotExistsOnTarget_DoesNotMarkSelfInsert()
    {
        const string sql = """
            INSERT INTO dbo.Orders (OrderNo)
            SELECT s.OrderNo
            FROM dbo.Orders_Staging s
            WHERE NOT EXISTS (SELECT 1 FROM dbo.Orders o WHERE o.OrderNo = s.OrderNo);
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.NotNull(doc.Lineage);
        var orders = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "Orders");
        Assert.True(orders.SelfOperations is null || orders.SelfOperations.Count == 0);
    }

    [Fact]
    public void GenuineSelfInsert_StillMarksSelfInsert()
    {
        const string sql = """
            INSERT INTO dbo.Orders (OrderNo)
            SELECT OrderNo + '_COPY'
            FROM dbo.Orders
            WHERE Status = 1;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.NotNull(doc.Lineage);
        var orders = Assert.Single(doc.Lineage!.Tables, t => t.TableName == "Orders");
        Assert.NotNull(orders.SelfOperations);
        Assert.Contains(TableOperation.Insert, orders.SelfOperations!);
    }
}
