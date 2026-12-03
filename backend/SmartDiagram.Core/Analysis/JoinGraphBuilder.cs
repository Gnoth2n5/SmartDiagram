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
        bool isView)
    {
        public string Id { get; } = id;
        public string FullName { get; } = fullName;
        public string TableName { get; } = tableName;
        public string? Server { get; } = server;
        public string? Database { get; } = database;
        public string? Schema { get; } = schema;
        public bool IsView { get; set; } = isView;
        public List<string> Aliases { get; } = [];
        public List<string> JoinColumns { get; } = [];
        public HashSet<string> SeenAliases { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenColumns { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class MutableJoinEdge(string id, string sourceId, string targetId, JoinEdgeKind kind, bool isPlus)
    {
        public string Id { get; } = id;
        public string SourceTableId { get; } = sourceId;
        public string TargetTableId { get; } = targetId;
        public JoinEdgeKind JoinKind { get; set; } = kind;
        public bool IsOracleOuterPlus { get; set; } = isPlus;
        public List<JoinColumnPair> ColumnPairs { get; } = [];
        public HashSet<string> SeenPairs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SortedSet<int> LineNumbers { get; } = [];
    }

    public static JoinGraph Build(IReadOnlyList<FlowNode> nodes)
    {
        var tables = new Dictionary<string, MutableJoinTable>(StringComparer.OrdinalIgnoreCase);
        var edges = new Dictionary<string, MutableJoinEdge>(StringComparer.OrdinalIgnoreCase);
        var tblSeq = 0;
        var edgeSeq = 0;

        MutableJoinTable GetOrAddTable(TableReference tbl)
        {
            var clusterKey = !string.IsNullOrWhiteSpace(tbl.Server)
                ? $"s:{tbl.Server.Trim()}"
                : !string.IsNullOrWhiteSpace(tbl.Database)
                    ? $"d:{tbl.Database.Trim()}"
                    : "local";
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
                    tbl.IsView);
                tables[key] = entry;
            }

            if (tbl.IsView) entry.IsView = true;
            if (!string.IsNullOrWhiteSpace(tbl.Alias) && entry.SeenAliases.Add(tbl.Alias))
            {
                entry.Aliases.Add(tbl.Alias);
            }
            return entry;
        }

        foreach (var node in nodes)
        {
            if (node.Kind == FlowNodeKind.CommentedBlock || node.Details?.JoinRelations is not { Count: > 0 } relations)
            {
                continue;
            }

            foreach (var rel in relations)
            {
                if (rel.LeftTable.IsCte || rel.RightTable.IsCte ||
                    string.IsNullOrWhiteSpace(rel.LeftTable.TableName) ||
                    string.IsNullOrWhiteSpace(rel.RightTable.TableName))
                {
                    continue;
                }

                var src = GetOrAddTable(rel.LeftTable);
                var dst = GetOrAddTable(rel.RightTable);
                if (string.Equals(src.Id, dst.Id, StringComparison.Ordinal))
                {
                    continue;
                }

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
                    edge = new MutableJoinEdge($"je_{++edgeSeq}", src.Id, dst.Id, rel.JoinKind, rel.IsOracleOuterPlus);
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
                    t.IsView))
                .ToList(),
            Edges: edges.Values
                .Select(e => new JoinGraphEdge(
                    e.Id,
                    e.SourceTableId,
                    e.TargetTableId,
                    e.JoinKind,
                    e.IsOracleOuterPlus,
                    e.ColumnPairs,
                    e.LineNumbers.ToList()))
                .ToList()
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
