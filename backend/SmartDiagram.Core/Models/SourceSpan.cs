namespace SmartDiagram.Core.Models;

/// <summary>
/// Source coordinates in the original SQL text (1-based line and column, 0-based char offset).
/// </summary>
public sealed record SourceSpan(
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    int StartOffset,
    int Length
);
