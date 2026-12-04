using System.Text.Json.Serialization;

namespace SmartDiagram.Core.Models;

public enum FlowNodeKind
{
    Start,
    End,
    TriggerEntry,
    Insert,
    Update,
    Delete,
    Select,
    Merge,
    IfCondition,
    WhileCondition,
    Exec,
    Declare,
    Set,
    Print,
    Waitfor,
    Return,
    Throw,
    Transaction,
    Cursor,
    Ddl,
    CommentedBlock,
    Other
}

public sealed record NodeDetails(
    string? ConditionSummary,
    IReadOnlyList<string> Joins,
    string? WhereSummary,
    string? ExecTarget,
    bool IsDynamicSql,
    string? TriggerTable,
    IReadOnlyList<string>? TriggerEvents,
    [property: JsonIgnore] IReadOnlyList<ExtractedJoinRelation>? JoinRelations = null,
    [property: JsonIgnore] IReadOnlyList<SelectedColumnInfo>? SelectedColumns = null,
    [property: JsonIgnore] IReadOnlyDictionary<string, List<string>>? TableSelectedColumns = null,
    [property: JsonIgnore] string? BranchId = null,
    [property: JsonIgnore] string? BranchLabel = null
);

public sealed record FlowNode(
    string Id,
    FlowNodeKind Kind,
    string Label,
    string? Subtitle,
    string? ParentGroupId,
    TableReference? TargetTable,
    IReadOnlyList<TableReference> Tables,
    string SqlSnippet,
    string? LeadingComment,
    NodeDetails? Details,
    SourceSpan Span
);
