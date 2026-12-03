using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.MySql;

namespace SmartDiagram.Tests;

public class MySqlParserTests
{
    private readonly MySqlParser _parser = new();

    [Fact]
    public void ParseMySqlRoutine_WithDelimiterLoopsHandlerRepeat_BuildsAccurateFlow()
    {
        const string sql = """
            DELIMITER //
            CREATE PROCEDURE `sp_reconcile_orders`(IN p_days INT)
            BEGIN
                DECLARE v_cnt INT DEFAULT 0;
                DECLARE EXIT HANDLER FOR SQLEXCEPTION
                BEGIN
                    ROLLBACK;
                    INSERT INTO `err_logs`(`msg`) VALUES('mysql error');
                END;

                START TRANSACTION;

                IF p_days > 0 THEN
                    INSERT INTO `orders_archive`(`id`, `total`)
                    SELECT `id`, `total` FROM `orders_live`
                    ON DUPLICATE KEY UPDATE `total` = VALUES(`total`);
                ELSEIF p_days = 0 THEN
                    REPEAT
                        SET v_cnt = v_cnt + 1;
                        IF v_cnt >= 3 THEN
                            LEAVE;
                        END IF;
                    UNTIL v_cnt > 5 END REPEAT;
                END IF;

                CALL `sp_notify_reconcile`();
                COMMIT;
            END //
            DELIMITER ;
            """;

        var doc = _parser.Parse(sql);

        Assert.Equal("mysql", doc.Dialect);
        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Objects, o => o.Kind == "Procedure" && o.Name == "sp_reconcile_orders");
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.CatchBlock);
        Assert.Contains(doc.Edges, e => e.Kind == FlowEdgeKind.CatchBranch);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Insert && n.TargetTable?.TableName == "orders_archive");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.WhileCondition);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Exec && n.Details?.ExecTarget == "sp_notify_reconcile");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Transaction);
    }

    [Fact]
    public void ParseMySqlTrigger_DetectsTargetTableAndNewOldVirtualTables()
    {
        const string sql = """
            DELIMITER //
            CREATE TRIGGER tr_orders_after_upd
            AFTER UPDATE ON orders_live
            FOR EACH ROW
            BEGIN
                IF NEW.status <> OLD.status THEN
                    INSERT INTO orders_status_log(order_id, new_status)
                    VALUES (NEW.id, NEW.status);
                END IF;
            END //
            DELIMITER ;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var trigEntry = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.TriggerEntry);
        Assert.Equal("orders_live", trigEntry.Details?.TriggerTable);
        Assert.Contains("UPDATE", trigEntry.Details!.TriggerEvents!);

        var insNode = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.Insert);
        Assert.Contains(insNode.Tables, t => t.TableName == "NEW" && t.IsVirtualTriggerTable);
    }
}
