namespace SmartDiagram.Core.Models;

public enum LineageClusterKind
{
    Local,
    Server,
    Database,
    Cte
}

public sealed record LineageCluster(
    string Id,
    string Name,
    LineageClusterKind Kind,
    int TableCount
);

public sealed record LineageTableNode(
    string Id,
    string FullName,
    string TableName,
    string? Server,
    string? Database,
    string? Schema,
    string ClusterId,
    IReadOnlyList<TableOperation> Operations,
    int ReferenceCount,
    bool IsTempTable,
    bool IsVirtualTriggerTable,
    IReadOnlyList<TableOperation>? SelfOperations = null,
    bool IsView = false,
    bool IsCte = false
);

public enum LineageEdgeKind
{
    Direct,
    VariableData,
    ConditionGuard
}

public sealed record LineageEdge(
    string Id,
    string SourceTableId,
    string TargetTableId,
    TableOperation Operation,
    int StepCount,
    IReadOnlyList<string> SourceNodeIds,
    IReadOnlyList<int> LineNumbers,
    LineageEdgeKind EdgeKind = LineageEdgeKind.Direct,
    IReadOnlyList<string>? ViaVariables = null
);

public sealed record DataLineageGraph(
    IReadOnlyList<LineageCluster> Clusters,
    IReadOnlyList<LineageTableNode> Tables,
    IReadOnlyList<LineageEdge> Edges
);
