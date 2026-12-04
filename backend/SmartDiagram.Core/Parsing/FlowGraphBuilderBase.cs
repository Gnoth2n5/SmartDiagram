using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Core.Parsing;

internal abstract class FlowGraphBuilderBase
{
    protected sealed record FlowExit(string NodeId, FlowEdgeKind EdgeKind, string? Label);

    protected sealed record BuildResult(string? EntryId, List<FlowExit> Exits);

    protected sealed class LoopContext(string conditionNodeId)
    {
        public string ConditionNodeId { get; } = conditionNodeId;
        public List<FlowExit> BreakExits { get; } = [];
    }

    protected readonly string _dialect;
    protected readonly string _sql;
    protected readonly SqlCommentAnalyzer _commentAnalyzer;

    protected readonly List<SqlObjectSummary> _objects = [];
    protected readonly List<FlowNode> _nodes = [];
    protected readonly List<FlowEdge> _edges = [];
    protected readonly List<FlowGroup> _groups = [];
    protected readonly List<DiagnosticItem> _diagnostics = [];
    protected readonly HashSet<string> _emittedEdgeKeys = [];

    private int _nodeSeq;
    private int _edgeSeq;
    private int _groupSeq;
    private int _objSeq;
    private int _nextCommentBlockIdx;

    protected FlowGraphBuilderBase(string dialect, string sql, SqlCommentAnalyzer commentAnalyzer)
    {
        _dialect = dialect;
        _sql = sql;
        _commentAnalyzer = commentAnalyzer;
    }

    protected string NextNodeId() => $"n_{++_nodeSeq}";
    protected string NextObjectId() => $"obj_{++_objSeq}";

    public void AddDiagnostic(DiagnosticSeverity sev, string msg, int line, int col)
    {
        _diagnostics.Add(new DiagnosticItem(sev, msg, Math.Max(1, line), Math.Max(1, col), null));
    }

    protected FlowGraphDocument FinalizeDocument(long parseTimeMs)
    {
        var tableSummaries = BuildTableSummaries();
        var lineage = DataLineageBuilder.Build(_nodes, _edges, _groups);
        var joinGraph = JoinGraphBuilder.Build(_nodes);

        return new FlowGraphDocument(
            Dialect: _dialect,
            Objects: _objects,
            Nodes: _nodes,
            Edges: _edges,
            Groups: _groups,
            Tables: tableSummaries,
            CommentedBlocks: _commentAnalyzer.CommentedBlocks,
            Diagnostics: _diagnostics,
            Metrics: new ParseMetrics(
                ParseTimeMs: parseTimeMs,
                NodeCount: _nodes.Count,
                TableCount: tableSummaries.Count),
            Lineage: lineage,
            JoinGraph: joinGraph);
    }

    protected string AddTerminalNode(FlowNodeKind kind, string label, string? subtitle, string? parentGroupId, SourceSpan span)
    {
        var id = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: id,
            Kind: kind,
            Label: label,
            Subtitle: subtitle,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<TableReference>(),
            SqlSnippet: label,
            LeadingComment: null,
            Details: null,
            Span: span));
        return id;
    }

    protected void AddEndNodeWithId(string id, string label, string? parentGroupId, SourceSpan span)
    {
        _nodes.Add(new FlowNode(
            Id: id,
            Kind: FlowNodeKind.End,
            Label: label,
            Subtitle: null,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<TableReference>(),
            SqlSnippet: "END",
            LeadingComment: null,
            Details: null,
            Span: span));
    }

    protected string AddGroup(
        FlowGroupKind kind,
        string title,
        string? subtitle,
        string? parentGroupId,
        SourceSpan span,
        int statementCount)
    {
        var id = $"grp_{++_groupSeq}";
        _groups.Add(new FlowGroup(id, kind, title, subtitle, parentGroupId, span, statementCount));
        return id;
    }

    protected void UpdateGroupEndLine(string groupId, int endLine)
    {
        var idx = _groups.FindIndex(g => g.Id == groupId);
        if (idx >= 0)
        {
            var g = _groups[idx];
            _groups[idx] = g with { Span = g.Span with { EndLine = Math.Max(g.Span.StartLine, endLine) } };
        }
    }

    protected void WireExits(List<FlowExit> exits, string targetNodeId)
    {
        foreach (var exit in exits)
        {
            AddEdge(exit.NodeId, targetNodeId, exit.EdgeKind, exit.Label);
        }
    }

    protected void AddEdge(string source, string target, FlowEdgeKind kind, string? label)
    {
        if (string.Equals(source, target, StringComparison.Ordinal) && kind != FlowEdgeKind.LoopBack)
        {
            return;
        }

        var key = $"{source}->{target}:{kind}:{label}";
        if (_emittedEdgeKeys.Add(key))
        {
            _edges.Add(new FlowEdge($"e_{++_edgeSeq}", source, target, kind, label));
        }
    }

    protected List<string> EmitCommentedBlocksBefore(int lineNumber, string? parentGroupId)
    {
        var emitted = new List<string>();
        var blocks = _commentAnalyzer.CommentedBlocks;
        while (_nextCommentBlockIdx < blocks.Count && blocks[_nextCommentBlockIdx].Span.EndLine < lineNumber)
        {
            var block = blocks[_nextCommentBlockIdx++];
            emitted.Add(AddCommentedBlockNode(block, parentGroupId));
        }
        return emitted;
    }

    protected void EmitRemainingCommentedBlocksAfterLastNode()
    {
        var blocks = _commentAnalyzer.CommentedBlocks;
        while (_nextCommentBlockIdx < blocks.Count)
        {
            AddCommentedBlockNode(blocks[_nextCommentBlockIdx++], parentGroupId: null);
        }
    }

    private string AddCommentedBlockNode(CommentedBlockInfo block, string? parentGroupId)
    {
        var nodeId = NextNodeId();
        var snippet = block.Span.StartOffset >= 0 && block.Span.StartOffset + block.Span.Length <= _sql.Length
            ? _sql.Substring(block.Span.StartOffset, Math.Min(block.Span.Length, _sql.Length - block.Span.StartOffset))
            : block.Preview;

        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: FlowNodeKind.CommentedBlock,
            Label: $"Commented Block ({block.LineCount} lines)",
            Subtitle: TSqlFragmentHelpers.CollapseAndTruncate(block.Preview, 70),
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<TableReference>(),
            SqlSnippet: snippet,
            LeadingComment: null,
            Details: null,
            Span: block.Span));

        return nodeId;
    }

    protected string SliceSql(SourceSpan span, int maxLen)
    {
        if (span.StartOffset < 0 || span.Length <= 0 || span.StartOffset >= _sql.Length)
        {
            return string.Empty;
        }

        var len = Math.Min(span.Length, _sql.Length - span.StartOffset);
        var sub = _sql.Substring(span.StartOffset, len).Trim();
        return sub.Length > maxLen ? sub[..maxLen] + "…" : sub;
    }

    protected static string? BuildSourceSummary(IReadOnlyList<TableReference> tables, string? whereSummary)
    {
        var sources = tables
            .Where(t => t.Operation == TableOperation.Read)
            .Select(t => t.TableName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();

        if (sources.Count > 0)
        {
            return $"← {string.Join(", ", sources)}";
        }

        return whereSummary is not null
            ? $"WHERE {TSqlFragmentHelpers.CollapseAndTruncate(whereSummary, 55)}"
            : null;
    }

    protected static IReadOnlyList<SelectedColumnInfo>? RemapViewColumns(
        IReadOnlyList<SelectedColumnInfo>? columns,
        IReadOnlyList<string>? viewHeaderColumns)
    {
        if (viewHeaderColumns is not { Count: > 0 } || columns is not { Count: > 0 })
        {
            return columns;
        }

        return columns
            .Select((c, ci) => ci < viewHeaderColumns.Count ? c with { OutputName = viewHeaderColumns[ci] } : c)
            .ToList();
    }

    protected void WireViewParents(
        IReadOnlyList<TableReference> tables,
        Dictionary<string, string> cteNodeIdByName,
        IReadOnlyList<string> allCteNodeIds,
        HashSet<string> unconsumedCteIds,
        string targetNodeId,
        string startId,
        bool isSingleBranch)
    {
        var parentCtes = tables
            .Where(t => t.IsCte && cteNodeIdByName.ContainsKey(t.TableName))
            .Select(t => cteNodeIdByName[t.TableName])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (parentCtes.Count > 0)
        {
            foreach (var pId in parentCtes)
            {
                AddEdge(pId, targetNodeId, FlowEdgeKind.Sequential, null);
                unconsumedCteIds.Remove(pId);
            }
        }
        else if (isSingleBranch && allCteNodeIds.Count > 0)
        {
            foreach (var leafCte in allCteNodeIds.Where(unconsumedCteIds.Contains).ToList())
            {
                AddEdge(leafCte, targetNodeId, FlowEdgeKind.Sequential, null);
                unconsumedCteIds.Remove(leafCte);
            }
        }
        else
        {
            AddEdge(startId, targetNodeId, FlowEdgeKind.Sequential, null);
        }
    }

    private IReadOnlyList<TableSummary> BuildTableSummaries()
    {
        var groups = new Dictionary<string, (TableReference Sample, HashSet<TableOperation> Ops, int Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in _nodes)
        {
            foreach (var tbl in node.Tables)
            {
                if (tbl.IsCte)
                {
                    continue;
                }

                if (!groups.TryGetValue(tbl.FullName, out var entry))
                {
                    entry = (tbl, [], 0);
                }

                entry.Ops.Add(tbl.Operation);
                entry.Count++;
                groups[tbl.FullName] = entry;
            }
        }

        return groups.Values
            .Select(g => new TableSummary(
                g.Sample.FullName,
                g.Sample.Server,
                g.Sample.Database,
                g.Sample.Schema,
                g.Sample.TableName,
                g.Ops.OrderBy(o => o).ToList(),
                g.Count,
                g.Sample.IsTempTable,
                g.Sample.IsVirtualTriggerTable))
            .OrderByDescending(t => t.ReferenceCount)
            .ThenBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
