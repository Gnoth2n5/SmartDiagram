namespace SmartDiagram.Core.Models;

public enum FlowEdgeKind
{
    Sequential,
    TrueBranch,
    FalseBranch,
    LoopBack,
    BreakExit,
    CatchBranch,
    ReturnExit
}

public sealed record FlowEdge(
    string Id,
    string Source,
    string Target,
    FlowEdgeKind Kind,
    string? Label
);
