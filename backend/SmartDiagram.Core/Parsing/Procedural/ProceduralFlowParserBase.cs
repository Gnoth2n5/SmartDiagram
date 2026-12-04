using System.Diagnostics;
using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.Procedural;

internal sealed class ProceduralFlowParserBase
{
    private sealed record FlowExit(string NodeId, FlowEdgeKind EdgeKind, string? Label);
    private sealed record BuildResult(string? EntryId, List<FlowExit> Exits);

    private sealed class LoopContext(string conditionNodeId)
    {
        public string ConditionNodeId { get; } = conditionNodeId;
        public List<FlowExit> BreakExits { get; } = [];
    }

    private readonly string _dialect;
    private readonly string _rawSql;
    private readonly List<SqlToken> _comments;
    private readonly List<CommentedBlockInfo> _commentedBlocks;
    private readonly ParseOptions _options;

    private readonly List<SqlObjectSummary> _objects = [];
    private readonly List<FlowNode> _nodes = [];
    private readonly List<FlowEdge> _edges = [];
    private readonly List<FlowGroup> _groups = [];
    private readonly List<DiagnosticItem> _diagnostics = [];
    private readonly HashSet<string> _emittedEdgeKeys = [];
    private readonly HashSet<int> _claimedCommentIndexes = [];

    private int _nodeSeq;
    private int _edgeSeq;
    private int _groupSeq;
    private int _objSeq;
    private int _nextCommentBlockIdx;

    public ProceduralFlowParserBase(
        string dialect,
        string rawSql,
        List<SqlToken> comments,
        List<CommentedBlockInfo> commentedBlocks,
        ParseOptions options)
    {
        _dialect = dialect;
        _rawSql = rawSql;
        _comments = comments;
        _commentedBlocks = commentedBlocks;
        _options = options;
    }

    public FlowGraphDocument FinalizeDocument(Stopwatch sw)
    {
        sw.Stop();
        var tableSummaries = BuildTableSummaries();
        var lineage = DataLineageBuilder.Build(_nodes, _edges, _groups);
        var joinGraph = JoinGraphBuilder.Build(_nodes);
        var totalLines = string.IsNullOrEmpty(_rawSql) ? 0 : _rawSql.Count(c => c == '\n') + 1;

        return new FlowGraphDocument(
            Dialect: _dialect,
            Objects: _objects,
            Nodes: _nodes,
            Edges: _edges,
            Groups: _groups,
            Tables: tableSummaries,
            CommentedBlocks: _commentedBlocks,
            Diagnostics: _diagnostics,
            Metrics: new ParseMetrics(
                ParseTimeMs: sw.ElapsedMilliseconds,
                TotalLines: totalLines,
                NodeCount: _nodes.Count,
                EdgeCount: _edges.Count,
                GroupCount: _groups.Count,
                TableCount: tableSummaries.Count,
                CommentedBlockCount: _commentedBlocks.Count),
            Lineage: lineage,
            JoinGraph: joinGraph);
    }

    public void AddDiagnostic(DiagnosticSeverity sev, string msg, int line, int col)
    {
        _diagnostics.Add(new DiagnosticItem(sev, msg, Math.Max(1, line), Math.Max(1, col), null));
    }

    public void BuildObject(
        string objectKind,
        string objectName,
        string? triggerTable,
        IReadOnlyList<string>? triggerEvents,
        string? triggerTiming,
        IReadOnlyList<SqlToken> bodyTokens,
        SourceSpan objectSpan,
        bool inTriggerContext)
    {
        var objId = $"obj_{++_objSeq}";
        _objects.Add(new SqlObjectSummary(objId, objectKind, objectName, triggerTable, triggerEvents, objectSpan));

        string startId;
        if (objectKind == "Trigger")
        {
            startId = $"n_{++_nodeSeq}";
            var evText = triggerEvents is { Count: > 0 } ? string.Join(", ", triggerEvents) : "DML";
            var subtitle = $"{triggerTiming ?? "AFTER"} {evText} ON {triggerTable ?? "table"}";
            _nodes.Add(new FlowNode(
                Id: startId,
                Kind: FlowNodeKind.TriggerEntry,
                Label: $"TRIGGER {objectName}",
                Subtitle: subtitle,
                ParentGroupId: null,
                TargetTable: null,
                Tables: Array.Empty<TableReference>(),
                SqlSnippet: SliceSql(objectSpan, 200),
                LeadingComment: ClaimLeadingComment(objectSpan.StartLine),
                Details: new NodeDetails(null, Array.Empty<string>(), null, null, false, triggerTable, triggerEvents),
                Span: objectSpan,
                IsNoise: false));
        }
        else
        {
            var subtitle = objectKind switch
            {
                "Procedure" => "Stored Procedure",
                "Function" => "SQL Function",
                "AnonymousBlock" => "Anonymous Block",
                _ => null
            };
            var startLabel = objectKind switch
            {
                "Function" => $"FN {objectName}",
                "AnonymousBlock" => objectName,
                _ => $"PROC {objectName}"
            };
            startId = AddTerminalNode(FlowNodeKind.Start, startLabel, subtitle, objectSpan);
        }

        var endId = $"n_{++_nodeSeq}";
        var cursor = 0;
        var body = ParseBlockStatements(bodyTokens, ref cursor, parentGroupId: null, loopCtx: null, endNodeId: endId, inTriggerContext, stopOnEndKeyword: false);

        WireExits([new FlowExit(startId, FlowEdgeKind.Sequential, null)], body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        var endLabel = objectKind == "AnonymousBlock" ? "End Block" : $"End {objectKind}";
        AddEndNodeWithId(endId, endLabel, new SourceSpan(objectSpan.EndLine, 1, objectSpan.EndLine, 1, objectSpan.StartOffset + objectSpan.Length, 0));
    }

    internal static IReadOnlyList<string>? ReadViewColumnHeader(IReadOnlyList<SqlToken> tokens, ref int i)
    {
        if (i >= tokens.Count || !tokens[i].IsSymbol("("))
        {
            return null;
        }

        var cols = new List<string>();
        var pDepth = 1;
        i++;
        while (i < tokens.Count && pDepth > 0)
        {
            var tok = tokens[i];
            if (tok.IsSymbol("(")) pDepth++;
            else if (tok.IsSymbol(")")) pDepth--;
            else if (pDepth == 1 && tok.IsIdentOrWord)
            {
                cols.Add(tok.Value);
            }
            i++;
        }
        return cols;
    }

    public void BuildView(
        string viewName,
        IReadOnlyList<SqlToken> queryTokens,
        SourceSpan objectSpan,
        IReadOnlyList<string>? viewColumns = null)
    {
        queryTokens = UnwrapOuterParens(queryTokens);
        var objId = $"obj_{++_objSeq}";
        _objects.Add(new SqlObjectSummary(objId, "View", viewName, null, null, objectSpan));

        var dotIdx = viewName.LastIndexOf('.');
        var schema = dotIdx > 0 ? viewName[..dotIdx] : null;
        var tableName = dotIdx > 0 ? viewName[(dotIdx + 1)..] : viewName;
        var viewTargetRef = new TableReference(
            Server: null,
            Database: null,
            Schema: schema,
            TableName: tableName,
            FullName: viewName,
            Alias: null,
            Operation: TableOperation.Read,
            IsTempTable: false,
            IsCte: false,
            IsVirtualTriggerTable: false,
            IsFilterOnly: false,
            IsView: true);

        var startId = AddTerminalNode(FlowNodeKind.Start, $"VIEW {viewName}", "SQL View", objectSpan);
        var endId = $"n_{++_nodeSeq}";

        var cursor = 0;
        var cteDefs = new List<(string Name, List<SqlToken> Tokens, SourceSpan Span)>();
        var cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (cursor < queryTokens.Count && queryTokens[cursor].IsKeyword("WITH"))
        {
            cursor++;
            if (cursor < queryTokens.Count && queryTokens[cursor].IsKeyword("RECURSIVE")) cursor++;
            while (cursor < queryTokens.Count)
            {
                if (!queryTokens[cursor].IsIdentOrWord) break;
                var cteNameTok = queryTokens[cursor++];
                var cteName = cteNameTok.Value;
                if (cursor < queryTokens.Count && queryTokens[cursor].IsSymbol("("))
                {
                    var colDepth = 1;
                    cursor++;
                    while (cursor < queryTokens.Count && colDepth > 0)
                    {
                        if (queryTokens[cursor].IsSymbol("(")) colDepth++;
                        else if (queryTokens[cursor].IsSymbol(")")) colDepth--;
                        cursor++;
                    }
                }
                if (cursor < queryTokens.Count && queryTokens[cursor].IsKeyword("AS")) cursor++;
                // Optional PG MATERIALIZED / NOT MATERIALIZED
                if (cursor + 1 < queryTokens.Count && queryTokens[cursor].IsKeyword("NOT") && queryTokens[cursor + 1].IsKeyword("MATERIALIZED")) cursor += 2;
                else if (cursor < queryTokens.Count && queryTokens[cursor].IsKeyword("MATERIALIZED")) cursor++;

                if (cursor >= queryTokens.Count || !queryTokens[cursor].IsSymbol("(")) break;
                cursor++; // consume '('
                var bodyStart = cursor;
                var depth = 1;
                while (cursor < queryTokens.Count && depth > 0)
                {
                    if (queryTokens[cursor].IsSymbol("(")) depth++;
                    else if (queryTokens[cursor].IsSymbol(")")) depth--;
                    if (depth > 0) cursor++;
                }
                var cteBody = queryTokens.Skip(bodyStart).Take(Math.Max(0, cursor - bodyStart)).ToList();
                var endTok = cursor < queryTokens.Count ? queryTokens[cursor] : cteNameTok;
                if (cursor < queryTokens.Count && queryTokens[cursor].IsSymbol(")")) cursor++;

                cteNames.Add(cteName);
                cteDefs.Add((cteName, cteBody, SpanFromTokens(cteNameTok, endTok)));

                if (cursor < queryTokens.Count && queryTokens[cursor].IsSymbol(","))
                {
                    cursor++;
                    continue;
                }
                break;
            }
        }

        var cteNodeIdByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unconsumedCteIds = new HashSet<string>(StringComparer.Ordinal);
        var allCteNodeIds = new List<string>();

        foreach (var (cteName, cteBody, cteSpan) in cteDefs)
        {
            var ext = ProceduralDmlExtractor.Extract(cteBody, inTriggerContext: false, externalCteNames: cteNames);
            var tables = new List<TableReference> { viewTargetRef };
            tables.AddRange(ext.Tables);

            var readTargets = ext.Tables
                .Where(t => !t.IsCte && !string.Equals(t.FullName, viewName, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.TableName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();

            var cteNodeId = $"n_{++_nodeSeq}";
            _nodes.Add(new FlowNode(
                Id: cteNodeId,
                Kind: FlowNodeKind.Select,
                Label: $"CTE {cteName}",
                Subtitle: readTargets.Count > 0 ? $"← {string.Join(", ", readTargets)}" : "Common Table Expression",
                ParentGroupId: null,
                TargetTable: viewTargetRef,
                Tables: tables,
                SqlSnippet: SliceSql(cteSpan, 220),
                LeadingComment: ClaimLeadingComment(cteSpan.StartLine),
                Details: new NodeDetails(null, ext.Joins, ext.WhereSummary, null, false, null, null, ext.JoinRelations, ext.SelectedColumns, ext.SelectedColumnsByTable),
                Span: cteSpan,
                IsNoise: false));

            var parentCtes = ext.Tables
                .Where(t => t.IsCte && cteNodeIdByName.ContainsKey(t.TableName))
                .Select(t => cteNodeIdByName[t.TableName])
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (parentCtes.Count > 0)
            {
                foreach (var pId in parentCtes)
                {
                    AddEdge(pId, cteNodeId, FlowEdgeKind.Sequential, null);
                    unconsumedCteIds.Remove(pId);
                }
            }
            else
            {
                AddEdge(startId, cteNodeId, FlowEdgeKind.Sequential, null);
            }

            cteNodeIdByName[cteName] = cteNodeId;
            unconsumedCteIds.Add(cteNodeId);
            allCteNodeIds.Add(cteNodeId);
        }

        // Split remaining main query by top-level UNION [ALL] / INTERSECT / EXCEPT
        var remaining = queryTokens.Skip(cursor).ToList();
        var branches = SplitViewBranches(remaining);

        if (branches.Count == 0)
        {
            if (allCteNodeIds.Count > 0)
            {
                foreach (var leaf in allCteNodeIds.Where(unconsumedCteIds.Contains))
                {
                    AddEdge(leaf, endId, FlowEdgeKind.Sequential, null);
                }
            }
            else
            {
                AddEdge(startId, endId, FlowEdgeKind.Sequential, null);
            }
        }
        else if (branches.Count == 1 && TrySplitWrappedUnionView(branches[0].Tokens) is { } wrapped)
        {
            var (innerBranches, subAlias, outerSkeleton) = wrapped;
            var derivedAnchors = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
            var derivedProjs = new Dictionary<string, IReadOnlyList<SelectedColumnInfo>>(StringComparer.OrdinalIgnoreCase);
            var derivedKey = !string.IsNullOrWhiteSpace(subAlias) ? subAlias : ProceduralDmlExtractor.DerivedPlaceholderToken;

            var innerNodeIds = new List<string>();
            for (var idx = 0; idx < innerBranches.Count; idx++)
            {
                var (innerTokens, setOp) = innerBranches[idx];
                if (innerTokens.Count == 0) continue;

                var branchIdStr = $"b_{idx + 1}";
                var innerSpan = SpanFromSlice(innerTokens);
                var leadingComment = ClaimLeadingComment(innerSpan.StartLine);
                var branchLabel = BuildBranchLabel(idx + 1, leadingComment);

                var ext = ProceduralDmlExtractor.Extract(
                    innerTokens, inTriggerContext: false, externalCteNames: cteNames, branchId: branchIdStr);
                var tables = new List<TableReference> { viewTargetRef };
                tables.AddRange(ext.Tables);

                if (idx == 0)
                {
                    if (ext.PrimaryAnchor is { } anchor)
                    {
                        derivedAnchors[derivedKey] = anchor;
                    }
                    if (ext.SelectedColumns is { Count: > 0 } cols)
                    {
                        derivedProjs[derivedKey] = cols;
                    }
                }

                var allSources = ext.Tables
                    .Where(t => !string.Equals(t.FullName, viewName, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.TableName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var srcPreview = allSources.Take(3).ToList();
                var srcExtra = allSources.Count > 3 ? $" (+{allSources.Count - 3})" : string.Empty;

                var subParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(setOp)) subParts.Add(setOp);
                if (srcPreview.Count > 0) subParts.Add($"← {string.Join(", ", srcPreview)}{srcExtra}");
                var subtitle = subParts.Count > 0 ? string.Join(" · ", subParts) : "UNION Branch";

                var innerId = $"n_{++_nodeSeq}";
                _nodes.Add(new FlowNode(
                    Id: innerId,
                    Kind: FlowNodeKind.Select,
                    Label: $"{branchLabel} → {tableName}",
                    Subtitle: subtitle,
                    ParentGroupId: null,
                    TargetTable: viewTargetRef,
                    Tables: tables,
                    SqlSnippet: SliceSql(innerSpan, 220),
                    LeadingComment: leadingComment,
                    Details: new NodeDetails(null, ext.Joins, ext.WhereSummary, null, false, null, null,
                        ext.JoinRelations, ext.SelectedColumns, ext.SelectedColumnsByTable, branchIdStr, branchLabel),
                    Span: innerSpan,
                    IsNoise: false));

                innerNodeIds.Add(innerId);
                AddEdge(startId, innerId, FlowEdgeKind.Sequential, null);
            }

            var outerSpan = SpanFromSlice(branches[0].Tokens);
            var outerExt = ProceduralDmlExtractor.Extract(
                outerSkeleton,
                inTriggerContext: false,
                externalCteNames: cteNames,
                branchId: "outer",
                externalDerivedAnchors: derivedAnchors,
                externalDerivedProjections: derivedProjs);
            var outerTables = new List<TableReference> { viewTargetRef };
            outerTables.AddRange(outerExt.Tables);

            var outerProjections = outerExt.SelectedColumns;
            if (viewColumns is { Count: > 0 } && outerProjections is { Count: > 0 })
            {
                outerProjections = outerProjections
                    .Select((c, ci) => ci < viewColumns.Count ? c with { OutputName = viewColumns[ci] } : c)
                    .ToList();
            }

            var outerSources = outerExt.Tables
                .Where(t => !string.Equals(t.FullName, viewName, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.TableName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();
            var outerId = $"n_{++_nodeSeq}";
            _nodes.Add(new FlowNode(
                Id: outerId,
                Kind: FlowNodeKind.Select,
                Label: $"Outer SELECT → {tableName}",
                Subtitle: outerSources.Count > 0 ? $"← {string.Join(", ", outerSources)}" : "View Output",
                ParentGroupId: null,
                TargetTable: viewTargetRef,
                Tables: outerTables,
                SqlSnippet: SliceSql(outerSpan, 220),
                LeadingComment: ClaimLeadingComment(outerSpan.StartLine),
                Details: new NodeDetails(null, outerExt.Joins, outerExt.WhereSummary, null, false, null, null,
                    outerExt.JoinRelations, outerProjections, outerExt.SelectedColumnsByTable, "outer", "Outer SELECT"),
                Span: outerSpan,
                IsNoise: false));

            foreach (var iId in innerNodeIds)
            {
                AddEdge(iId, outerId, FlowEdgeKind.Sequential, null);
            }
            if (innerNodeIds.Count == 0)
            {
                AddEdge(startId, outerId, FlowEdgeKind.Sequential, null);
            }
            AddEdge(outerId, endId, FlowEdgeKind.Sequential, null);
        }
        else
        {
            var isMulti = branches.Count > 1;
            for (var idx = 0; idx < branches.Count; idx++)
            {
                var (branchTokens, setOp) = branches[idx];
                if (branchTokens.Count == 0) continue;

                var branchIdStr = isMulti ? $"b_{idx + 1}" : null;
                var branchSpan = SpanFromSlice(branchTokens);
                var leadingComment = ClaimLeadingComment(branchSpan.StartLine);
                var branchLabel = isMulti ? BuildBranchLabel(idx + 1, leadingComment) : null;
                var ext = ProceduralDmlExtractor.Extract(
                    branchTokens, inTriggerContext: false, externalCteNames: cteNames, branchId: branchIdStr);
                var tables = new List<TableReference> { viewTargetRef };
                tables.AddRange(ext.Tables);

                var allSources = ext.Tables
                    .Where(t => !string.Equals(t.FullName, viewName, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.TableName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var srcPreview = allSources.Take(3).ToList();
                var srcExtra = allSources.Count > 3 ? $" (+{allSources.Count - 3})" : string.Empty;

                var label = isMulti
                    ? $"{branchLabel} → {tableName}"
                    : $"SELECT → {tableName}";
                var subParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(setOp)) subParts.Add(setOp);
                if (srcPreview.Count > 0) subParts.Add($"← {string.Join(", ", srcPreview)}{srcExtra}");
                var subtitle = subParts.Count > 0 ? string.Join(" · ", subParts) : "View Query";

                var branchProjections = ext.SelectedColumns;
                if (idx == 0 && viewColumns is { Count: > 0 } && branchProjections is { Count: > 0 })
                {
                    branchProjections = branchProjections
                        .Select((c, ci) => ci < viewColumns.Count ? c with { OutputName = viewColumns[ci] } : c)
                        .ToList();
                }

                var branchId = $"n_{++_nodeSeq}";
                _nodes.Add(new FlowNode(
                    Id: branchId,
                    Kind: FlowNodeKind.Select,
                    Label: label,
                    Subtitle: subtitle,
                    ParentGroupId: null,
                    TargetTable: viewTargetRef,
                    Tables: tables,
                    SqlSnippet: SliceSql(branchSpan, 220),
                    LeadingComment: leadingComment,
                    Details: new NodeDetails(null, ext.Joins, ext.WhereSummary, null, false, null, null,
                        ext.JoinRelations, branchProjections, ext.SelectedColumnsByTable, branchIdStr, branchLabel),
                    Span: branchSpan,
                    IsNoise: false));

                var parentCtes = ext.Tables
                    .Where(t => t.IsCte && cteNodeIdByName.ContainsKey(t.TableName))
                    .Select(t => cteNodeIdByName[t.TableName])
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (parentCtes.Count > 0)
                {
                    foreach (var pId in parentCtes)
                    {
                        AddEdge(pId, branchId, FlowEdgeKind.Sequential, null);
                        unconsumedCteIds.Remove(pId);
                    }
                }
                else if (branches.Count == 1 && allCteNodeIds.Count > 0)
                {
                    foreach (var leaf in allCteNodeIds.Where(unconsumedCteIds.Contains).ToList())
                    {
                        AddEdge(leaf, branchId, FlowEdgeKind.Sequential, null);
                        unconsumedCteIds.Remove(leaf);
                    }
                }
                else
                {
                    AddEdge(startId, branchId, FlowEdgeKind.Sequential, null);
                }

                AddEdge(branchId, endId, FlowEdgeKind.Sequential, isMulti ? setOp : null);
            }
        }

        AddEndNodeWithId(endId, "End View", new SourceSpan(objectSpan.EndLine, 1, objectSpan.EndLine, 1, objectSpan.StartOffset + objectSpan.Length, 0));
    }

    private static string BuildBranchLabel(int index, string? leadingComment)
    {
        if (string.IsNullOrWhiteSpace(leadingComment))
        {
            return $"Branch {index}";
        }

        var clean = leadingComment
            .Replace("--", " ")
            .Replace("/*", " ")
            .Replace("*/", " ")
            .Trim();
        clean = string.Join(' ', clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(clean) || clean.Contains("??"))
        {
            return $"Branch {index}";
        }
        return Collapse(clean, 24);
    }

    private static (List<(List<SqlToken> Tokens, string? SetOpLabel)> InnerBranches, string? SubAlias, List<SqlToken> OuterSkeleton)?
        TrySplitWrappedUnionView(IReadOnlyList<SqlToken> outerTokens)
    {
        var depth = 0;
        var fromIdx = -1;
        for (var i = 0; i < outerTokens.Count; i++)
        {
            if (outerTokens[i].IsSymbol("(")) depth++;
            else if (outerTokens[i].IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && outerTokens[i].IsKeyword("FROM"))
            {
                fromIdx = i;
                break;
            }
        }

        if (fromIdx < 0 || fromIdx + 1 >= outerTokens.Count || !outerTokens[fromIdx + 1].IsSymbol("("))
        {
            return null;
        }

        var openIdx = fromIdx + 1;
        var closeIdx = ProceduralDmlExtractor.FindMatchingParen(outerTokens, openIdx);
        if (closeIdx <= openIdx)
        {
            return null;
        }

        var innerRaw = UnwrapOuterParens(outerTokens.Skip(openIdx + 1).Take(closeIdx - openIdx - 1).ToList()).ToList();
        var innerBranches = SplitViewBranches(innerRaw);
        if (innerBranches.Count < 2)
        {
            return null;
        }

        var afterIdx = closeIdx + 1;
        var subAlias = ProceduralDmlExtractor.ReadOptionalAlias(outerTokens, ref afterIdx);

        var placeholderTok = new SqlToken(
            SqlTokenKind.Word,
            ProceduralDmlExtractor.DerivedPlaceholderToken,
            ProceduralDmlExtractor.DerivedPlaceholderToken,
            outerTokens[openIdx].Line,
            outerTokens[openIdx].Column,
            outerTokens[openIdx].Offset,
            1);

        var skeleton = new List<SqlToken>(outerTokens.Count - (closeIdx - openIdx));
        for (var i = 0; i < openIdx; i++) skeleton.Add(outerTokens[i]);
        skeleton.Add(placeholderTok);
        for (var i = closeIdx + 1; i < outerTokens.Count; i++) skeleton.Add(outerTokens[i]);

        return (innerBranches, subAlias, skeleton);
    }

    private static IReadOnlyList<SqlToken> UnwrapOuterParens(IReadOnlyList<SqlToken> tokens)
    {
        var current = tokens;
        while (current.Count >= 2 && current[0].IsSymbol("(") && current[^1].IsSymbol(")"))
        {
            var depth = 0;
            var closesAtEnd = true;
            for (var i = 0; i < current.Count - 1; i++)
            {
                if (current[i].IsSymbol("(")) depth++;
                else if (current[i].IsSymbol(")"))
                {
                    depth--;
                    if (depth == 0)
                    {
                        closesAtEnd = false;
                        break;
                    }
                }
            }

            if (!closesAtEnd || depth != 1)
            {
                break;
            }

            current = current.Skip(1).Take(current.Count - 2).ToList();
        }

        return current;
    }

    private static List<(List<SqlToken> Tokens, string? SetOpLabel)> SplitViewBranches(List<SqlToken> tokens)
    {
        var result = new List<(List<SqlToken>, string?)>();
        if (tokens.Count == 0) return result;

        var current = new List<SqlToken>();
        string? pendingOp = null;
        var depth = 0;

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.IsSymbol("(")) depth++;
            else if (t.IsSymbol(")")) depth = Math.Max(0, depth - 1);

            if (depth == 0 && (t.IsKeyword("UNION") || t.IsKeyword("INTERSECT") || t.IsKeyword("EXCEPT")))
            {
                if (current.Count > 0)
                {
                    result.Add((current, pendingOp));
                    current = [];
                }
                if (t.IsKeyword("UNION") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("ALL"))
                {
                    pendingOp = "UNION ALL";
                    i++;
                }
                else
                {
                    pendingOp = t.Value.ToUpperInvariant();
                }
                continue;
            }

            current.Add(t);
        }

        if (current.Count > 0)
        {
            result.Add((current, pendingOp));
        }

        return result;
    }

    public void BuildAdHocBatch(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0 || tokens.All(t => t.Kind is SqlTokenKind.Semicolon or SqlTokenKind.Eof))
        {
            return;
        }

        var first = tokens[0];
        var last = tokens[^1].Kind == SqlTokenKind.Eof && tokens.Count > 1 ? tokens[^2] : tokens[^1];
        var span = SpanFromTokens(first, last);

        var objId = $"obj_{++_objSeq}";
        _objects.Add(new SqlObjectSummary(objId, "Batch", "SQL Script Batch", null, null, span));

        var startId = AddTerminalNode(FlowNodeKind.Start, "Start SQL Batch", null, span);
        var endId = $"n_{++_nodeSeq}";

        var cursor = 0;
        var body = ParseBlockStatements(tokens, ref cursor, null, null, endId, inTriggerContext: false, stopOnEndKeyword: false);

        WireExits([new FlowExit(startId, FlowEdgeKind.Sequential, null)], body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        AddEndNodeWithId(endId, "End Batch", new SourceSpan(span.EndLine, 1, span.EndLine, 1, span.StartOffset + span.Length, 0));
    }

    private BuildResult ParseBlockStatements(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext,
        bool stopOnEndKeyword,
        params string[] additionalStopKeywords)
    {
        string? firstEntry = null;
        var currentExits = new List<FlowExit>();
        var handlerBlocks = new List<List<SqlToken>>();

        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            if (tokens[pos].Kind == SqlTokenKind.Semicolon)
            {
                pos++;
                continue;
            }

            if (stopOnEndKeyword && tokens[pos].IsKeyword("END"))
            {
                break;
            }

            var curTok = tokens[pos];
            if (additionalStopKeywords.Any(kw => curTok.IsKeyword(kw)))
            {
                break;
            }

            if (tokens[pos].IsKeyword("EXCEPTION") && stopOnEndKeyword)
            {
                break;
            }

            // Skip top-level DECLARE keyword inside PG/Oracle block headers before BEGIN
            if (tokens[pos].IsKeyword("DECLARE"))
            {
                // Check if MySQL DECLARE EXIT/CONTINUE HANDLER
                if (pos + 2 < tokens.Count &&
                    (tokens[pos + 1].IsKeyword("EXIT") || tokens[pos + 1].IsKeyword("CONTINUE")) &&
                    tokens[pos + 2].IsKeyword("HANDLER"))
                {
                    var handlerStmts = ConsumeMySqlHandler(tokens, ref pos);
                    if (handlerStmts.Count > 0) handlerBlocks.Add(handlerStmts);
                    continue;
                }

                // Consume DECLARE ... up to BEGIN or individual variable declarations
                if (IsBlockDeclareSection(tokens, pos))
                {
                    var declEnd = FindTopLevelKeyword(tokens, pos + 1, "BEGIN");
                    if (declEnd > pos)
                    {
                        var declSpan = SpanFromTokens(tokens[pos], tokens[declEnd - 1]);
                        var declNodeId = AddSimpleNode(FlowNodeKind.Declare, "DECLARE", "Local variables", parentGroupId, declSpan, isNoise: true);
                        firstEntry ??= declNodeId;
                        WireExits(currentExits, declNodeId);
                        currentExits = [new FlowExit(declNodeId, FlowEdgeKind.Sequential, null)];
                        pos = declEnd;
                        continue;
                    }
                }
            }

            if (_options.IncludeCommentedBlocks)
            {
                foreach (var cNodeId in EmitCommentedBlocksBefore(tokens[pos].Line, parentGroupId))
                {
                    firstEntry ??= cNodeId;
                    WireExits(currentExits, cNodeId);
                    currentExits = [new FlowExit(cNodeId, FlowEdgeKind.Sequential, null)];
                }
            }

            var step = ParseSingleStatement(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext);
            if (step.EntryId is null)
            {
                continue;
            }

            firstEntry ??= step.EntryId;
            WireExits(currentExits, step.EntryId);
            currentExits = step.Exits;

            if (currentExits.Count == 0)
            {
                // Skip dead statements in the same block until block terminator
                SkipUntilBlockEnd(tokens, ref pos, stopOnEndKeyword, additionalStopKeywords);
                break;
            }
        }

        // Attach any MySQL DECLARE HANDLER blocks as CatchBlock connected from block entry
        if (handlerBlocks.Count > 0 && firstEntry is not null)
        {
            foreach (var hTokens in handlerBlocks)
            {
                var hSpan = SpanFromTokens(hTokens[0], hTokens[^1]);
                var catchGroupId = AddGroup(FlowGroupKind.CatchBlock, "HANDLER (On Error)", null, parentGroupId, hSpan, 1);
                var hPos = 0;
                var hRes = ParseBlockStatements(hTokens, ref hPos, catchGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: false);
                if (hRes.EntryId is not null)
                {
                    AddEdge(firstEntry, hRes.EntryId, FlowEdgeKind.CatchBranch, "On Error");
                    currentExits.AddRange(hRes.Exits);
                }
            }
        }

        return new BuildResult(firstEntry, currentExits);
    }

    private BuildResult ParseSingleStatement(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        var tok = tokens[pos];

        // Labeled loop: <<lbl>> LOOP ... or lbl: LOOP / WHILE / REPEAT
        if (tok.IsSymbol("<") && pos + 3 < tokens.Count && tokens[pos + 1].IsSymbol("<") &&
            tokens[pos + 2].IsIdentOrWord && tokens[pos + 3].IsSymbol(">"))
        {
            pos += 4;
            if (pos < tokens.Count && tokens[pos].IsSymbol(">")) pos++;
            return pos < tokens.Count
                ? ParseSingleStatement(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext)
                : new BuildResult(null, []);
        }

        if (tok.IsIdentOrWord && pos + 1 < tokens.Count && tokens[pos + 1].IsSymbol(":"))
        {
            pos += 2;
            return pos < tokens.Count
                ? ParseSingleStatement(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext)
                : new BuildResult(null, []);
        }

        if (tok.IsKeyword("BEGIN"))
        {
            // BEGIN TRANSACTION / WORK;
            if (pos + 1 < tokens.Count &&
                (tokens[pos + 1].IsKeyword("TRANSACTION") || tokens[pos + 1].IsKeyword("TRAN") ||
                 tokens[pos + 1].IsKeyword("WORK") || tokens[pos + 1].Kind == SqlTokenKind.Semicolon))
            {
                var slice = ConsumeToSemicolon(tokens, ref pos);
                var span = SpanFromSlice(slice);
                var id = AddSimpleNode(FlowNodeKind.Transaction, "BEGIN TRANSACTION", null, parentGroupId, span, isNoise: false);
                return new BuildResult(id, [new FlowExit(id, FlowEdgeKind.Sequential, null)]);
            }

            return ParseBeginExceptionBlock(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext);
        }

        if (tok.IsKeyword("IF"))
        {
            return ParseIfStatement(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext);
        }

        if (tok.IsKeyword("CASE"))
        {
            return ParseCaseStatement(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext);
        }

        if (tok.IsKeyword("WHILE") || tok.IsKeyword("FOR") || tok.IsKeyword("LOOP"))
        {
            return ParseLoopStatement(tokens, ref pos, parentGroupId, endNodeId, inTriggerContext);
        }

        if (tok.IsKeyword("REPEAT"))
        {
            return ParseRepeatStatement(tokens, ref pos, parentGroupId, endNodeId, inTriggerContext);
        }

        if (tok.IsKeyword("EXIT") || tok.IsKeyword("LEAVE"))
        {
            return ParseExitOrLeave(tokens, ref pos, parentGroupId, loopCtx, inTriggerContext);
        }

        if (tok.IsKeyword("CONTINUE") || tok.IsKeyword("ITERATE"))
        {
            return ParseContinueOrIterate(tokens, ref pos, parentGroupId, loopCtx);
        }

        if (tok.IsKeyword("RETURN"))
        {
            var slice = ConsumeToSemicolon(tokens, ref pos);
            var span = SpanFromSlice(slice);
            var snippet = SliceSql(span, 200);
            var id = AddSimpleNode(FlowNodeKind.Return, "RETURN", Collapse(snippet, 70), parentGroupId, span, isNoise: false);
            AddEdge(id, endNodeId, FlowEdgeKind.ReturnExit, "Return");
            return new BuildResult(id, []);
        }

        return ParseLeafStatement(tokens, ref pos, parentGroupId, endNodeId, inTriggerContext);
    }

    private BuildResult ParseBeginExceptionBlock(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        var beginTok = tokens[pos];
        pos++; // consume BEGIN

        // Scan ahead to check if this BEGIN...END has an EXCEPTION block at this nesting level
        var hasException = HasExceptionAtCurrentLevel(tokens, pos);

        if (!hasException)
        {
            var inner = ParseBlockStatements(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true);
            ConsumeEndClause(tokens, ref pos, null);
            return inner;
        }

        var tryGroupId = AddGroup(FlowGroupKind.TryBlock, "BEGIN (Try)", null, parentGroupId, SpanFromTokens(beginTok, beginTok), 1);
        var tryRes = ParseBlockStatements(tokens, ref pos, tryGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "EXCEPTION");

        var exits = new List<FlowExit>(tryRes.Exits);

        if (pos < tokens.Count && tokens[pos].IsKeyword("EXCEPTION"))
        {
            var excTok = tokens[pos];
            pos++; // consume EXCEPTION

            var catchGroupId = AddGroup(FlowGroupKind.CatchBlock, "EXCEPTION Handler", null, parentGroupId, SpanFromTokens(excTok, excTok), 1);
            string? firstCatchEntry = null;

            while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof && !tokens[pos].IsKeyword("END"))
            {
                if (tokens[pos].IsKeyword("WHEN"))
                {
                    var whenTokens = ConsumeUntilKeyword(tokens, ref pos, "THEN");
                    var whenCond = string.Join(" ", whenTokens.Skip(1).Select(t => t.Text));
                    if (pos < tokens.Count && tokens[pos].IsKeyword("THEN")) pos++;

                    var handlerRes = ParseBlockStatements(tokens, ref pos, catchGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "WHEN");
                    if (handlerRes.EntryId is not null)
                    {
                        firstCatchEntry ??= handlerRes.EntryId;
                        if (tryRes.EntryId is not null)
                        {
                            AddEdge(tryRes.EntryId, handlerRes.EntryId, FlowEdgeKind.CatchBranch, $"On {Collapse(whenCond, 24)}");
                        }
                        exits.AddRange(handlerRes.Exits);
                    }
                }
                else
                {
                    pos++;
                }
            }

            ConsumeEndClause(tokens, ref pos, null);
            UpdateGroupEndLine(catchGroupId, pos > 0 ? tokens[pos - 1].Line : excTok.Line);
        }
        else
        {
            ConsumeEndClause(tokens, ref pos, null);
        }

        UpdateGroupEndLine(tryGroupId, pos > 0 ? tokens[pos - 1].Line : beginTok.Line);
        return new BuildResult(tryRes.EntryId, exits);
    }

    private BuildResult ParseIfStatement(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        var ifTok = tokens[pos];
        pos++; // consume IF
        return ParseIfChain(ifTok, tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext, isRootIf: true);
    }

    private BuildResult ParseIfChain(
        SqlToken startTok,
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext,
        bool isRootIf)
    {
        var condTokens = ConsumeUntilKeyword(tokens, ref pos, "THEN");
        if (pos < tokens.Count && tokens[pos].IsKeyword("THEN")) pos++;
        else AddDiagnostic(DiagnosticSeverity.Error, "Expected THEN after IF condition.", startTok.Line, startTok.Column);

        var condText = Collapse(string.Join(" ", condTokens.Select(t => t.Text)), 110);
        var condSpan = SpanFromTokens(startTok, condTokens.Count > 0 ? condTokens[^1] : startTok);
        var extraction = ProceduralDmlExtractor.Extract(condTokens, inTriggerContext);

        var condId = $"n_{++_nodeSeq}";
        _nodes.Add(new FlowNode(
            Id: condId,
            Kind: FlowNodeKind.IfCondition,
            Label: $"IF {condText}",
            Subtitle: null,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: extraction.Tables,
            SqlSnippet: $"IF {string.Join(" ", condTokens.Select(t => t.Text))}",
            LeadingComment: ClaimLeadingComment(startTok.Line),
            Details: new NodeDetails(condText, extraction.Joins, null, null, false, null, null),
            Span: condSpan,
            IsNoise: false));

        var exits = new List<FlowExit>();

        var thenGroupId = AddGroup(
            FlowGroupKind.IfTrue,
            $"IF True: {Collapse(condText, 55)}",
            null,
            parentGroupId,
            condSpan,
            1);

        var thenRes = ParseBlockStatements(tokens, ref pos, thenGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "ELSIF", "ELSEIF", "ELSE");
        if (thenRes.EntryId is not null)
        {
            AddEdge(condId, thenRes.EntryId, FlowEdgeKind.TrueBranch, "True");
            exits.AddRange(thenRes.Exits);
        }
        else
        {
            _groups.RemoveAll(g => g.Id == thenGroupId);
            exits.Add(new FlowExit(condId, FlowEdgeKind.TrueBranch, "True"));
        }

        if (pos < tokens.Count && (tokens[pos].IsKeyword("ELSIF") || tokens[pos].IsKeyword("ELSEIF")))
        {
            var elsTok = tokens[pos];
            pos++;
            var elseIfRes = ParseIfChain(elsTok, tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext, isRootIf: false);
            if (elseIfRes.EntryId is not null)
            {
                AddEdge(condId, elseIfRes.EntryId, FlowEdgeKind.FalseBranch, "False");
                exits.AddRange(elseIfRes.Exits);
            }
        }
        else if (pos < tokens.Count && tokens[pos].IsKeyword("ELSE"))
        {
            var elseTok = tokens[pos];
            pos++;
            var elseGroupId = AddGroup(
                FlowGroupKind.IfFalse,
                $"ELSE: {Collapse(condText, 55)}",
                null,
                parentGroupId,
                SpanFromTokens(elseTok, elseTok),
                1);

            var elseRes = ParseBlockStatements(tokens, ref pos, elseGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true);
            if (elseRes.EntryId is not null)
            {
                AddEdge(condId, elseRes.EntryId, FlowEdgeKind.FalseBranch, "False");
                exits.AddRange(elseRes.Exits);
            }
            else
            {
                _groups.RemoveAll(g => g.Id == elseGroupId);
                exits.Add(new FlowExit(condId, FlowEdgeKind.FalseBranch, "False"));
            }
        }
        else
        {
            exits.Add(new FlowExit(condId, FlowEdgeKind.FalseBranch, "False"));
        }

        if (isRootIf)
        {
            ConsumeEndClause(tokens, ref pos, "IF");
        }

        return new BuildResult(condId, exits);
    }

    private BuildResult ParseCaseStatement(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        var caseTok = tokens[pos];
        pos++;
        var headerTokens = ConsumeUntilKeyword(tokens, ref pos, "WHEN");
        var header = Collapse(string.Join(" ", headerTokens.Select(t => t.Text)), 90);
        var caseSpan = SpanFromTokens(caseTok, headerTokens.Count > 0 ? headerTokens[^1] : caseTok);

        var caseId = $"n_{++_nodeSeq}";
        _nodes.Add(new FlowNode(
            Id: caseId,
            Kind: FlowNodeKind.IfCondition,
            Label: string.IsNullOrEmpty(header) ? "CASE" : $"CASE {header}",
            Subtitle: null,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<TableReference>(),
            SqlSnippet: $"CASE {header}",
            LeadingComment: ClaimLeadingComment(caseTok.Line),
            Details: new NodeDetails(string.IsNullOrEmpty(header) ? "CASE" : header, Array.Empty<string>(), null, null, false, null, null),
            Span: caseSpan,
            IsNoise: false));

        var exits = new List<FlowExit>();
        var hasElse = false;

        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof && !tokens[pos].IsKeyword("END"))
        {
            if (tokens[pos].IsKeyword("WHEN"))
            {
                pos++;
                var whenCond = Collapse(string.Join(" ", ConsumeUntilKeyword(tokens, ref pos, "THEN").Select(t => t.Text)), 30);
                if (pos < tokens.Count && tokens[pos].IsKeyword("THEN")) pos++;
                var branchRes = ParseBlockStatements(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "WHEN", "ELSE");
                if (branchRes.EntryId is not null)
                {
                    AddEdge(caseId, branchRes.EntryId, FlowEdgeKind.TrueBranch, whenCond);
                    exits.AddRange(branchRes.Exits);
                }
            }
            else if (tokens[pos].IsKeyword("ELSE"))
            {
                hasElse = true;
                pos++;
                var elseRes = ParseBlockStatements(tokens, ref pos, parentGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true);
                if (elseRes.EntryId is not null)
                {
                    AddEdge(caseId, elseRes.EntryId, FlowEdgeKind.FalseBranch, "ELSE");
                    exits.AddRange(elseRes.Exits);
                }
            }
            else
            {
                pos++;
            }
        }

        if (!hasElse)
        {
            exits.Add(new FlowExit(caseId, FlowEdgeKind.FalseBranch, "Else"));
        }

        ConsumeEndClause(tokens, ref pos, "CASE");
        return new BuildResult(caseId, exits);
    }

    private BuildResult ParseLoopStatement(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        string endNodeId,
        bool inTriggerContext)
    {
        var startTok = tokens[pos];
        var kw = startTok.Value.ToUpperInvariant();
        pos++;

        string condText;
        if (kw == "LOOP")
        {
            condText = "LOOP (until EXIT)";
        }
        else
        {
            var headerTokens = ConsumeUntilAnyKeyword(tokens, ref pos, "LOOP", "DO");
            condText = Collapse(string.Join(" ", headerTokens.Select(t => t.Text)), 100);
            if (pos < tokens.Count && (tokens[pos].IsKeyword("LOOP") || tokens[pos].IsKeyword("DO")))
            {
                pos++;
            }
        }

        var groupId = AddGroup(
            FlowGroupKind.WhileLoop,
            $"{kw} {Collapse(condText, 55)}",
            null,
            parentGroupId,
            SpanFromTokens(startTok, startTok),
            1);

        var condId = $"n_{++_nodeSeq}";
        _nodes.Add(new FlowNode(
            Id: condId,
            Kind: FlowNodeKind.WhileCondition,
            Label: $"{kw} {condText}",
            Subtitle: null,
            ParentGroupId: groupId,
            TargetTable: null,
            Tables: Array.Empty<TableReference>(),
            SqlSnippet: $"{kw} {condText}",
            LeadingComment: ClaimLeadingComment(startTok.Line),
            Details: new NodeDetails(condText, Array.Empty<string>(), null, null, false, null, null),
            Span: SpanFromTokens(startTok, startTok),
            IsNoise: false));

        var loopCtx = new LoopContext(condId);
        var bodyRes = ParseBlockStatements(tokens, ref pos, groupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true);
        ConsumeEndClause(tokens, ref pos, kw == "WHILE" ? "WHILE" : "LOOP");

        if (pos > 0)
        {
            UpdateGroupEndLine(groupId, tokens[pos - 1].Line);
        }

        if (bodyRes.EntryId is not null)
        {
            AddEdge(condId, bodyRes.EntryId, FlowEdgeKind.TrueBranch, "Loop");
            foreach (var ex in bodyRes.Exits)
            {
                AddEdge(ex.NodeId, condId, FlowEdgeKind.LoopBack, "Next");
            }
        }

        var exits = new List<FlowExit> { new(condId, FlowEdgeKind.FalseBranch, "Done") };
        exits.AddRange(loopCtx.BreakExits);
        return new BuildResult(condId, exits);
    }

    private BuildResult ParseRepeatStatement(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        string endNodeId,
        bool inTriggerContext)
    {
        var startTok = tokens[pos];
        pos++; // consume REPEAT

        var groupId = AddGroup(FlowGroupKind.WhileLoop, "REPEAT ... UNTIL", null, parentGroupId, SpanFromTokens(startTok, startTok), 1);
        var condId = $"n_{++_nodeSeq}";
        var loopCtx = new LoopContext(condId);

        var bodyRes = ParseBlockStatements(tokens, ref pos, groupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "UNTIL");
        var condText = "condition";
        if (pos < tokens.Count && tokens[pos].IsKeyword("UNTIL"))
        {
            pos++;
            var untilTokens = ConsumeUntilKeyword(tokens, ref pos, "END");
            condText = Collapse(string.Join(" ", untilTokens.Select(t => t.Text)), 100);
        }
        ConsumeEndClause(tokens, ref pos, "REPEAT");
        if (pos > 0) UpdateGroupEndLine(groupId, tokens[pos - 1].Line);

        _nodes.Add(new FlowNode(
            Id: condId,
            Kind: FlowNodeKind.WhileCondition,
            Label: $"UNTIL {condText}",
            Subtitle: null,
            ParentGroupId: groupId,
            TargetTable: null,
            Tables: Array.Empty<TableReference>(),
            SqlSnippet: $"UNTIL {condText}",
            LeadingComment: null,
            Details: new NodeDetails(condText, Array.Empty<string>(), null, null, false, null, null),
            Span: SpanFromTokens(startTok, startTok),
            IsNoise: false));

        if (bodyRes.EntryId is not null)
        {
            foreach (var ex in bodyRes.Exits)
            {
                AddEdge(ex.NodeId, condId, FlowEdgeKind.Sequential, null);
            }
            AddEdge(condId, bodyRes.EntryId, FlowEdgeKind.LoopBack, "Repeat");
        }

        var exits = new List<FlowExit> { new(condId, FlowEdgeKind.FalseBranch, "Done") };
        exits.AddRange(loopCtx.BreakExits);
        return new BuildResult(bodyRes.EntryId ?? condId, exits);
    }

    private BuildResult ParseExitOrLeave(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx,
        bool inTriggerContext)
    {
        var slice = ConsumeToSemicolon(tokens, ref pos);
        var span = SpanFromSlice(slice);

        // EXIT [label] WHEN <cond>;
        var whenIdx = slice.FindIndex(t => t.IsKeyword("WHEN"));
        if (whenIdx >= 0 && whenIdx + 1 < slice.Count)
        {
            var condTokens = slice[(whenIdx + 1)..];
            var condText = Collapse(string.Join(" ", condTokens.Select(t => t.Text)), 95);
            var extraction = ProceduralDmlExtractor.Extract(condTokens, inTriggerContext);

            var ifId = $"n_{++_nodeSeq}";
            _nodes.Add(new FlowNode(
                Id: ifId,
                Kind: FlowNodeKind.IfCondition,
                Label: $"EXIT WHEN {condText}",
                Subtitle: null,
                ParentGroupId: parentGroupId,
                TargetTable: null,
                Tables: extraction.Tables,
                SqlSnippet: SliceSql(span, 200),
                LeadingComment: ClaimLeadingComment(span.StartLine),
                Details: new NodeDetails(condText, extraction.Joins, null, null, false, null, null),
                Span: span,
                IsNoise: false));

            var brkId = AddSimpleNode(FlowNodeKind.Other, "EXIT LOOP", "Break out of loop", parentGroupId, span, isNoise: false);
            AddEdge(ifId, brkId, FlowEdgeKind.TrueBranch, "Exit");
            loopCtx?.BreakExits.Add(new FlowExit(brkId, FlowEdgeKind.BreakExit, "Break"));

            return new BuildResult(ifId, [new FlowExit(ifId, FlowEdgeKind.FalseBranch, "Continue")]);
        }

        var id = AddSimpleNode(FlowNodeKind.Other, slice[0].Value.ToUpperInvariant(), "Exit loop", parentGroupId, span, isNoise: false);
        loopCtx?.BreakExits.Add(new FlowExit(id, FlowEdgeKind.BreakExit, "Break"));
        return new BuildResult(id, []);
    }

    private BuildResult ParseContinueOrIterate(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        LoopContext? loopCtx)
    {
        var slice = ConsumeToSemicolon(tokens, ref pos);
        var span = SpanFromSlice(slice);
        var id = AddSimpleNode(FlowNodeKind.Other, slice[0].Value.ToUpperInvariant(), "Next loop iteration", parentGroupId, span, isNoise: false);
        if (loopCtx is not null)
        {
            AddEdge(id, loopCtx.ConditionNodeId, FlowEdgeKind.LoopBack, "Continue");
        }
        return new BuildResult(id, []);
    }

    private BuildResult ParseLeafStatement(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        string? parentGroupId,
        string endNodeId,
        bool inTriggerContext)
    {
        var slice = ConsumeToSemicolon(tokens, ref pos);
        if (slice.Count == 0)
        {
            return new BuildResult(null, []);
        }

        var span = SpanFromSlice(slice);
        var snippet = SliceSql(span, 500);
        if (string.IsNullOrWhiteSpace(snippet))
        {
            snippet = string.Join(" ", slice.Select(t => t.Text));
        }

        var leadingComment = ClaimLeadingComment(span.StartLine);
        var first = slice[0];
        var extraction = ProceduralDmlExtractor.Extract(slice, inTriggerContext);

        var (kind, label, subtitle, execTarget, isDynamicSql, isNoise, terminates) = ClassifyLeaf(slice, snippet, extraction);

        var nodeId = $"n_{++_nodeSeq}";
        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: kind,
            Label: label,
            Subtitle: subtitle,
            ParentGroupId: parentGroupId,
            TargetTable: extraction.TargetTable,
            Tables: extraction.Tables,
            SqlSnippet: snippet,
            LeadingComment: leadingComment,
            Details: new NodeDetails(
                ConditionSummary: null,
                Joins: extraction.Joins,
                WhereSummary: extraction.WhereSummary,
                ExecTarget: execTarget,
                IsDynamicSql: isDynamicSql,
                TriggerTable: null,
                TriggerEvents: null,
                JoinRelations: extraction.JoinRelations,
                SelectedColumns: extraction.SelectedColumns,
                TableSelectedColumns: extraction.SelectedColumnsByTable),
            Span: span,
            IsNoise: isNoise));

        if (terminates)
        {
            AddEdge(nodeId, endNodeId, FlowEdgeKind.ReturnExit, "Throw");
            return new BuildResult(nodeId, []);
        }

        return new BuildResult(nodeId, [new FlowExit(nodeId, FlowEdgeKind.Sequential, null)]);
    }

    private static (FlowNodeKind Kind, string Label, string? Subtitle, string? ExecTarget, bool IsDyn, bool IsNoise, bool Terminates) ClassifyLeaf(
        List<SqlToken> slice,
        string snippet,
        ProceduralDmlExtractor.ExtractionResult extraction)
    {
        var first = slice[0];

        if (first.IsKeyword("INSERT") || first.IsKeyword("REPLACE"))
        {
            return (FlowNodeKind.Insert, extraction.TargetTable?.TableName ?? "INSERT", BuildSourceSummary(extraction), null, false, false, false);
        }
        if (first.IsKeyword("UPDATE"))
        {
            return (FlowNodeKind.Update, extraction.TargetTable?.TableName ?? "UPDATE", BuildSourceSummary(extraction), null, false, false, false);
        }
        if (first.IsKeyword("DELETE"))
        {
            return (FlowNodeKind.Delete, extraction.TargetTable?.TableName ?? "DELETE", BuildSourceSummary(extraction), null, false, false, false);
        }
        if (first.IsKeyword("MERGE"))
        {
            return (FlowNodeKind.Merge, extraction.TargetTable?.TableName ?? "MERGE", BuildSourceSummary(extraction), null, false, false, false);
        }
        if (first.IsKeyword("WITH"))
        {
            var opKind = extraction.TargetTable?.Operation switch
            {
                TableOperation.Insert => FlowNodeKind.Insert,
                TableOperation.Update => FlowNodeKind.Update,
                TableOperation.Delete => FlowNodeKind.Delete,
                TableOperation.Merge => FlowNodeKind.Merge,
                _ => FlowNodeKind.Select
            };
            return (opKind, extraction.TargetTable?.TableName ?? "WITH CTE", Collapse(snippet, 75), null, false, false, false);
        }
        if (first.IsKeyword("SELECT"))
        {
            return (FlowNodeKind.Select, extraction.Tables.FirstOrDefault()?.TableName ?? "SELECT", Collapse(snippet, 75), null, false, false, false);
        }
        if (first.IsKeyword("CALL") || first.IsKeyword("PERFORM") || first.IsKeyword("EXEC"))
        {
            var target = ReadQualifiedCallName(slice, 1);
            return (FlowNodeKind.Exec, target ?? first.Value.ToUpperInvariant(), "Stored Routine call", target, false, false, false);
        }
        if (first.IsKeyword("EXECUTE"))
        {
            var isDyn = (slice.Count > 1 && slice[1].IsKeyword("IMMEDIATE")) ||
                        slice.Any(t => t.Kind is SqlTokenKind.StringLiteral or SqlTokenKind.DollarQuoted) ||
                        slice.Any(t => t.IsKeyword("FORMAT"));
            var target = isDyn ? "EXECUTE IMMEDIATE / Dynamic SQL" : ReadQualifiedCallName(slice, 1);
            return (FlowNodeKind.Exec, target ?? "EXECUTE", isDyn ? "Dynamic SQL execution" : "Execute statement", target, isDyn, false, false);
        }
        if (first.IsKeyword("RAISE"))
        {
            if (slice.Count > 1 && slice[1].IsKeyword("NOTICE"))
            {
                return (FlowNodeKind.Print, "RAISE NOTICE", Collapse(snippet, 75), null, false, true, false);
            }
            return (FlowNodeKind.Throw, "RAISE EXCEPTION", Collapse(snippet, 75), null, false, false, true);
        }
        if (first.IsKeyword("SIGNAL") || first.IsKeyword("RESIGNAL") || first.IsKeyword("RAISE_APPLICATION_ERROR"))
        {
            return (FlowNodeKind.Throw, first.Value.ToUpperInvariant(), Collapse(snippet, 75), null, false, false, true);
        }
        if (first.IsKeyword("DBMS_OUTPUT"))
        {
            return (FlowNodeKind.Print, "DBMS_OUTPUT", Collapse(snippet, 75), null, false, true, false);
        }
        if (first.IsKeyword("SET") || (slice.Count >= 2 && slice[1].IsSymbol(":=")))
        {
            var target = first.Value;
            return (FlowNodeKind.Set, $"SET {target}", Collapse(snippet, 75), null, false, true, false);
        }
        if (first.IsKeyword("DECLARE"))
        {
            return (FlowNodeKind.Declare, "DECLARE", Collapse(snippet, 75), null, false, true, false);
        }
        if (first.IsKeyword("COMMIT") || first.IsKeyword("ROLLBACK") || first.IsKeyword("START") || first.IsKeyword("SAVEPOINT"))
        {
            return (FlowNodeKind.Transaction, Collapse(snippet, 40), null, null, false, false, false);
        }
        if (first.IsKeyword("CREATE") || first.IsKeyword("ALTER") || first.IsKeyword("DROP") || first.IsKeyword("TRUNCATE"))
        {
            return (FlowNodeKind.Ddl, extraction.TargetTable?.TableName ?? Collapse(snippet, 50), "DDL Operation", null, false, false, false);
        }
        if (first.IsKeyword("OPEN") || first.IsKeyword("FETCH") || first.IsKeyword("CLOSE"))
        {
            return (FlowNodeKind.Cursor, Collapse(snippet, 45), "Cursor operation", null, false, false, false);
        }

        // Oracle bare procedure call: proc_name(...) or pkg.proc_name(...)
        if (first.IsIdentOrWord && slice.Any(t => t.IsSymbol("(")))
        {
            var callName = ReadQualifiedCallName(slice, 0);
            if (!string.IsNullOrEmpty(callName))
            {
                return (FlowNodeKind.Exec, callName, "Procedure call", callName, false, false, false);
            }
        }

        return (FlowNodeKind.Other, Collapse(snippet, 45), Collapse(snippet, 75), null, false, false, false);
    }

    private static string? ReadQualifiedCallName(List<SqlToken> slice, int startIdx)
    {
        if (startIdx >= slice.Count || !slice[startIdx].IsIdentOrWord) return null;
        var parts = new List<string> { slice[startIdx].Value };
        var idx = startIdx + 1;
        while (idx + 1 < slice.Count && slice[idx].IsSymbol(".") && slice[idx + 1].IsIdentOrWord)
        {
            parts.Add(slice[idx + 1].Value);
            idx += 2;
        }
        return string.Join(".", parts);
    }

    private static string? BuildSourceSummary(ProceduralDmlExtractor.ExtractionResult extraction)
    {
        var sources = extraction.Tables
            .Where(t => t.Operation == TableOperation.Read)
            .Select(t => t.TableName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();

        if (sources.Count > 0) return $"← {string.Join(", ", sources)}";
        return extraction.WhereSummary is not null ? $"WHERE {Collapse(extraction.WhereSummary, 55)}" : null;
    }

    private List<SqlToken> ConsumeMySqlHandler(IReadOnlyList<SqlToken> tokens, ref int pos)
    {
        // DECLARE EXIT|CONTINUE HANDLER FOR <cond> <stmt | BEGIN ... END>;
        pos++; // DECLARE
        while (pos < tokens.Count && !tokens[pos].IsKeyword("FOR") && tokens[pos].Kind != SqlTokenKind.Semicolon) pos++;
        if (pos < tokens.Count && tokens[pos].IsKeyword("FOR")) pos++;
        // Skip condition (e.g. SQLEXCEPTION, NOT FOUND, SQLSTATE '45000')
        while (pos < tokens.Count &&
               !tokens[pos].IsKeyword("BEGIN") &&
               !tokens[pos].IsKeyword("SET") &&
               !tokens[pos].IsKeyword("INSERT") &&
               !tokens[pos].IsKeyword("ROLLBACK") &&
               !tokens[pos].IsKeyword("CALL") &&
               !tokens[pos].IsKeyword("SIGNAL") &&
               tokens[pos].Kind != SqlTokenKind.Semicolon)
        {
            pos++;
        }

        var captured = new List<SqlToken>();
        if (pos < tokens.Count && tokens[pos].IsKeyword("BEGIN"))
        {
            var depth = 0;
            while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
            {
                if (tokens[pos].IsKeyword("BEGIN")) depth++;
                if (tokens[pos].IsKeyword("END"))
                {
                    depth--;
                    captured.Add(tokens[pos++]);
                    if (depth <= 0)
                    {
                        if (pos < tokens.Count && tokens[pos].Kind == SqlTokenKind.Semicolon) pos++;
                        break;
                    }
                    continue;
                }
                captured.Add(tokens[pos++]);
            }
        }
        else
        {
            captured.AddRange(ConsumeToSemicolon(tokens, ref pos));
        }

        return captured;
    }

    private static bool IsBlockDeclareSection(IReadOnlyList<SqlToken> tokens, int pos)
    {
        for (var i = pos + 1; i < Math.Min(tokens.Count, pos + 1000); i++)
        {
            if (tokens[i].IsKeyword("HANDLER") || tokens[i].IsKeyword("IF") ||
                tokens[i].IsKeyword("INSERT") || tokens[i].IsKeyword("UPDATE") ||
                tokens[i].IsKeyword("DELETE") || tokens[i].IsKeyword("CALL"))
            {
                return false;
            }
            if (tokens[i].IsKeyword("BEGIN")) return true;
        }
        return false;
    }

    private static int FindTopLevelKeyword(IReadOnlyList<SqlToken> tokens, int start, string kw)
    {
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].IsKeyword(kw)) return i;
        }
        return -1;
    }

    private static bool HasExceptionAtCurrentLevel(IReadOnlyList<SqlToken> tokens, int start)
    {
        var depth = 0;
        var inLoopHeader = false;
        for (var i = start; i < tokens.Count && tokens[i].Kind != SqlTokenKind.Eof; i++)
        {
            var t = tokens[i];
            if (t.IsKeyword("BEGIN") && !(i + 1 < tokens.Count && (tokens[i + 1].IsKeyword("TRANSACTION") || tokens[i + 1].IsKeyword("TRAN") || tokens[i + 1].IsKeyword("WORK"))))
            {
                depth++;
                inLoopHeader = false;
            }
            else if (t.IsKeyword("FOR") || t.IsKeyword("WHILE"))
            {
                if (i == 0 || !tokens[i - 1].IsKeyword("END"))
                {
                    depth++;
                    inLoopHeader = true;
                }
            }
            else if (t.IsKeyword("LOOP"))
            {
                if (i > 0 && tokens[i - 1].IsKeyword("END"))
                {
                    // closing END LOOP
                }
                else if (inLoopHeader)
                {
                    // LOOP keyword completing FOR ... LOOP or WHILE ... LOOP header
                    inLoopHeader = false;
                }
                else
                {
                    depth++;
                }
            }
            else if (t.IsKeyword("IF") || t.IsKeyword("CASE") || t.IsKeyword("REPEAT"))
            {
                if (i == 0 || !tokens[i - 1].IsKeyword("END")) depth++;
            }
            else if (t.IsKeyword("END"))
            {
                inLoopHeader = false;
                if (depth == 0) return false;
                depth--;
            }
            else if (depth == 0 && t.IsKeyword("EXCEPTION"))
            {
                return true;
            }
        }
        return false;
    }

    private static void SkipUntilBlockEnd(
        IReadOnlyList<SqlToken> tokens,
        ref int pos,
        bool stopOnEnd,
        string[] extraStops)
    {
        var depth = 0;
        var inLoopHeader = false;
        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            var t = tokens[pos];
            if (depth == 0)
            {
                if (stopOnEnd && t.IsKeyword("END")) break;
                if (extraStops.Any(kw => t.IsKeyword(kw))) break;
                if (t.IsKeyword("EXCEPTION")) break;
            }
            if (t.IsKeyword("BEGIN") && !(pos + 1 < tokens.Count && (tokens[pos + 1].IsKeyword("TRANSACTION") || tokens[pos + 1].IsKeyword("TRAN"))))
            {
                depth++;
                inLoopHeader = false;
            }
            else if (t.IsKeyword("FOR") || t.IsKeyword("WHILE"))
            {
                if (pos == 0 || !tokens[pos - 1].IsKeyword("END"))
                {
                    depth++;
                    inLoopHeader = true;
                }
            }
            else if (t.IsKeyword("LOOP"))
            {
                if (pos > 0 && tokens[pos - 1].IsKeyword("END"))
                {
                    // closing END LOOP
                }
                else if (inLoopHeader)
                {
                    inLoopHeader = false;
                }
                else
                {
                    depth++;
                }
            }
            else if (t.IsKeyword("IF") || t.IsKeyword("CASE") || t.IsKeyword("REPEAT"))
            {
                if (pos == 0 || !tokens[pos - 1].IsKeyword("END")) depth++;
            }
            else if (t.IsKeyword("END"))
            {
                inLoopHeader = false;
                depth = Math.Max(0, depth - 1);
            }
            pos++;
        }
    }

    private static List<SqlToken> ConsumeToSemicolon(IReadOnlyList<SqlToken> tokens, ref int pos)
    {
        var slice = new List<SqlToken>();
        var depth = 0;
        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            var t = tokens[pos];
            if (t.Kind == SqlTokenKind.Semicolon && depth == 0)
            {
                pos++;
                break;
            }
            if (t.IsSymbol("(")) depth++;
            else if (t.IsSymbol(")")) depth = Math.Max(0, depth - 1);
            slice.Add(t);
            pos++;
        }
        return slice;
    }

    private static List<SqlToken> ConsumeUntilKeyword(IReadOnlyList<SqlToken> tokens, ref int pos, string kw)
    {
        var slice = new List<SqlToken>();
        var depth = 0;
        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            var t = tokens[pos];
            if (depth == 0 && t.IsKeyword(kw)) break;
            if (t.IsSymbol("(")) depth++;
            else if (t.IsSymbol(")")) depth = Math.Max(0, depth - 1);
            slice.Add(t);
            pos++;
        }
        return slice;
    }

    private static List<SqlToken> ConsumeUntilAnyKeyword(IReadOnlyList<SqlToken> tokens, ref int pos, params string[] kws)
    {
        var slice = new List<SqlToken>();
        var depth = 0;
        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            var t = tokens[pos];
            if (depth == 0 && kws.Any(k => t.IsKeyword(k))) break;
            if (t.IsSymbol("(")) depth++;
            else if (t.IsSymbol(")")) depth = Math.Max(0, depth - 1);
            slice.Add(t);
            pos++;
        }
        return slice;
    }

    private static void ConsumeEndClause(IReadOnlyList<SqlToken> tokens, ref int pos, string? expectedKind)
    {
        if (pos < tokens.Count && tokens[pos].IsKeyword("END")) pos++;
        if (expectedKind is not null && pos < tokens.Count &&
            (tokens[pos].IsKeyword(expectedKind) || tokens[pos].IsKeyword("LOOP") || tokens[pos].IsKeyword("WHILE") || tokens[pos].IsKeyword("IF") || tokens[pos].IsKeyword("REPEAT") || tokens[pos].IsKeyword("CASE")))
        {
            pos++;
        }
        else if (pos < tokens.Count && tokens[pos].IsIdentOrWord && !tokens[pos].IsKeyword("ELSE") && !tokens[pos].IsKeyword("ELSIF"))
        {
            // Optional trailing object/label name after END (e.g. END my_proc;)
            if (pos + 1 < tokens.Count && tokens[pos + 1].Kind == SqlTokenKind.Semicolon)
            {
                pos++;
            }
        }
        if (pos < tokens.Count && tokens[pos].Kind == SqlTokenKind.Semicolon) pos++;
    }

    private string? ClaimLeadingComment(int startLine)
    {
        for (var i = _comments.Count - 1; i >= 0; i--)
        {
            if (_claimedCommentIndexes.Contains(i)) continue;
            var c = _comments[i];
            var endLine = c.Line + c.Text.Count(ch => ch == '\n');
            if (endLine > startLine - 1) continue;
            if (startLine - endLine > 2) break;
            _claimedCommentIndexes.Add(i);
            var cleaned = string.Join(" ", c.Text.Split('\n').Select(l => l.Trim().TrimStart('-', '#', '/', '*').TrimEnd('*', '/').Trim()).Where(l => l.Length > 0));
            return string.IsNullOrWhiteSpace(cleaned) ? null : Collapse(cleaned, 150);
        }
        return null;
    }

    private List<string> EmitCommentedBlocksBefore(int lineNumber, string? parentGroupId)
    {
        var emitted = new List<string>();
        while (_nextCommentBlockIdx < _commentedBlocks.Count && _commentedBlocks[_nextCommentBlockIdx].Span.EndLine < lineNumber)
        {
            var block = _commentedBlocks[_nextCommentBlockIdx++];
            var nodeId = $"n_{++_nodeSeq}";
            _nodes.Add(new FlowNode(
                Id: nodeId,
                Kind: FlowNodeKind.CommentedBlock,
                Label: $"Commented Block ({block.LineCount} lines)",
                Subtitle: Collapse(block.Preview, 70),
                ParentGroupId: parentGroupId,
                TargetTable: null,
                Tables: Array.Empty<TableReference>(),
                SqlSnippet: SliceSql(block.Span, 500),
                LeadingComment: null,
                Details: null,
                Span: block.Span,
                IsNoise: true));
            emitted.Add(nodeId);
        }
        return emitted;
    }

    private string AddTerminalNode(FlowNodeKind kind, string label, string? subtitle, SourceSpan span)
    {
        var id = $"n_{++_nodeSeq}";
        _nodes.Add(new FlowNode(id, kind, label, subtitle, null, null, Array.Empty<TableReference>(), label, null, null, span, false));
        return id;
    }

    private void AddEndNodeWithId(string id, string label, SourceSpan span)
    {
        _nodes.Add(new FlowNode(id, FlowNodeKind.End, label, null, null, null, Array.Empty<TableReference>(), "END", null, null, span, false));
    }

    private string AddSimpleNode(FlowNodeKind kind, string label, string? subtitle, string? parentGroupId, SourceSpan span, bool isNoise)
    {
        var id = $"n_{++_nodeSeq}";
        _nodes.Add(new FlowNode(id, kind, label, subtitle, parentGroupId, null, Array.Empty<TableReference>(), SliceSql(span, 200), ClaimLeadingComment(span.StartLine), null, span, isNoise));
        return id;
    }

    private string AddGroup(FlowGroupKind kind, string title, string? subtitle, string? parentGroupId, SourceSpan span, int stmtCount)
    {
        var id = $"grp_{++_groupSeq}";
        _groups.Add(new FlowGroup(id, kind, title, subtitle, parentGroupId, span, stmtCount));
        return id;
    }

    private void UpdateGroupEndLine(string groupId, int endLine)
    {
        var idx = _groups.FindIndex(g => g.Id == groupId);
        if (idx >= 0)
        {
            var g = _groups[idx];
            _groups[idx] = g with { Span = g.Span with { EndLine = Math.Max(g.Span.StartLine, endLine) } };
        }
    }

    private void WireExits(List<FlowExit> exits, string targetNodeId)
    {
        foreach (var ex in exits) AddEdge(ex.NodeId, targetNodeId, ex.EdgeKind, ex.Label);
    }

    private void AddEdge(string source, string target, FlowEdgeKind kind, string? label)
    {
        if (string.Equals(source, target, StringComparison.Ordinal) && kind != FlowEdgeKind.LoopBack) return;
        var key = $"{source}->{target}:{kind}:{label}";
        if (_emittedEdgeKeys.Add(key))
        {
            _edges.Add(new FlowEdge($"e_{++_edgeSeq}", source, target, kind, label));
        }
    }

    private SourceSpan SpanFromSlice(List<SqlToken> slice) => SpanFromTokens(slice[0], slice[^1]);

    public static SourceSpan SpanFromTokens(SqlToken first, SqlToken last)
    {
        var endLine = last.Line + last.Text.Count(c => c == '\n');
        var endCol = last.Column + last.Length;
        var len = Math.Max(last.Length, (last.Offset + last.Length) - first.Offset);
        return new SourceSpan(first.Line, first.Column, endLine, endCol, first.Offset, len);
    }

    private string SliceSql(SourceSpan span, int maxLen)
    {
        if (span.StartOffset < 0 || span.Length <= 0 || span.StartOffset >= _rawSql.Length) return string.Empty;
        var len = Math.Min(span.Length, _rawSql.Length - span.StartOffset);
        var sub = _rawSql.Substring(span.StartOffset, len).Trim();
        return sub.Length > maxLen ? sub[..maxLen] + "…" : sub;
    }

    private static string Collapse(string s, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var clean = string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= maxLen ? clean : string.Concat(clean.AsSpan(0, maxLen - 1), "…");
    }

    private IReadOnlyList<TableSummary> BuildTableSummaries()
    {
        var groups = new Dictionary<string, (TableReference Sample, HashSet<TableOperation> Ops, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in _nodes)
        {
            foreach (var tbl in node.Tables)
            {
                if (tbl.IsCte) continue;
                if (!groups.TryGetValue(tbl.FullName, out var entry)) entry = (tbl, [], 0);
                entry.Ops.Add(tbl.Operation);
                entry.Count++;
                groups[tbl.FullName] = entry;
            }
        }

        return groups.Values
            .Select(g => new TableSummary(g.Sample.FullName, g.Sample.Server, g.Sample.Database, g.Sample.Schema, g.Sample.TableName, g.Ops.OrderBy(o => o).ToList(), g.Count, g.Sample.IsTempTable, g.Sample.IsVirtualTriggerTable))
            .OrderByDescending(t => t.ReferenceCount)
            .ThenBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
