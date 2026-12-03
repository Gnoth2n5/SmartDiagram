namespace SmartDiagram.Core.Models;

public enum CrossObjectLinkKind
{
    ExecCall,
    TriggerFire,
    ViewRef
}

public sealed record WorkspaceFileInput(
    string FileId,
    string FileName,
    string Dialect,
    string Sql
);

public sealed record CrossObjectLink(
    string LinkId,
    CrossObjectLinkKind Kind,
    string SourceFileId,
    string SourceNodeId,
    string TargetFileId,
    string TargetObjectId,
    string TargetObjectName,
    string? TriggerTable,
    IReadOnlyList<string>? TriggerEvents
);

public sealed record WorkspaceFileResult(
    string FileId,
    string FileName,
    string Dialect,
    FlowGraphDocument Document
);

public sealed record WorkspaceParseResult(
    IReadOnlyList<WorkspaceFileResult> Files,
    IReadOnlyList<CrossObjectLink> Links,
    DataLineageGraph GlobalLineage
);
