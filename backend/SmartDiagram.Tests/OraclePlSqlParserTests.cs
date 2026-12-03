using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.Oracle;

namespace SmartDiagram.Tests;

public class OraclePlSqlParserTests
{
    private readonly OraclePlSqlParser _parser = new();

    [Fact]
    public void ParseOraclePackageBodyAndDbLink_ExtractsProceduresMergeDynamicSqlAndServers()
    {
        const string sql = """
            CREATE OR REPLACE PACKAGE BODY PKG_HR_SYNC IS
                PROCEDURE SP_SYNC_EMP(p_org_id IN NUMBER) IS
                    v_count NUMBER := 0;
                BEGIN
                    IF p_org_id > 0 THEN
                        MERGE INTO hr_employees t
                        USING hr_staging@ERP_DBLINK s ON (t.emp_id = s.emp_id)
                        WHEN MATCHED THEN UPDATE SET t.full_name = s.full_name;
                    ELSIF p_org_id = 0 THEN
                        FOR rec IN (SELECT emp_id FROM hr_staging@ERP_DBLINK) LOOP
                            DBMS_OUTPUT.PUT_LINE(rec.emp_id);
                        END LOOP;
                    ELSE
                        EXECUTE IMMEDIATE 'TRUNCATE TABLE hr_tmp';
                    END IF;
                EXCEPTION
                    WHEN OTHERS THEN
                        INSERT INTO hr_err_log(msg) VALUES ('oracle err');
                        ROLLBACK;
                END SP_SYNC_EMP;
            END PKG_HR_SYNC;
            /
            """;

        var doc = _parser.Parse(sql);

        Assert.Equal("oracle", doc.Dialect);
        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Objects, o => o.Kind == "Procedure" && o.Name == "PKG_HR_SYNC.SP_SYNC_EMP");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Merge && n.TargetTable?.TableName == "hr_employees");
        Assert.Contains(doc.Tables, t => string.Equals(t.Server, "ERP_DBLINK", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Exec && n.Details?.IsDynamicSql == true);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Print && n.Label == "DBMS_OUTPUT");
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.TryBlock);
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.CatchBlock);
    }

    [Fact]
    public void ParseOracleTrigger_DetectsColonNewAndOldVirtualTables()
    {
        const string sql = """
            CREATE OR REPLACE TRIGGER TR_HR_EMP_AUDIT
            AFTER INSERT OR UPDATE ON hr_employees
            FOR EACH ROW
            BEGIN
                INSERT INTO hr_employees_audit (emp_id, old_name, new_name)
                VALUES (:NEW.emp_id, :OLD.full_name, :NEW.full_name);
            END;
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        var trigEntry = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.TriggerEntry);
        Assert.Equal("hr_employees", trigEntry.Details?.TriggerTable);
        Assert.Contains("INSERT", trigEntry.Details!.TriggerEvents!);
        Assert.Contains("UPDATE", trigEntry.Details!.TriggerEvents!);

        var insNode = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.Insert);
        Assert.Contains(insNode.Tables, t => t.TableName == "NEW" && t.IsVirtualTriggerTable);
        Assert.Contains(insNode.Tables, t => t.TableName == "OLD" && t.IsVirtualTriggerTable);
    }
}
