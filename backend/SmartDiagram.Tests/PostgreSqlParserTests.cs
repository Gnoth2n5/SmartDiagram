using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.PostgreSql;

namespace SmartDiagram.Tests;

public class PostgreSqlParserTests
{
    private readonly PostgreSqlParser _parser = new();

    [Fact]
    public void ParsePlPgSqlProcedure_WithDollarQuotesIfLoopException_BuildsAccurateCfgAndLineSpans()
    {
        const string sql = """
            CREATE OR REPLACE PROCEDURE public.sync_employees(p_batch_id INT)
            LANGUAGE plpgsql
            AS $$
            DECLARE
                v_row RECORD;
            BEGIN
                IF p_batch_id > 0 THEN
                    INSERT INTO public.emp_target (emp_no, status)
                    SELECT emp_no, 'ACTIVE' FROM public.emp_staging WHERE batch_id = p_batch_id
                    ON CONFLICT (emp_no) DO UPDATE SET status = EXCLUDED.status;
                ELSIF p_batch_id = 0 THEN
                    RAISE NOTICE 'Empty batch';
                ELSE
                    FOR v_row IN SELECT emp_no FROM public.emp_staging LOOP
                        UPDATE public.emp_target SET status = 'RETRY' WHERE emp_no = v_row.emp_no;
                        EXIT WHEN v_row.emp_no IS NULL;
                    END LOOP;
                END IF;

                CALL public.notify_sync_done(p_batch_id);
            EXCEPTION
                WHEN OTHERS THEN
                    INSERT INTO public.sync_errors (msg) VALUES ('failed');
                    RAISE EXCEPTION 'Sync error';
            END;
            $$;
            """;

        var doc = _parser.Parse(sql);

        Assert.Equal("pgsql", doc.Dialect);
        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Objects, o => o.Kind == "Procedure" && o.Name == "public.sync_employees");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.IfCondition && n.Span.StartLine >= 7);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.WhileCondition);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Print && n.Label == "RAISE NOTICE");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Exec && n.Details?.ExecTarget == "public.notify_sync_done");
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Throw);
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.TryBlock);
        Assert.Contains(doc.Groups, g => g.Kind == FlowGroupKind.CatchBlock);
        Assert.NotNull(doc.Lineage);
    }

    [Fact]
    public void ParsePlPgSqlTriggerAndFunction_DetectsVirtualNewOldAndExecuteFunction()
    {
        const string sql = """
            CREATE OR REPLACE FUNCTION public.fn_audit_emp()
            RETURNS TRIGGER AS $$
            BEGIN
                IF NEW.salary <> OLD.salary THEN
                    INSERT INTO public.salary_audit (emp_no, new_sal)
                    VALUES (NEW.emp_no, NEW.salary);
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER trg_emp_audit
            AFTER INSERT OR UPDATE ON public.employees
            FOR EACH ROW
            EXECUTE FUNCTION public.fn_audit_emp();
            """;

        var doc = _parser.Parse(sql);

        Assert.Empty(doc.Diagnostics);
        Assert.Contains(doc.Objects, o => o.Kind == "Function" && o.Name == "public.fn_audit_emp");
        var trig = Assert.Single(doc.Objects, o => o.Kind == "Trigger");
        Assert.Equal("public.employees", trig.TargetTable);
        Assert.Contains("INSERT", trig.TriggerEvents!);
        Assert.Contains("UPDATE", trig.TriggerEvents!);

        var insNode = Assert.Single(doc.Nodes, n => n.Kind == FlowNodeKind.Insert);
        Assert.Contains(insNode.Tables, t => t.TableName == "NEW" && t.IsVirtualTriggerTable);
        Assert.Contains(doc.Nodes, n => n.Kind == FlowNodeKind.Exec && n.Details?.ExecTarget == "public.fn_audit_emp");
    }
}
