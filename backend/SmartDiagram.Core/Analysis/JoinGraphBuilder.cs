using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Analysis;

public static class JoinGraphBuilder
{
    private sealed class MutableJoinTable(
        string id,
        string fullName,
        string tableName,
        string? server,
        string? database,
        string? schema,
        bool isView,
        bool isFilterOnly)
    {
        public string Id { get; } = id;
        public string FullName { get; } = fullName;
        public string TableName { get; } = tableName;
        public string? Server { get; } = server;
        public string? Database { get; } = database;
        public string? Schema { get; } = schema;
        public bool IsView { get; set; } = isView;
        public bool IsFilterOnly { get; set; } = isFilterOnly;
        public List<string> Aliases { get; } = [];
        public List<string> JoinColumns { get; } = [];
        public List<string> SelectedColumns { get; } = [];
        public List<TableSelectedColumn> SelectedColumnMappings { get; } = [];
        public List<string> BranchIds { get; } = [];
        public List<string> DmlOperations { get; } = [];
        public HashSet<string> SeenAliases { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenColumns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenSelectedColumns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenMappingKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenBranchIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> SeenDmlOps { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void AddSelectedColumn(string col)
        {
            if (!string.IsNullOrWhiteSpace(col) && SeenSelectedColumns.Add(col))
            {
                SelectedColumns.Add(col);
            }
        }

        public void AddMapping(string sourceCol, string? outputName, bool isComputed)
        {
            if (string.IsNullOrWhiteSpace(sourceCol)) return;
            AddSelectedColumn(sourceCol);
            var key = $"{sourceCol}->{outputName ?? string.Empty}";
            if (SeenMappingKeys.Add(key))
            {
                SelectedColumnMappings.Add(new TableSelectedColumn(sourceCol, outputName, isComputed));
            }
        }

        public void AddBranchId(string? branchId)
        {
            if (!string.IsNullOrWhiteSpace(branchId) && SeenBranchIds.Add(branchId))
            {
                BranchIds.Add(branchId);
            }
        }

        public void AddDmlOperation(string? op)
        {
            if (!string.IsNullOrWhiteSpace(op) && SeenDmlOps.Add(op))
            {
                DmlOperations.Add(op);
            }
        }
    }

    private sealed class MutableJoinEdge(string id, string sourceId, string targetId, JoinEdgeKind kind, bool isPlus, bool isFilterSubquery)
    {
        public string Id { get; } = id;
        public string SourceTableId { get; } = sourceId;
        public string TargetTableId { get; } = targetId;
        public JoinEdgeKind JoinKind { get; set; } = kind;
        public bool IsOracleOuterPlus { get; set; } = isPlus;
        public bool IsFilterSubquery { get; set; } = isFilterSubquery;
        public List<JoinColumnPair> ColumnPairs { get; } = [];
        public List<string> BranchIds { get; } = [];
        public HashSet<string> SeenPairs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenBranchIds { get; } = new(StringComparer.Ordinal);
        public SortedSet<int> LineNumbers { get; } = [];

        public void AddBranchId(string? branchId)
        {
            if (!string.IsNullOrWhiteSpace(branchId) && SeenBranchIds.Add(branchId))
            {
                BranchIds.Add(branchId);
            }
        }
    }

    private sealed class MutableBranchMeta(
        string id,
        string label,
        int startLine,
        string? statementKind = null,
        string? targetTable = null,
        string? nodeId = null)
    {
        public string Id { get; } = id;
        public string Label { get; } = label;
        public int StartLine { get; } = startLine;
        public string? StatementKind { get; } = statementKind;
        public string? TargetTable { get; } = targetTable;
        public string? NodeId { get; } = nodeId;
        public HashSet<string> TableIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> EdgeIds { get; } = new(StringComparer.Ordinal);
    }

    public static JoinGraph Build(IReadOnlyList<FlowNode> nodes)
    {
        var tables = new Dictionary<string, MutableJoinTable>(StringComparer.OrdinalIgnoreCase);
        var edges = new Dictionary<string, MutableJoinEdge>(StringComparer.OrdinalIgnoreCase);
        var branchOrder = new List<string>();
        var branchMeta = new Dictionary<string, MutableBranchMeta>(StringComparer.Ordinal);
        var viewProjectionsByView = new Dictionary<string, ViewProjectionSummary>(StringComparer.OrdinalIgnoreCase);
        var dmlProjections = new List<ViewProjectionSummary>();
        var fallbackSelectProjections = new List<ViewProjectionSummary>();
        var tblSeq = 0;
        var edgeSeq = 0;

        static string GetClusterKey(TableReference tbl) =>
            !string.IsNullOrWhiteSpace(tbl.Server)
                ? $"s:{tbl.Server.Trim()}"
                : !string.IsNullOrWhiteSpace(tbl.Database)
                    ? $"d:{tbl.Database.Trim()}"
                    : "local";

        MutableJoinTable GetOrAddTable(TableReference tbl, bool relIsFilter)
        {
            var clusterKey = GetClusterKey(tbl);
            var key = $"{clusterKey}:{tbl.TableName}";
            if (!tables.TryGetValue(key, out var entry))
            {
                entry = new MutableJoinTable(
                    $"jt_{++tblSeq}",
                    tbl.FullName,
                    tbl.TableName,
                    tbl.Server,
                    tbl.Database,
                    tbl.Schema,
                    tbl.IsView,
                    relIsFilter);
                tables[key] = entry;
            }
            else if (!relIsFilter)
            {
                entry.IsFilterOnly = false;
            }

            if (tbl.IsView) entry.IsView = true;
            // Keep filter-subquery aliases off main data tables so 'a'/'b' from NOT EXISTS don't leak
            if ((!relIsFilter || entry.IsFilterOnly) &&
                !string.IsNullOrWhiteSpace(tbl.Alias) &&
                entry.SeenAliases.Add(tbl.Alias))
            {
                entry.Aliases.Add(tbl.Alias);
            }
            return entry;
        }

        MutableBranchMeta? EnsureBranchMeta(
            string? branchId,
            string? branchLabel,
            int line,
            string? statementKind = null,
            string? targetTable = null,
            string? nodeId = null)
        {
            if (string.IsNullOrWhiteSpace(branchId)) return null;
            if (!branchMeta.TryGetValue(branchId, out var meta))
            {
                meta = new MutableBranchMeta(branchId, branchLabel ?? branchId, line, statementKind, targetTable, nodeId);
                branchMeta[branchId] = meta;
                branchOrder.Add(branchId);
            }
            return meta;
        }

        foreach (var node in nodes)
        {
            if (node.Kind == FlowNodeKind.CommentedBlock)
            {
                continue;
            }

            string? nodeEffectiveBranchId = node.Details?.BranchId;
            if (!string.IsNullOrWhiteSpace(nodeEffectiveBranchId))
            {
                EnsureBranchMeta(
                    nodeEffectiveBranchId,
                    node.Details?.BranchLabel,
                    node.Span.StartLine,
                    "view",
                    node.TargetTable?.TableName,
                    node.Id);
            }
            else if (node.Details?.JoinRelations is { Count: > 0 } &&
                     node.Kind is FlowNodeKind.Insert or FlowNodeKind.Update or FlowNodeKind.Delete or FlowNodeKind.Merge or FlowNodeKind.Select)
            {
                var stmtKind = node.Kind.ToString().ToLowerInvariant();
                var targetName = node.TargetTable?.TableName;
                nodeEffectiveBranchId = $"stmt_{node.Id}";
                var branchLabel = $"L{node.Span.StartLine} · {node.Kind.ToString().ToUpperInvariant()} {targetName ?? node.Label}";
                EnsureBranchMeta(nodeEffectiveBranchId, branchLabel, node.Span.StartLine, stmtKind, targetName, node.Id);
            }

            if (node.Details?.JoinRelations is { Count: > 0 } relations)
            {
                foreach (var rel in relations)
                {
                    if (rel.LeftTable.IsCte || rel.RightTable.IsCte ||
                        string.IsNullOrWhiteSpace(rel.LeftTable.TableName) ||
                        string.IsNullOrWhiteSpace(rel.RightTable.TableName))
                    {
                        continue;
                    }

                    var src = GetOrAddTable(rel.LeftTable, rel.IsFilterSubquery);
                    var dst = GetOrAddTable(rel.RightTable, rel.IsFilterSubquery);
                    if (string.Equals(src.Id, dst.Id, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var relBranchId = rel.BranchId ?? nodeEffectiveBranchId;
                    src.AddBranchId(relBranchId);
                    dst.AddBranchId(relBranchId);

                    foreach (var pair in rel.ColumnPairs)
                    {
                        if (!string.IsNullOrWhiteSpace(pair.LeftColumn) && src.SeenColumns.Add(pair.LeftColumn))
                        {
                            src.JoinColumns.Add(pair.LeftColumn);
                        }
                        if (!string.IsNullOrWhiteSpace(pair.RightColumn) && dst.SeenColumns.Add(pair.RightColumn))
                        {
                            dst.JoinColumns.Add(pair.RightColumn);
                        }
                    }

                    var edgeKey = $"{src.Id}->{dst.Id}";
                    if (!edges.TryGetValue(edgeKey, out var edge))
                    {
                        edge = new MutableJoinEdge($"je_{++edgeSeq}", src.Id, dst.Id, rel.JoinKind, rel.IsOracleOuterPlus, rel.IsFilterSubquery);
                        edges[edgeKey] = edge;
                    }
                    else
                    {
                        if (JoinPriority(rel.JoinKind) > JoinPriority(edge.JoinKind))
                        {
                            edge.JoinKind = rel.JoinKind;
                        }
                        if (rel.IsOracleOuterPlus)
                        {
                            edge.IsOracleOuterPlus = true;
                        }
                        if (!rel.IsFilterSubquery)
                        {
                            edge.IsFilterSubquery = false;
                        }
                    }

                    edge.AddBranchId(relBranchId);
                    if (relBranchId is not null && branchMeta.TryGetValue(relBranchId, out var bMeta))
                    {
                        bMeta.TableIds.Add(src.Id);
                        bMeta.TableIds.Add(dst.Id);
                        bMeta.EdgeIds.Add(edge.Id);
                    }

                    foreach (var pair in rel.ColumnPairs)
                    {
                        var pk = $"{pair.LeftColumn}={pair.RightColumn}";
                        if (edge.SeenPairs.Add(pk))
                        {
                            edge.ColumnPairs.Add(pair);
                        }
                        if (pair.Line > 0) edge.LineNumbers.Add(pair.Line);
                    }

                    if (rel.Line > 0) edge.LineNumbers.Add(rel.Line);
                }
            }

            if (node.Kind == FlowNodeKind.Select &&
                !node.Label.StartsWith("CTE ", StringComparison.OrdinalIgnoreCase) &&
                node.Details?.SelectedColumns is { Count: > 0 } selCols)
            {
                if (node.TargetTable is { IsView: true } viewRef)
                {
                    if (!viewProjectionsByView.TryGetValue(viewRef.FullName, out var existing) ||
                        string.Equals(node.Details?.BranchId, "outer", StringComparison.Ordinal) ||
                        selCols.Count > existing.Columns.Count)
                    {
                        viewProjectionsByView[viewRef.FullName] = new ViewProjectionSummary(
                            viewRef.FullName,
                            selCols,
                            node.Span.StartLine,
                            OperationKind: "view",
                            BranchId: null,
                            TargetTableName: viewRef.TableName);
                    }
                }
                else if (node.Details?.JoinRelations is { Count: > 0 })
                {
                    fallbackSelectProjections.Add(new ViewProjectionSummary(
                        "SELECT Query",
                        selCols,
                        node.Span.StartLine,
                        OperationKind: "select",
                        BranchId: nodeEffectiveBranchId));
                }
            }
            else if (node.Kind is FlowNodeKind.Insert or FlowNodeKind.Update or FlowNodeKind.Delete or FlowNodeKind.Merge &&
                     node.Details?.JoinRelations is { Count: > 0 } &&
                     node.TargetTable is { } dmlTarget)
            {
                var opKind = node.Kind.ToString().ToLowerInvariant();
                var targetKey = $"{GetClusterKey(dmlTarget)}:{dmlTarget.TableName}";
                if (tables.TryGetValue(targetKey, out var directTargetTable))
                {
                    directTargetTable.AddDmlOperation(opKind);
                }

                dmlProjections.Add(new ViewProjectionSummary(
                    dmlTarget.FullName,
                    node.Details?.SelectedColumns ?? Array.Empty<SelectedColumnInfo>(),
                    node.Span.StartLine,
                    OperationKind: opKind,
                    BranchId: nodeEffectiveBranchId,
                    TargetTableName: dmlTarget.TableName));
            }
        }

        var tableByName = new Dictionary<string, List<MutableJoinTable>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables.Values)
        {
            if (!tableByName.TryGetValue(t.TableName, out var list))
            {
                list = [];
                tableByName[t.TableName] = list;
            }
            list.Add(t);
        }

        var projections = viewProjectionsByView.Count > 0
            ? viewProjectionsByView.Values.ToList()
            : dmlProjections.Count > 0
                ? dmlProjections
                : fallbackSelectProjections;

        // Map explicit projection outputs back to source table cards (for View/Select or single-DML views)
        IReadOnlyList<ViewProjectionSummary> mappingSources = viewProjectionsByView.Count > 0 || dmlProjections.Count <= 1
            ? projections
            : Array.Empty<ViewProjectionSummary>();

        foreach (var proj in mappingSources)
        {
            foreach (var sc in proj.Columns)
            {
                if (string.IsNullOrWhiteSpace(sc.SourceTable) ||
                    !tableByName.TryGetValue(sc.SourceTable, out var matched))
                {
                    continue;
                }

                var srcColLabel = sc.SourceColumns is { Count: > 1 }
                    ? string.Join(", ", sc.SourceColumns)
                    : sc.SourceColumn;
                if (string.IsNullOrWhiteSpace(srcColLabel)) continue;

                foreach (var jt in matched)
                {
                    jt.AddMapping(srcColLabel, sc.OutputName, sc.IsComputed);
                    if (sc.SourceColumns is { Count: > 1 })
                    {
                        foreach (var individualCol in sc.SourceColumns)
                        {
                            jt.AddSelectedColumn(individualCol);
                        }
                    }
                }
            }
        }

        // Fill any remaining selected columns from inner branches / union tables
        foreach (var node in nodes)
        {
            if (node.Kind == FlowNodeKind.CommentedBlock) continue;

            if (node.Details?.TableSelectedColumns is { Count: > 0 } byTbl)
            {
                foreach (var (tblName, cols) in byTbl)
                {
                    if (tableByName.TryGetValue(tblName, out var matched))
                    {
                        foreach (var jt in matched)
                        {
                            foreach (var col in cols)
                            {
                                if (!jt.SeenSelectedColumns.Contains(col))
                                {
                                    jt.AddMapping(col, null, false);
                                }
                            }
                        }
                    }
                }
            }
        }

        var branches = branchOrder.Count >= 2
            ? branchOrder
                .Select(id => branchMeta[id])
                .Where(m => m.TableIds.Count > 0 || m.EdgeIds.Count > 0)
                .Select(m => new JoinBranchSummary(m.Id, m.Label, m.StartLine, m.TableIds.Count, m.EdgeIds.Count, m.StatementKind, m.TargetTable, m.NodeId))
                .ToList()
            : null;

        return new JoinGraph(
            Tables: tables.Values
                .Select(t => new JoinTableNode(
                    t.Id,
                    t.FullName,
                    t.TableName,
                    t.Server,
                    t.Database,
                    t.Schema,
                    t.Aliases,
                    t.JoinColumns,
                    t.IsView,
                    t.SelectedColumns.Count > 0 ? t.SelectedColumns : null,
                    t.IsFilterOnly,
                    t.SelectedColumnMappings.Count > 0 ? t.SelectedColumnMappings : null,
                    t.BranchIds.Count > 0 ? t.BranchIds : null,
                    t.DmlOperations.Count > 0 ? t.DmlOperations : null))
                .ToList(),
            Edges: edges.Values
                .Select(e => new JoinGraphEdge(
                    e.Id,
                    e.SourceTableId,
                    e.TargetTableId,
                    e.JoinKind,
                    e.IsOracleOuterPlus,
                    e.ColumnPairs,
                    e.LineNumbers.ToList(),
                    e.IsFilterSubquery,
                    e.BranchIds.Count > 0 ? e.BranchIds : null))
                .ToList(),
            Projections: projections.Count > 0 ? projections : null,
            Branches: branches is { Count: >= 2 } ? branches : null
        );
    }

    private static int JoinPriority(JoinEdgeKind kind) => kind switch
    {
        JoinEdgeKind.Full => 4,
        JoinEdgeKind.Left => 3,
        JoinEdgeKind.Right => 3,
        JoinEdgeKind.Inner => 2,
        JoinEdgeKind.Cross => 1,
        _ => 0
    };
}
