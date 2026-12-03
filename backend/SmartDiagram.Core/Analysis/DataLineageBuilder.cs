using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Analysis;

public static class DataLineageBuilder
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
        public HashSet<TableOperation> Operations { get; } = [];
        public HashSet<TableOperation> SelfOperations { get; } = [];
        public int ReferenceCount { get; set; }
    }

    private sealed class MutableEdge(string id, string sourceTableId, string targetTableId, TableOperation operation)
    {
        public string Id { get; } = id;
        public string SourceTableId { get; } = sourceTableId;
        public string TargetTableId { get; } = targetTableId;
        public TableOperation Operation { get; } = operation;
        public List<string> SourceNodeIds { get; } = [];
        public SortedSet<int> LineNumbers { get; } = [];
    }

    public static DataLineageGraph Build(IReadOnlyList<FlowNode> nodes)
    {
        var clusters = new Dictionary<string, MutableCluster>(StringComparer.OrdinalIgnoreCase);
        var tables = new Dictionary<string, MutableTable>(StringComparer.OrdinalIgnoreCase);
        var edges = new Dictionary<string, MutableEdge>(StringComparer.OrdinalIgnoreCase);

        var clusterSeq = 0;
        var tableSeq = 0;
        var edgeSeq = 0;

        MutableCluster GetOrAddCluster(TableReference tbl)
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
            if (!clusters.TryGetValue(key, out var cluster))
            {
                cluster = new MutableCluster($"cl_{++clusterSeq}", name, kind);
                clusters[key] = cluster;
            }

            return cluster;
        }

        MutableTable GetOrAddTable(TableReference tbl, bool recordOperation = true)
        {
            var cluster = GetOrAddCluster(tbl);
            var key = $"{cluster.Id}:{tbl.TableName}";
            if (!tables.TryGetValue(key, out var entry))
            {
                entry = new MutableTable(
                    $"lt_{++tableSeq}",
                    tbl.FullName,
                    tbl.TableName,
                    tbl.Server,
                    tbl.Database,
                    tbl.Schema,
                    cluster.Id,
                    tbl.IsTempTable,
                    tbl.IsVirtualTriggerTable);
                tables[key] = entry;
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

        foreach (var node in nodes)
        {
            if (node.Kind == FlowNodeKind.CommentedBlock)
            {
                continue;
            }

            var nonCteTables = node.Tables.Where(t => !t.IsCte && !string.IsNullOrWhiteSpace(t.TableName)).ToList();
            if (nonCteTables.Count == 0 && node.TargetTable is null)
            {
                continue;
            }

            var isViewBuildNode = node.Kind == FlowNodeKind.Select && node.TargetTable is { IsView: true };

            MutableTable? targetEntry = null;
            if (node.TargetTable is { IsCte: false } targetRef &&
                !string.IsNullOrWhiteSpace(targetRef.TableName))
            {
                targetEntry = GetOrAddTable(targetRef, recordOperation: !isViewBuildNode);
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

                var entry = GetOrAddTable(tbl);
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

            if (targetEntry is not null &&
                (node.Kind is FlowNodeKind.Insert or FlowNodeKind.Update or FlowNodeKind.Delete or FlowNodeKind.Merge || isViewBuildNode))
            {
                var targetOp = node.TargetTable!.Operation;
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

                    var edgeKey = $"{srcEntry.Id}->{targetEntry.Id}:{targetOp}";
                    if (!edges.TryGetValue(edgeKey, out var edge))
                    {
                        edge = new MutableEdge($"le_{++edgeSeq}", srcEntry.Id, targetEntry.Id, targetOp);
                        edges[edgeKey] = edge;
                    }

                    if (!edge.SourceNodeIds.Contains(node.Id))
                    {
                        edge.SourceNodeIds.Add(node.Id);
                    }
                    edge.LineNumbers.Add(node.Span.StartLine);
                }
            }
        }

        return new DataLineageGraph(
            Clusters: clusters.Values
                .OrderBy(c => c.Kind)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => new LineageCluster(c.Id, c.Name, c.Kind, c.TableCount))
                .ToList(),
            Tables: tables.Values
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
                    t.IsView))
                .ToList(),
            Edges: edges.Values
                .Select(e => new LineageEdge(
                    e.Id,
                    e.SourceTableId,
                    e.TargetTableId,
                    e.Operation,
                    e.SourceNodeIds.Count,
                    e.SourceNodeIds,
                    e.LineNumbers.ToList()))
                .ToList()
        );
    }

    public static DataLineageGraph BuildGlobal(IEnumerable<WorkspaceFileResult> files)
    {
        var allNodes = files.SelectMany(f => f.Document.Nodes).ToList();
        return Build(allNodes);
    }
}
