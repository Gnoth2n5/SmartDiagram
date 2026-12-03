namespace SmartDiagram.Core.Models;

public enum JoinEdgeKind
{
    Inner,
    Left,
    Right,
    Full,
    Cross
}

public sealed record JoinColumnPair(
    string LeftColumn,
    string RightColumn,
    int Line
);

public sealed record SelectedColumnInfo(
    string OutputName,
    string Expression,
    string? SourceTable,
    string? SourceColumn,
    int Line
);

public sealed record ViewProjectionSummary(
    string ViewName,
    IReadOnlyList<SelectedColumnInfo> Columns,
    int StartLine
);

public sealed record ExtractedJoinRelation(
    TableReference LeftTable,
    TableReference RightTable,
    JoinEdgeKind JoinKind,
    bool IsOracleOuterPlus,
    IReadOnlyList<JoinColumnPair> ColumnPairs,
    int Line
);

public sealed record JoinTableNode(
    string Id,
    string FullName,
    string TableName,
    string? Server,
    string? Database,
    string? Schema,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> JoinColumns,
    bool IsView,
    IReadOnlyList<string>? SelectedColumns = null
);

public sealed record JoinGraphEdge(
    string Id,
    string SourceTableId,
    string TargetTableId,
    JoinEdgeKind JoinKind,
    bool IsOracleOuterPlus,
    IReadOnlyList<JoinColumnPair> ColumnPairs,
    IReadOnlyList<int> LineNumbers
);

public sealed record JoinGraph(
    IReadOnlyList<JoinTableNode> Tables,
    IReadOnlyList<JoinGraphEdge> Edges,
    IReadOnlyList<ViewProjectionSummary>? Projections = null
);
