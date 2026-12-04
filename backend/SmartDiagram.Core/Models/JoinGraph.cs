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
    int Line,
    IReadOnlyList<string>? SourceColumns = null,
    bool IsComputed = false
);

public sealed record TableSelectedColumn(
    string SourceColumn,
    string? OutputName,
    bool IsComputed = false
);

public sealed record JoinBranchSummary(
    string Id,
    string Label,
    int StartLine,
    int TableCount,
    string? StatementKind = null,
    string? TargetTable = null,
    string? NodeId = null
);

public sealed record ViewProjectionSummary(
    string ViewName,
    IReadOnlyList<SelectedColumnInfo> Columns,
    int StartLine,
    string? OperationKind = null,
    string? BranchId = null,
    string? TargetTableName = null
);

public sealed record ExtractedJoinRelation(
    TableReference LeftTable,
    TableReference RightTable,
    JoinEdgeKind JoinKind,
    bool IsOracleOuterPlus,
    IReadOnlyList<JoinColumnPair> ColumnPairs,
    int Line,
    bool IsFilterSubquery = false,
    string? BranchId = null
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
    IReadOnlyList<string>? SelectedColumns = null,
    bool IsFilterOnly = false,
    IReadOnlyList<TableSelectedColumn>? SelectedColumnMappings = null,
    IReadOnlyList<string>? BranchIds = null,
    IReadOnlyList<string>? DmlOperations = null,
    bool IsCte = false
);

public sealed record JoinGraphEdge(
    string Id,
    string SourceTableId,
    string TargetTableId,
    JoinEdgeKind JoinKind,
    bool IsOracleOuterPlus,
    IReadOnlyList<JoinColumnPair> ColumnPairs,
    IReadOnlyList<int> LineNumbers,
    bool IsFilterSubquery = false,
    IReadOnlyList<string>? BranchIds = null
);

public sealed record JoinGraph(
    IReadOnlyList<JoinTableNode> Tables,
    IReadOnlyList<JoinGraphEdge> Edges,
    IReadOnlyList<ViewProjectionSummary>? Projections = null,
    IReadOnlyList<JoinBranchSummary>? Branches = null
);
