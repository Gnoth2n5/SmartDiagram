namespace SmartDiagram.Core.Models;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record DiagnosticItem(
    DiagnosticSeverity Severity,
    string Message,
    int Line,
    int Column,
    int? Code
);
