using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Tests;

public class CrossObjectLinkerTests
{
    [Fact]
    public void LinkWorkspace_ConnectsExecCallsAndLocalTriggersOnly()
    {
        var parser = new TSqlScriptDomParser();

        const string mainSql = """
            CREATE PROCEDURE dbo.P_Main
            AS
            BEGIN
                INSERT INTO dbo.co_employees (EmpNo) VALUES ('E01');
                UPDATE [WVNDOOR].[WIN-PAK PRO].dbo.co_employees SET ICNo = '999';
                EXEC dbo.P_ChildSync;
            END;
            """;

        const string childSql = """
            CREATE PROCEDURE dbo.P_ChildSync
            AS
            BEGIN
                INSERT INTO dbo.audit_log (Msg) VALUES ('ok');
            END;
            """;

        const string trigSql = """
            CREATE TRIGGER dbo.TR_EmpAudit
            ON dbo.co_employees
            AFTER INSERT, UPDATE
            AS
            BEGIN
                INSERT INTO dbo.co_employees_his (EmpNo) SELECT EmpNo FROM INSERTED;
            END;
            """;

        var files = new List<WorkspaceFileResult>
        {
            new("f1", "main.sql", "tsql", parser.Parse(mainSql)),
            new("f2", "child.sql", "tsql", parser.Parse(childSql)),
            new("f3", "trig.sql", "tsql", parser.Parse(trigSql)),
        };

        var links = CrossObjectLinker.Link(files);

        var execLink = Assert.Single(links, l => l.Kind == CrossObjectLinkKind.ExecCall);
        Assert.Equal("f1", execLink.SourceFileId);
        Assert.Equal("f2", execLink.TargetFileId);
        Assert.Contains("P_ChildSync", execLink.TargetObjectName);

        // Local INSERT on dbo.co_employees MUST trigger TR_EmpAudit, while 4-part Linked Server WVNDOOR must NOT
        var trigLinks = links.Where(l => l.Kind == CrossObjectLinkKind.TriggerFire).ToList();
        Assert.Single(trigLinks);
        Assert.Equal("f3", trigLinks[0].TargetFileId);
        Assert.Contains("TR_EmpAudit", trigLinks[0].TargetObjectName);
    }
}
