using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Analysis;

public static class CrossObjectLinker
{
    private sealed record IndexedCallable(
        string FileId,
        SqlObjectSummary Summary
    );

    private sealed record IndexedTrigger(
        string FileId,
        SqlObjectSummary Summary,
        string NormalizedFullTable,
        string NormalizedShortTable,
        HashSet<string> Events
    );

    public static IReadOnlyList<CrossObjectLink> Link(IReadOnlyList<WorkspaceFileResult> files)
    {
        var callablesByFull = new Dictionary<string, List<IndexedCallable>>(StringComparer.OrdinalIgnoreCase);
        var callablesByShort = new Dictionary<string, List<IndexedCallable>>(StringComparer.OrdinalIgnoreCase);
        var viewsByFull = new Dictionary<string, List<IndexedCallable>>(StringComparer.OrdinalIgnoreCase);
        var viewsByShort = new Dictionary<string, List<IndexedCallable>>(StringComparer.OrdinalIgnoreCase);
        var triggers = new List<IndexedTrigger>();

        foreach (var file in files)
        {
            foreach (var obj in file.Document.Objects)
            {
                if (obj.Kind is "Procedure" or "Function")
                {
                    var normFull = NormalizeIdentifier(obj.Name);
                    var normShort = StripSchemaPrefix(normFull);
                    var entry = new IndexedCallable(file.FileId, obj);

                    AddToBucket(callablesByFull, normFull, entry);
                    AddToBucket(callablesByShort, normShort, entry);
                }
                else if (obj.Kind == "View")
                {
                    var normFull = NormalizeIdentifier(obj.Name);
                    var normShort = StripSchemaPrefix(normFull);
                    var entry = new IndexedCallable(file.FileId, obj);

                    AddToBucket(viewsByFull, normFull, entry);
                    AddToBucket(viewsByShort, normShort, entry);
                }
                else if (obj.Kind == "Trigger" && !string.IsNullOrWhiteSpace(obj.TargetTable))
                {
                    var normFull = NormalizeIdentifier(obj.TargetTable);
                    var normShort = StripSchemaPrefix(normFull);
                    var events = (obj.TriggerEvents ?? Array.Empty<string>())
                        .Select(e => e.Trim().ToUpperInvariant())
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    triggers.Add(new IndexedTrigger(file.FileId, obj, normFull, normShort, events));
                }
            }
        }

        var links = new List<CrossObjectLink>();
        var linkSeq = 0;

        foreach (var file in files)
        {
            foreach (var node in file.Document.Nodes)
            {
                if (node.Kind == FlowNodeKind.Exec &&
                    node.Details is { IsDynamicSql: false, ExecTarget: not null and not "" })
                {
                    var targetKey = NormalizeIdentifier(node.Details.ExecTarget);
                    var targetShort = StripSchemaPrefix(targetKey);

                    var match = FindCallableMatch(callablesByFull, targetKey, file.FileId)
                        ?? FindCallableMatch(callablesByShort, targetShort, file.FileId);

                    if (match is not null)
                    {
                        links.Add(new CrossObjectLink(
                            LinkId: $"lnk_{++linkSeq}",
                            Kind: CrossObjectLinkKind.ExecCall,
                            SourceFileId: file.FileId,
                            SourceNodeId: node.Id,
                            TargetFileId: match.FileId,
                            TargetObjectId: match.Summary.Id,
                            TargetObjectName: match.Summary.Name,
                            TriggerTable: null,
                            TriggerEvents: null));
                    }
                }
                else if (node.Kind is FlowNodeKind.Insert or FlowNodeKind.Update or FlowNodeKind.Delete or FlowNodeKind.Merge &&
                         node.TargetTable is not null &&
                         string.IsNullOrWhiteSpace(node.TargetTable.Server))
                {
                    var opEvent = node.Kind switch
                    {
                        FlowNodeKind.Insert => "INSERT",
                        FlowNodeKind.Update => "UPDATE",
                        FlowNodeKind.Delete => "DELETE",
                        FlowNodeKind.Merge => "MERGE",
                        _ => string.Empty
                    };

                    var nodeTableFull = NormalizeIdentifier(node.TargetTable.FullName);
                    var nodeTableShort = NormalizeIdentifier(node.TargetTable.TableName);

                    foreach (var trig in triggers)
                    {
                        var tableMatches =
                            string.Equals(trig.NormalizedFullTable, nodeTableFull, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(trig.NormalizedShortTable, nodeTableShort, StringComparison.OrdinalIgnoreCase);

                        if (!tableMatches)
                        {
                            continue;
                        }

                        var eventMatches = trig.Events.Count == 0 ||
                                           (opEvent == "MERGE"
                                               ? trig.Events.Overlaps(["INSERT", "UPDATE", "DELETE"])
                                               : trig.Events.Contains(opEvent));

                        if (!eventMatches)
                        {
                            continue;
                        }

                        links.Add(new CrossObjectLink(
                            LinkId: $"lnk_{++linkSeq}",
                            Kind: CrossObjectLinkKind.TriggerFire,
                            SourceFileId: file.FileId,
                            SourceNodeId: node.Id,
                            TargetFileId: trig.FileId,
                            TargetObjectId: trig.Summary.Id,
                            TargetObjectName: trig.Summary.Name,
                            TriggerTable: trig.Summary.TargetTable,
                            TriggerEvents: trig.Summary.TriggerEvents));
                    }
                }

                if (viewsByFull.Count > 0 &&
                    node.Kind is not (FlowNodeKind.Start or FlowNodeKind.End or FlowNodeKind.TriggerEntry or FlowNodeKind.CommentedBlock))
                {
                    var linkedViewKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var tbl in node.Tables)
                    {
                        if (tbl.Operation != TableOperation.Read || tbl.IsCte || !string.IsNullOrWhiteSpace(tbl.Server))
                        {
                            continue;
                        }

                        var tblFull = NormalizeIdentifier(tbl.FullName);
                        var tblShort = NormalizeIdentifier(tbl.TableName);

                        if (node.TargetTable is { IsView: true } selfView)
                        {
                            var selfFull = NormalizeIdentifier(selfView.FullName);
                            if (string.Equals(tblFull, selfFull, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                        }

                        var viewMatch = FindCallableMatch(viewsByFull, tblFull, file.FileId)
                            ?? FindCallableMatch(viewsByShort, tblShort, file.FileId);

                        if (viewMatch is null) continue;
                        var dedupKey = $"{viewMatch.FileId}:{viewMatch.Summary.Id}";
                        if (!linkedViewKeys.Add(dedupKey)) continue;

                        links.Add(new CrossObjectLink(
                            LinkId: $"lnk_{++linkSeq}",
                            Kind: CrossObjectLinkKind.ViewRef,
                            SourceFileId: file.FileId,
                            SourceNodeId: node.Id,
                            TargetFileId: viewMatch.FileId,
                            TargetObjectId: viewMatch.Summary.Id,
                            TargetObjectName: viewMatch.Summary.Name,
                            TriggerTable: null,
                            TriggerEvents: null));
                    }
                }
            }
        }

        return links;
    }

    private static IndexedCallable? FindCallableMatch(
        Dictionary<string, List<IndexedCallable>> bucket,
        string key,
        string sourceFileId)
    {
        if (!bucket.TryGetValue(key, out var list) || list.Count == 0)
        {
            return null;
        }

        // Prefer matching a callable in another file if available, else same file
        return list.FirstOrDefault(x => !string.Equals(x.FileId, sourceFileId, StringComparison.Ordinal))
            ?? list[0];
    }

    private static void AddToBucket(
        Dictionary<string, List<IndexedCallable>> dict,
        string key,
        IndexedCallable entry)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (!dict.TryGetValue(key, out var list))
        {
            list = [];
            dict[key] = list;
        }
        list.Add(entry);
    }

    public static string NormalizeIdentifier(string raw)
    {
        return raw
            .Replace("[", string.Empty, StringComparison.Ordinal)
            .Replace("]", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("\"", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();
    }

    private static string StripSchemaPrefix(string normalized)
    {
        var idx = normalized.LastIndexOf('.');
        return idx >= 0 && idx + 1 < normalized.Length ? normalized[(idx + 1)..] : normalized;
    }
}
