using System.Text.RegularExpressions;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Analysis;

public static partial class DataLineageBuilder
{
    private sealed class MutableCluster(string id, string name, LineageClusterKind kind)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public LineageClusterKind Kind { get; } = kind;
        public int TableCount { get; set; }
    }

    private sealed class MutableTable(
        string id,
        string fullName,
        string tableName,
        string? server,
        string? database,
        string? schema,
        string clusterId,
        bool isTemp,
        bool isVirtual)
    {
        public string Id { get; } = id;
        public string FullName { get; } = fullName;
        public string TableName { get; } = tableName;
        public string? Server { get; } = server;
        public string? Database { get; } = database;
        public string? Schema { get; } = schema;
        public string ClusterId { get; } = clusterId;
        public bool IsTempTable { get; } = isTemp;
        public bool IsVirtualTriggerTable { get; } = isVirtual;
        public bool IsView { get; set; }
        public bool IsCte { get; set; }
        public HashSet<TableOperation> Operations { get; } = [];
        public HashSet<TableOperation> SelfOperations { get; } = [];
        public int ReferenceCount { get; set; }
    }

    private sealed class MutableEdge(
        string id,
        string sourceTableId,
        string targetTableId,
        TableOperation operation,
        LineageEdgeKind edgeKind)
    {
        public string Id { get; } = id;
        public string SourceTableId { get; } = sourceTableId;
        public string TargetTableId { get; } = targetTableId;
        public TableOperation Operation { get; } = operation;
        public LineageEdgeKind EdgeKind { get; } = edgeKind;
        public List<string> SourceNodeIds { get; } = [];
        public SortedSet<int> LineNumbers { get; } = [];
        public SortedSet<string> ViaVariables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void AddSourceNodeId(string nodeId)
        {
            if (!SourceNodeIds.Contains(nodeId, StringComparer.Ordinal))
            {
                SourceNodeIds.Add(nodeId);
            }
        }
    }

    private sealed record VariableSourceInfo(
        IReadOnlyList<string> TableIds,
        string SourceNodeId,
        int LineNumber
    );

    private sealed class LineageAccumulator
    {
        private int _clusterSeq;
        private int _tableSeq;
        private int _edgeSeq;

        public Dictionary<string, MutableCluster> Clusters { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MutableTable> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MutableEdge> Edges { get; } = new(StringComparer.OrdinalIgnoreCase);

        public MutableCluster GetOrAddCluster(TableReference tbl)
        {
            string name;
            LineageClusterKind kind;

            if (!string.IsNullOrWhiteSpace(tbl.Server))
            {
                name = tbl.Server.Trim();
                kind = LineageClusterKind.Server;
            }
            else if (!string.IsNullOrWhiteSpace(tbl.Database))
            {
                name = tbl.Database.Trim();
                kind = LineageClusterKind.Database;
            }
            else
            {
                name = "Local DB";
                kind = LineageClusterKind.Local;
            }

            var key = $"{kind}:{name}";
            if (!Clusters.TryGetValue(key, out var cluster))
            {
                cluster = new MutableCluster($"cl_{++_clusterSeq}", name, kind);
                Clusters[key] = cluster;
            }

            return cluster;
        }

        public MutableCluster GetOrAddCteCluster()
        {
            const string key = "Cte:CTE Pipeline";
            if (!Clusters.TryGetValue(key, out var cluster))
            {
                cluster = new MutableCluster($"cl_{++_clusterSeq}", "CTE Pipeline", LineageClusterKind.Cte);
                Clusters[key] = cluster;
            }
            return cluster;
        }

        public MutableTable GetOrAddCteTable(string cteName)
        {
            var cluster = GetOrAddCteCluster();
            var key = $"{cluster.Id}:{cteName}";
            if (!Tables.TryGetValue(key, out var entry))
            {
                entry = new MutableTable(
                    $"lt_{++_tableSeq}",
                    cteName,
                    cteName,
                    null,
                    null,
                    null,
                    cluster.Id,
                    isTemp: false,
                    isVirtual: false)
                {
                    IsCte = true
                };
                Tables[key] = entry;
                cluster.TableCount++;
            }

            entry.Operations.Add(TableOperation.Read);
            entry.ReferenceCount++;
            return entry;
        }

        public MutableTable GetOrAddTable(TableReference tbl, bool recordOperation = true)
        {
            var cluster = GetOrAddCluster(tbl);
            var key = $"{cluster.Id}:{tbl.TableName}";
            if (!Tables.TryGetValue(key, out var entry))
            {
                entry = new MutableTable(
                    $"lt_{++_tableSeq}",
                    tbl.FullName,
                    tbl.TableName,
                    tbl.Server,
                    tbl.Database,
                    tbl.Schema,
                    cluster.Id,
                    tbl.IsTempTable,
                    tbl.IsVirtualTriggerTable);
                Tables[key] = entry;
                cluster.TableCount++;
            }

            if (tbl.IsView)
            {
                entry.IsView = true;
            }
            if (recordOperation)
            {
                entry.Operations.Add(tbl.Operation);
            }
            entry.ReferenceCount++;
            return entry;
        }

        private static string EdgeKey(string sourceTableId, string targetTableId, TableOperation operation, LineageEdgeKind edgeKind) =>
            edgeKind == LineageEdgeKind.Direct
                ? $"{sourceTableId}->{targetTableId}:{operation}"
                : $"{sourceTableId}->{targetTableId}:{operation}:{edgeKind}";

        public MutableEdge GetOrAddEdge(
            string sourceTableId,
            string targetTableId,
            TableOperation operation,
            LineageEdgeKind edgeKind)
        {
            var key = EdgeKey(sourceTableId, targetTableId, operation, edgeKind);
            if (!Edges.TryGetValue(key, out var edge))
            {
                edge = new MutableEdge($"le_{++_edgeSeq}", sourceTableId, targetTableId, operation, edgeKind);
                Edges[key] = edge;
            }
            return edge;
        }

        public bool HasEdge(string sourceTableId, string targetTableId, TableOperation operation, LineageEdgeKind edgeKind) =>
            Edges.ContainsKey(EdgeKey(sourceTableId, targetTableId, operation, edgeKind));
    }

    private static readonly HashSet<string> NonVariableWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "BULK", "COLLECT", "STRICT", "FROM", "AS", "NULL", "DUAL", "ROWNUM", "RECORD", "TABLE"
    };

    [GeneratedRegex(@"\b(?:BULK\s+COLLECT\s+)?INTO\s+(?:STRICT\s+)?(?<vars>[a-zA-Z_@][a-zA-Z0-9_$,\s]*?)\s+\bFROM\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SelectIntoVarsRegex();

    [GeneratedRegex(@"(?<![a-zA-Z0-9_@])(?<var>@[a-zA-Z_][a-zA-Z0-9_]*)\s*(?:\+|-|\*|/)?=", RegexOptions.IgnoreCase)]
    private static partial Regex TSqlSelectVarAssignRegex();

    [GeneratedRegex(@"^\s*(?:SET\s+)?(?<lhs>@?[a-zA-Z_][a-zA-Z0-9_]*)\s*(?::=|=)\s*(?<rhs>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SetVarAssignRegex();

    public static DataLineageGraph Build(
        IReadOnlyList<FlowNode> nodes,
        IReadOnlyList<FlowEdge>? flowEdges = null,
        IReadOnlyList<FlowGroup>? groups = null)
    {
        var acc = new LineageAccumulator();
        AccumulateDocument(acc, nodes, flowEdges, groups);
        return BuildResult(acc);
    }

    public static DataLineageGraph BuildGlobal(IEnumerable<WorkspaceFileResult> files)
    {
        var acc = new LineageAccumulator();
        foreach (var file in files)
        {
            AccumulateDocument(acc, file.Document.Nodes, file.Document.Edges, file.Document.Groups);
        }
        return BuildResult(acc);
    }

    private static void AccumulateDocument(
        LineageAccumulator acc,
        IReadOnlyList<FlowNode> nodes,
        IReadOnlyList<FlowEdge>? flowEdges,
        IReadOnlyList<FlowGroup>? groups)
    {
        // Build group -> condition node lookup scoped strictly to this document
        var groupById = (groups ?? Array.Empty<FlowGroup>())
            .ToDictionary(g => g.Id, StringComparer.Ordinal);
        var nodeById = new Dictionary<string, FlowNode>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            nodeById.TryAdd(n.Id, n);
        }

        var groupConditions = new Dictionary<string, List<FlowNode>>(StringComparer.Ordinal);
        if (flowEdges is not null)
        {
            foreach (var fe in flowEdges)
            {
                if (fe.Kind is not (FlowEdgeKind.TrueBranch or FlowEdgeKind.FalseBranch))
                {
                    continue;
                }
                if (!nodeById.TryGetValue(fe.Source, out var condNode) ||
                    condNode.Kind is not (FlowNodeKind.IfCondition or FlowNodeKind.WhileCondition))
                {
                    continue;
                }
                if (!nodeById.TryGetValue(fe.Target, out var dstNode) ||
                    string.IsNullOrEmpty(dstNode.ParentGroupId))
                {
                    continue;
                }
                if (!groupById.TryGetValue(dstNode.ParentGroupId, out var grp) ||
                    grp.Kind is not (FlowGroupKind.IfTrue or FlowGroupKind.IfFalse or FlowGroupKind.WhileLoop))
                {
                    continue;
                }

                if (!groupConditions.TryGetValue(grp.Id, out var condList))
                {
                    condList = [];
                    groupConditions[grp.Id] = condList;
                }
                if (!condList.Any(c => string.Equals(c.Id, condNode.Id, StringComparison.Ordinal)))
                {
                    condList.Add(condNode);
                }
            }
        }

        var varSources = new Dictionary<string, VariableSourceInfo>(StringComparer.OrdinalIgnoreCase);
        var hasStandaloneCtes = nodes.Any(n => n.Kind == FlowNodeKind.Select && n.TargetTable is { IsCte: true });

        foreach (var node in nodes)
        {
            if (node.Kind == FlowNodeKind.CommentedBlock)
            {
                continue;
            }

            var isStandaloneCteNode = node.Kind == FlowNodeKind.Select && node.TargetTable is { IsCte: true };
            var isFinalCteSelectNode = hasStandaloneCtes &&
                                       node.Kind == FlowNodeKind.Select &&
                                       node.TargetTable is null &&
                                       string.Equals(node.Details?.BranchId, "final_select", StringComparison.Ordinal);

            if (isStandaloneCteNode || isFinalCteSelectNode)
            {
                var cteTargetName = isStandaloneCteNode ? node.TargetTable!.TableName : "Final SELECT";
                var cteTarget = acc.GetOrAddCteTable(cteTargetName);
                var seenSrcIds = new HashSet<string>(StringComparer.Ordinal);

                foreach (var tbl in node.Tables)
                {
                    if (string.IsNullOrWhiteSpace(tbl.TableName)) continue;
                    MutableTable srcEntry;
                    if (tbl.IsCte)
                    {
                        if (string.Equals(tbl.TableName, cteTargetName, StringComparison.OrdinalIgnoreCase)) continue;
                        srcEntry = acc.GetOrAddCteTable(tbl.TableName);
                    }
                    else
                    {
                        srcEntry = acc.GetOrAddTable(tbl);
                    }

                    if (!string.Equals(srcEntry.Id, cteTarget.Id, StringComparison.Ordinal) && seenSrcIds.Add(srcEntry.Id))
                    {
                        var edge = acc.GetOrAddEdge(srcEntry.Id, cteTarget.Id, TableOperation.Read, LineageEdgeKind.Direct);
                        edge.AddSourceNodeId(node.Id);
                        edge.LineNumbers.Add(node.Span.StartLine);
                    }
                }
                continue;
            }

            var nonCteTables = node.Tables.Where(t => !t.IsCte && !string.IsNullOrWhiteSpace(t.TableName)).ToList();
            if (nonCteTables.Count == 0 && node.TargetTable is null)
            {
                // Still propagate variable assignments in SET nodes that don't reference tables
                if (node.Kind == FlowNodeKind.Set && varSources.Count > 0)
                {
                    TryPropagateSetAssignment(node, varSources);
                }
                continue;
            }

            var isViewBuildNode = node.Kind == FlowNodeKind.Select && node.TargetTable is { IsView: true };

            MutableTable? targetEntry = null;
            TableReference? targetRef = null;
            if (node.TargetTable is { IsCte: false } tr &&
                !string.IsNullOrWhiteSpace(tr.TableName))
            {
                targetRef = tr;
                targetEntry = acc.GetOrAddTable(tr, recordOperation: !isViewBuildNode);
            }

            var readFilterStatus = new Dictionary<string, bool>(StringComparer.Ordinal);
            var readEntries = new List<MutableTable>();
            foreach (var tbl in nonCteTables)
            {
                if (isViewBuildNode && tbl.IsView &&
                    string.Equals(tbl.FullName, node.TargetTable!.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Avoid double-counting the target table when already recorded via node.TargetTable
                if (targetRef is not null &&
                    tbl.Operation == targetRef.Operation &&
                    string.Equals(tbl.FullName, targetRef.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var entry = acc.GetOrAddTable(tbl);
                if (tbl.Operation == TableOperation.Read)
                {
                    if (!readFilterStatus.TryGetValue(entry.Id, out var prevFilterOnly))
                    {
                        readFilterStatus[entry.Id] = tbl.IsFilterOnly;
                        readEntries.Add(entry);
                    }
                    else
                    {
                        readFilterStatus[entry.Id] = prevFilterOnly && tbl.IsFilterOnly;
                    }
                }
            }

            // Track variable assignments from SELECT ... INTO var or T-SQL SELECT @var = ...
            if (node.Kind == FlowNodeKind.Select && targetRef is null && readEntries.Count > 0)
            {
                var readIds = readEntries.Select(e => e.Id).Distinct(StringComparer.Ordinal).ToList();
                foreach (var varName in ExtractAssignedSelectVariables(node.SqlSnippet))
                {
                    varSources[varName] = new VariableSourceInfo(readIds, node.Id, node.Span.StartLine);
                }
            }
            else if (node.Kind == FlowNodeKind.Set && varSources.Count > 0)
            {
                TryPropagateSetAssignment(node, varSources);
            }

            var isDmlOrView = node.Kind is FlowNodeKind.Insert or FlowNodeKind.Update or FlowNodeKind.Delete or FlowNodeKind.Merge || isViewBuildNode;
            if (targetEntry is null || !isDmlOrView)
            {
                continue;
            }

            var targetOp = targetRef!.Operation;
            foreach (var srcEntry in readEntries)
            {
                if (string.Equals(srcEntry.Id, targetEntry.Id, StringComparison.Ordinal))
                {
                    if (!readFilterStatus[srcEntry.Id])
                    {
                        targetEntry.SelfOperations.Add(targetOp);
                    }
                    continue;
                }

                var edge = acc.GetOrAddEdge(srcEntry.Id, targetEntry.Id, targetOp, LineageEdgeKind.Direct);
                edge.AddSourceNodeId(node.Id);
                edge.LineNumbers.Add(node.Span.StartLine);
            }

            // Indirect Lineage (only for DML nodes with tracked upstream variables)
            if (varSources.Count == 0 || isViewBuildNode)
            {
                continue;
            }

            void AddIndirectEdges(string text, LineageEdgeKind kind, string? extraNodeId)
            {
                foreach (var (varName, srcInfo) in varSources)
                {
                    if (!ContainsVariable(text, varName)) continue;
                    foreach (var srcId in srcInfo.TableIds)
                    {
                        if (string.Equals(srcId, targetEntry.Id, StringComparison.Ordinal)) continue;
                        if (acc.HasEdge(srcId, targetEntry.Id, targetOp, LineageEdgeKind.Direct)) continue;
                        if (kind == LineageEdgeKind.ConditionGuard &&
                            acc.HasEdge(srcId, targetEntry.Id, targetOp, LineageEdgeKind.VariableData))
                        {
                            continue;
                        }

                        var edge = acc.GetOrAddEdge(srcId, targetEntry.Id, targetOp, kind);
                        edge.ViaVariables.Add(varName);
                        edge.AddSourceNodeId(srcInfo.SourceNodeId);
                        if (extraNodeId is not null) edge.AddSourceNodeId(extraNodeId);
                        edge.AddSourceNodeId(node.Id);
                        edge.LineNumbers.Add(node.Span.StartLine);
                    }
                }
            }

            // 1. VariableData: DML directly references a tracked variable in SET/VALUES/WHERE
            AddIndirectEdges(node.SqlSnippet, LineageEdgeKind.VariableData, null);

            // 2. ConditionGuard: DML is guarded by ancestor IF/WHILE condition referencing tracked variable(s)
            if (!string.IsNullOrEmpty(node.ParentGroupId))
            {
                var visitedGroups = new HashSet<string>(StringComparer.Ordinal);
                var currentGroupId = node.ParentGroupId;
                while (!string.IsNullOrEmpty(currentGroupId) && visitedGroups.Add(currentGroupId))
                {
                    if (groupConditions.TryGetValue(currentGroupId, out var condNodes))
                    {
                        foreach (var condNode in condNodes)
                        {
                            var condText = condNode.Details?.ConditionSummary ?? condNode.SqlSnippet;
                            if (!string.IsNullOrWhiteSpace(condText))
                            {
                                AddIndirectEdges(condText, LineageEdgeKind.ConditionGuard, condNode.Id);
                            }
                        }
                    }

                    currentGroupId = groupById.TryGetValue(currentGroupId, out var grp)
                        ? grp.ParentGroupId
                        : null;
                }
            }
        }
    }

    private static List<string> ExtractAssignedSelectVariables(string sqlSnippet)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(sqlSnippet))
        {
            return result;
        }

        // Oracle / PG / MySQL: SELECT ... [BULK COLLECT] INTO [STRICT] var1, var2 FROM ...
        var intoMatch = SelectIntoVarsRegex().Match(sqlSnippet);
        if (intoMatch.Success)
        {
            var rawVars = intoMatch.Groups["vars"].Value;
            foreach (var part in rawVars.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!part.Any(char.IsWhiteSpace) && !part.Contains('(') && !NonVariableWords.Contains(part))
                {
                    result.Add(part);
                }
            }
        }

        // T-SQL: SELECT @var = expr, @var2 = expr FROM ...
        var fromIdx = Regex.Match(sqlSnippet, @"\bFROM\b", RegexOptions.IgnoreCase).Index;
        var selectHeader = fromIdx > 0 ? sqlSnippet[..fromIdx] : sqlSnippet;
        foreach (Match m in TSqlSelectVarAssignRegex().Matches(selectHeader))
        {
            var varName = m.Groups["var"].Value;
            if (!string.IsNullOrWhiteSpace(varName) && !result.Contains(varName, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(varName);
            }
        }

        return result;
    }

    private static void TryPropagateSetAssignment(FlowNode setNode, Dictionary<string, VariableSourceInfo> varSources)
    {
        if (string.IsNullOrWhiteSpace(setNode.SqlSnippet))
        {
            return;
        }

        var match = SetVarAssignRegex().Match(setNode.SqlSnippet);
        if (!match.Success)
        {
            return;
        }

        var lhs = match.Groups["lhs"].Value.Trim();
        var rhs = match.Groups["rhs"].Value;
        if (string.IsNullOrWhiteSpace(lhs) || string.IsNullOrWhiteSpace(rhs))
        {
            return;
        }

        var propagatedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (varName, srcInfo) in varSources)
        {
            if (ContainsVariable(rhs, varName))
            {
                foreach (var id in srcInfo.TableIds)
                {
                    propagatedIds.Add(id);
                }
            }
        }

        if (propagatedIds.Count > 0)
        {
            varSources[lhs] = new VariableSourceInfo(propagatedIds.ToList(), setNode.Id, setNode.Span.StartLine);
        }
    }

    private static bool ContainsVariable(string text, string varName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(varName))
        {
            return false;
        }

        var pattern = varName.StartsWith('@')
            ? $@"(?<![a-zA-Z0-9_@]){Regex.Escape(varName)}(?![a-zA-Z0-9_])"
            : $@"(?<![a-zA-Z0-9_$.@]){Regex.Escape(varName)}(?![a-zA-Z0-9_$])";
        return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);
    }

    private static DataLineageGraph BuildResult(LineageAccumulator acc)
    {
        return new DataLineageGraph(
            Clusters: acc.Clusters.Values
                .OrderBy(c => c.Kind)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => new LineageCluster(c.Id, c.Name, c.Kind, c.TableCount))
                .ToList(),
            Tables: acc.Tables.Values
                .Select(t => new LineageTableNode(
                    t.Id,
                    t.FullName,
                    t.TableName,
                    t.Server,
                    t.Database,
                    t.Schema,
                    t.ClusterId,
                    t.Operations.OrderBy(o => o).ToList(),
                    t.ReferenceCount,
                    t.IsTempTable,
                    t.IsVirtualTriggerTable,
                    t.SelfOperations.OrderBy(o => o).ToList(),
                    t.IsView,
                    t.IsCte))
                .ToList(),
            Edges: acc.Edges.Values
                .Select(e => new LineageEdge(
                    e.Id,
                    e.SourceTableId,
                    e.TargetTableId,
                    e.Operation,
                    e.EdgeKind == LineageEdgeKind.Direct ? e.SourceNodeIds.Count : e.LineNumbers.Count,
                    e.SourceNodeIds,
                    e.LineNumbers.ToList(),
                    e.EdgeKind,
                    e.ViaVariables.Count > 0 ? e.ViaVariables.ToList() : null))
                .ToList()
        );
    }
}
