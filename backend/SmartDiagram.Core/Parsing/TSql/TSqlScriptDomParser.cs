using System.Diagnostics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.TSql;

public sealed class TSqlScriptDomParser : ISqlParser
{
    public string Dialect => "tsql";
    public string DisplayName => "T-SQL (SQL Server)";

    public FlowGraphDocument Parse(string sql, ParseOptions? options = null)
    {
        var effectiveOptions = options ?? new ParseOptions();
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(sql))
        {
            sw.Stop();
            return new FlowGraphDocument(
                Dialect,
                Array.Empty<SqlObjectSummary>(),
                Array.Empty<FlowNode>(),
                Array.Empty<FlowEdge>(),
                Array.Empty<FlowGroup>(),
                Array.Empty<TableSummary>(),
                Array.Empty<CommentedBlockInfo>(),
                Array.Empty<DiagnosticItem>(),
                new ParseMetrics(sw.ElapsedMilliseconds, 0, 0, 0, 0, 0, 0)
            );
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
            var commentMapper = new TSqlCommentMapper(script.ScriptTokenStream);
            var builder = new TSqlFlowGraphBuilder(sql, commentMapper, effectiveOptions);
            sw.Stop();
            return builder.Build(script, diagnostics, sw.ElapsedMilliseconds);
        }

        sw.Stop();
        var totalLines = sql.Count(c => c == '\n') + 1;
        return new FlowGraphDocument(
            Dialect,
            Array.Empty<SqlObjectSummary>(),
            Array.Empty<FlowNode>(),
            Array.Empty<FlowEdge>(),
            Array.Empty<FlowGroup>(),
            Array.Empty<TableSummary>(),
            Array.Empty<CommentedBlockInfo>(),
            diagnostics,
            new ParseMetrics(sw.ElapsedMilliseconds, totalLines, 0, 0, 0, 0, 0)
        );
    }
}
