namespace SmartDiagram.Core.Models;

public enum FlowGroupKind
{
    IfTrue,
    IfFalse,
    WhileLoop,
    TryBlock,
    CatchBlock
}

public sealed record FlowGroup(
    string Id,
    FlowGroupKind Kind,
    string Title,
    string? Subtitle,
    string? ParentGroupId,
    SourceSpan Span,
    int StatementCount
);
