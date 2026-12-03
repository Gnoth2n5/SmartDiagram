namespace SmartDiagram.Core.Models;

public enum TableOperation
{
    Read,
    Insert,
    Update,
    Delete,
    Merge
}

public sealed record TableReference(
    string? Server,
    string? Database,
    string? Schema,
    string TableName,
    string FullName,
    string? Alias,
    TableOperation Operation,
    bool IsTempTable,
    bool IsCte,
    bool IsVirtualTriggerTable,
    bool IsFilterOnly = false,
    bool IsView = false
);

public sealed record TableSummary(
    string FullName,
    string? Server,
    string? Database,
    string? Schema,
    string TableName,
    IReadOnlyList<TableOperation> Operations,
    int ReferenceCount,
    bool IsTempTable,
    bool IsVirtualTriggerTable
);
