namespace SmartDiagram.Core.Models;

public sealed record SqlObjectSummary(
    string Id,
    string Kind,
    string Name,
    string? TargetTable,
    IReadOnlyList<string>? TriggerEvents,
    SourceSpan Span
);

public sealed record CommentedBlockInfo(
    string Id,
    string Preview,
    int LineCount,
    SourceSpan Span
);

public sealed record ParseMetrics(
    long ParseTimeMs,
    int TotalLines,
    int NodeCount,
    int EdgeCount,
    int GroupCount,
    int TableCount,
    int CommentedBlockCount
);

public sealed record ParseOptions(bool IncludeCommentedBlocks = true);

public sealed record FlowGraphDocument(
    string Dialect,
    IReadOnlyList<SqlObjectSummary> Objects,
    IReadOnlyList<FlowNode> Nodes,
    IReadOnlyList<FlowEdge> Edges,
    IReadOnlyList<FlowGroup> Groups,
    IReadOnlyList<TableSummary> Tables,
    IReadOnlyList<CommentedBlockInfo> CommentedBlocks,
    IReadOnlyList<DiagnosticItem> Diagnostics,
    ParseMetrics Metrics,
    DataLineageGraph? Lineage = null,
    JoinGraph? JoinGraph = null
);
