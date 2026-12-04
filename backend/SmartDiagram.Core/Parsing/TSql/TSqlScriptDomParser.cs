using System.Diagnostics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.TSql;

public sealed class TSqlScriptDomParser : ISqlParser
{
    public string Dialect => "tsql";
    public string DisplayName => "T-SQL (SQL Server)";

    private FlowGraphDocument CreateEmptyDocument(long elapsedMs, IReadOnlyList<DiagnosticItem> diagnostics) =>
        new(
            Dialect,
            Array.Empty<SqlObjectSummary>(),
            Array.Empty<FlowNode>(),
            Array.Empty<FlowEdge>(),
            Array.Empty<FlowGroup>(),
            Array.Empty<TableSummary>(),
            Array.Empty<CommentedBlockInfo>(),
            diagnostics,
            new ParseMetrics(elapsedMs, 0, 0)
        );

    public FlowGraphDocument Parse(string sql)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(sql))
        {
            sw.Stop();
            return CreateEmptyDocument(sw.ElapsedMilliseconds, Array.Empty<DiagnosticItem>());
        }

        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(sql);
        var fragment = parser.Parse(reader, out var parseErrors);

        var diagnostics = parseErrors
            .Select(e => new DiagnosticItem(
                DiagnosticSeverity.Error,
                e.Message,
                Math.Max(1, e.Line),
                Math.Max(1, e.Column),
                e.Number))
            .ToList();

        if (fragment is TSqlScript script && script.Batches.Count > 0)
        {
            var commentAnalyzer = SqlCommentAnalyzer.FromTSqlTokens(script.ScriptTokenStream);
            var builder = new TSqlFlowGraphBuilder(sql, commentAnalyzer);
            sw.Stop();
            return builder.Build(script, diagnostics, sw.ElapsedMilliseconds);
        }

        sw.Stop();
        return CreateEmptyDocument(sw.ElapsedMilliseconds, diagnostics);
    }
}
