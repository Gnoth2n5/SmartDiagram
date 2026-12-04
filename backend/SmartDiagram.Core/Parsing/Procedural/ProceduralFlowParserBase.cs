using System.Diagnostics;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.Procedural;

internal sealed class ProceduralFlowParserBase(
    string dialect,
    string rawSql,
    SqlCommentAnalyzer commentAnalyzer)
    : FlowGraphBuilderBase(dialect, rawSql, commentAnalyzer)
{
    internal delegate bool DialectTokenHandler(
        ProceduralFlowParserBase engine,
        ProceduralSqlTokenizer tokenizer,
        List<SqlToken> tokens,
        ref int pos,
        List<SqlToken> pendingAdHoc);

    public static FlowGraphDocument ParseWith(
        string dialect,
        string? sql,
        TokenizerOptions options,
        DialectTokenHandler handleToken,
        Func<List<SqlToken>, int, bool>? shouldSkipLeadingSeparator = null)
    {
        var sw = Stopwatch.StartNew();
        var rawSql = sql ?? string.Empty;
        var tokenizer = new ProceduralSqlTokenizer(options);
        var (tokens, commentAnalyzer) = tokenizer.TokenizeFull(rawSql);

        var engine = new ProceduralFlowParserBase(dialect, rawSql, commentAnalyzer);
        if (tokens.Count <= 1)
        {
            return engine.FinalizeDocument(sw);
        }

        var pos = 0;
        var pendingAdHoc = new List<SqlToken>();

        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            if (pendingAdHoc.Count == 0 &&
                (tokens[pos].Kind == SqlTokenKind.Semicolon ||
                 (shouldSkipLeadingSeparator is not null && shouldSkipLeadingSeparator(tokens, pos))))
            {
                pos++;
                continue;
            }

            if (handleToken(engine, tokenizer, tokens, ref pos, pendingAdHoc))
            {
                continue;
            }

            pendingAdHoc.Add(tokens[pos++]);
        }

        FlushAdHoc(engine, pendingAdHoc);
        return engine.FinalizeDocument(sw);
    }

    internal static void FlushAdHoc(ProceduralFlowParserBase engine, List<SqlToken> pending)
    {
        if (pending.Count == 0) return;
        engine.BuildAdHocBatch(pending);
        pending.Clear();
    }

    internal static string ReadQualifiedName(IReadOnlyList<SqlToken> tokens, ref int idx, string fallback = "unknown") =>
        TryReadQualifiedName(tokens, ref idx) ?? fallback;

    private static string? TryReadQualifiedName(IReadOnlyList<SqlToken> tokens, ref int idx)
    {
        if (idx >= tokens.Count || !tokens[idx].IsIdentOrWord) return null;
        var parts = new List<string> { tokens[idx].Value };
        idx++;
        while (idx + 1 < tokens.Count && tokens[idx].IsSymbol(".") && tokens[idx + 1].IsIdentOrWord)
        {
            parts.Add(tokens[idx + 1].Value);
            idx += 2;
        }
        return string.Join(".", parts);
    }

    internal void ParseAndBuildView(IReadOnlyList<SqlToken> tokens, ref int i, SqlToken startTok, bool stopOnSlash = false)
    {
        var viewName = ReadQualifiedName(tokens, ref i);
        var viewColumns = ReadViewColumnHeader(tokens, ref i);
        while (i < tokens.Count && !tokens[i].IsKeyword("AS") && tokens[i].Kind != SqlTokenKind.Eof) i++;
        if (i < tokens.Count && tokens[i].IsKeyword("AS")) i++;

        var queryTokens = new List<SqlToken>();
        while (i < tokens.Count &&
               tokens[i].Kind != SqlTokenKind.Semicolon &&
               (!stopOnSlash || !tokens[i].IsSymbol("/")) &&
               tokens[i].Kind != SqlTokenKind.Eof)
        {
            queryTokens.Add(tokens[i++]);
        }

        var atSep = i < tokens.Count && (tokens[i].Kind == SqlTokenKind.Semicolon || (stopOnSlash && tokens[i].IsSymbol("/")));
        var viewEndTok = atSep ? tokens[i] : (queryTokens.Count > 0 ? queryTokens[^1] : startTok);
        if (atSep) i++;

        BuildView(viewName, queryTokens, SpanFromTokens(startTok, viewEndTok), viewColumns);
    }

    internal static void ParseTriggerHeader(
        IReadOnlyList<SqlToken> tokens,
        ref int i,
        bool stopAtDeclare,
        bool allowInsteadOf,
        out string? timing,
        out string? triggerTable,
        out List<string> events)
    {
        timing = null;
        triggerTable = null;
        events = [];

        while (i < tokens.Count &&
               !tokens[i].IsKeyword("BEGIN") &&
               (!stopAtDeclare || !tokens[i].IsKeyword("DECLARE")) &&
               (stopAtDeclare || !tokens[i].IsKeyword("FOR")) &&
               tokens[i].Kind != SqlTokenKind.Eof)
        {
            if (tokens[i].IsKeyword("BEFORE") || tokens[i].IsKeyword("AFTER"))
            {
                timing = tokens[i].Value.ToUpperInvariant();
            }
            else if (allowInsteadOf && tokens[i].IsKeyword("INSTEAD") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("OF"))
            {
                timing = "INSTEAD OF";
                i++;
            }
            else if (tokens[i].IsKeyword("INSERT") || tokens[i].IsKeyword("UPDATE") || tokens[i].IsKeyword("DELETE"))
            {
                events.Add(tokens[i].Value.ToUpperInvariant());
            }
            else if (tokens[i].IsKeyword("ON"))
            {
                i++;
                triggerTable = ReadQualifiedName(tokens, ref i);
                continue;
            }
            i++;
        }

        if (!stopAtDeclare)
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof) i++;
        }
    }

    public FlowGraphDocument FinalizeDocument(Stopwatch sw)
    {
        sw.Stop();
        return base.FinalizeDocument(sw.ElapsedMilliseconds);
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
        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, objectKind, objectName, triggerTable, triggerEvents, objectSpan));

        string startId;
        if (objectKind == "Trigger")
        {
            startId = NextNodeId();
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
                Span: objectSpan));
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
            startId = AddTerminalNode(FlowNodeKind.Start, startLabel, subtitle, null, objectSpan);
        }

        var endId = NextNodeId();
        var cursor = 0;
        var body = ParseBlockStatements(bodyTokens, ref cursor, parentGroupId: null, loopCtx: null, endNodeId: endId, inTriggerContext, stopOnEndKeyword: false);

        WireExits([new FlowExit(startId, FlowEdgeKind.Sequential, null)], body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        var endLabel = objectKind == "AnonymousBlock" ? "End Block" : $"End {objectKind}";
        AddEndNodeWithId(endId, endLabel, null, new SourceSpan(objectSpan.EndLine, 1, objectSpan.EndLine, 1, objectSpan.StartOffset + objectSpan.Length, 0));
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

        BuildQueryPipeline(
            objectKind: "View",
            objectName: viewName,
            tableName: tableName,
            viewTargetRef: viewTargetRef,
            startLabel: $"VIEW {viewName}",
            startSubtitle: "SQL View",
            endLabel: "End View",
            queryTokens: queryTokens,
            objectSpan: objectSpan,
            viewColumns: viewColumns);
    }

    private void BuildStandaloneCteQuery(IReadOnlyList<SqlToken> queryTokens, SourceSpan objectSpan)
    {
        BuildQueryPipeline(
            objectKind: "Query",
            objectName: "CTE Query",
            tableName: "Output",
            viewTargetRef: null,
            startLabel: "Start CTE Query",
            startSubtitle: null,
            endLabel: "End Query",
            queryTokens: queryTokens,
            objectSpan: objectSpan,
            viewColumns: null);
    }

    private void BuildQueryPipeline(
        string objectKind,
        string objectName,
        string tableName,
        TableReference? viewTargetRef,
        string startLabel,
        string? startSubtitle,
        string endLabel,
        IReadOnlyList<SqlToken> queryTokens,
        SourceSpan objectSpan,
        IReadOnlyList<string>? viewColumns)
    {
        var isView = viewTargetRef is not null;
        queryTokens = ProceduralDmlExtractor.UnwrapOuterParens(queryTokens);
        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, objectKind, objectName, null, null, objectSpan));

        var startId = AddTerminalNode(FlowNodeKind.Start, startLabel, startSubtitle, null, objectSpan);
        var endId = NextNodeId();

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
            var cteBranchId = isView ? null : $"cte_{cteName}";
            var cteBranchLabel = isView ? null : $"L{cteSpan.StartLine} · CTE {cteName}";
            var ext = ProceduralDmlExtractor.Extract(
                cteBody, inTriggerContext: false, externalCteNames: cteNames, branchId: cteBranchId);
            var cteTargetRef = isView
                ? viewTargetRef!
                : new TableReference(
                    Server: null,
                    Database: null,
                    Schema: null,
                    TableName: cteName,
                    FullName: cteName,
                    Alias: null,
                    Operation: TableOperation.Read,
                    IsTempTable: false,
                    IsCte: true,
                    IsVirtualTriggerTable: false);
            var tables = isView
                ? new List<TableReference> { viewTargetRef! }.Concat(ext.Tables).ToList()
                : ext.Tables.ToList();

            var readTargets = ext.Tables
                .Where(t => (!isView || !t.IsCte) && !string.Equals(t.FullName, objectName, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.TableName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();

            var cteNodeId = NextNodeId();
            _nodes.Add(new FlowNode(
                Id: cteNodeId,
                Kind: FlowNodeKind.Select,
                Label: $"CTE {cteName}",
                Subtitle: readTargets.Count > 0 ? $"← {string.Join(", ", readTargets)}" : "Common Table Expression",
                ParentGroupId: null,
                TargetTable: cteTargetRef,
                Tables: tables,
                SqlSnippet: SliceSql(cteSpan, 220),
                LeadingComment: ClaimLeadingComment(cteSpan.StartLine),
                Details: new NodeDetails(
                    null, ext.Joins, ext.WhereSummary, null, false, null, null,
                    ext.JoinRelations, ext.SelectedColumns, ext.SelectedColumnsByTable,
                    cteBranchId, cteBranchLabel),
                Span: cteSpan));

            WireViewParents(ext.Tables, cteNodeIdByName, allCteNodeIds, unconsumedCteIds, cteNodeId, startId, isSingleBranch: false);

            cteNodeIdByName[cteName] = cteNodeId;
            unconsumedCteIds.Add(cteNodeId);
            allCteNodeIds.Add(cteNodeId);
        }

        // Split remaining main query by top-level UNION [ALL] / INTERSECT / EXCEPT
        var remaining = queryTokens.Skip(cursor).ToList();
        var branches = ProceduralDmlExtractor.SplitTopLevelSetBranches(remaining);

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
        else if (isView && branches.Count == 1 && TrySplitWrappedUnionView(branches[0].Tokens) is { } wrapped)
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
                var tables = new List<TableReference> { viewTargetRef! };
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
                    .Where(t => !string.Equals(t.FullName, objectName, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.TableName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var srcPreview = allSources.Take(3).ToList();
                var srcExtra = allSources.Count > 3 ? $" (+{allSources.Count - 3})" : string.Empty;

                var subParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(setOp)) subParts.Add(setOp);
                if (srcPreview.Count > 0) subParts.Add($"← {string.Join(", ", srcPreview)}{srcExtra}");
                var subtitle = subParts.Count > 0 ? string.Join(" · ", subParts) : "UNION Branch";

                var innerId = NextNodeId();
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
                    Span: innerSpan));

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
            var outerTables = new List<TableReference> { viewTargetRef! };
            outerTables.AddRange(outerExt.Tables);

            var outerProjections = RemapViewColumns(outerExt.SelectedColumns, viewColumns);

            var outerSources = outerExt.Tables
                .Where(t => !string.Equals(t.FullName, objectName, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.TableName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();
            var outerId = NextNodeId();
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
                Span: outerSpan));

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

                var branchIdStr = isMulti ? $"b_{idx + 1}" : (isView ? null : "final_select");
                var branchSpan = SpanFromSlice(branchTokens);
                var leadingComment = ClaimLeadingComment(branchSpan.StartLine);
                var branchLabel = isMulti
                    ? BuildBranchLabel(idx + 1, leadingComment)
                    : (isView ? null : "Final SELECT");
                var ext = ProceduralDmlExtractor.Extract(
                    branchTokens, inTriggerContext: false, externalCteNames: cteNames, branchId: branchIdStr);
                var tables = isView
                    ? new List<TableReference> { viewTargetRef! }.Concat(ext.Tables).ToList()
                    : ext.Tables.ToList();

                var allSources = ext.Tables
                    .Where(t => !string.Equals(t.FullName, objectName, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.TableName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var srcPreview = allSources.Take(3).ToList();
                var srcExtra = allSources.Count > 3 ? $" (+{allSources.Count - 3})" : string.Empty;

                var label = isView
                    ? (isMulti ? $"{branchLabel} → {tableName}" : $"SELECT → {tableName}")
                    : (isMulti ? $"{branchLabel} → Output" : "Final SELECT");
                var subParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(setOp)) subParts.Add(setOp);
                if (srcPreview.Count > 0) subParts.Add($"← {string.Join(", ", srcPreview)}{srcExtra}");
                var subtitle = subParts.Count > 0 ? string.Join(" · ", subParts) : (isView ? "View Query" : "Query Output");

                var branchProjections = idx == 0 ? RemapViewColumns(ext.SelectedColumns, viewColumns) : ext.SelectedColumns;

                var branchId = NextNodeId();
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
                    Span: branchSpan));

                WireViewParents(ext.Tables, cteNodeIdByName, allCteNodeIds, unconsumedCteIds, branchId, startId, isSingleBranch: branches.Count == 1);

                AddEdge(branchId, endId, FlowEdgeKind.Sequential, isMulti ? setOp : null);
            }
        }

        AddEndNodeWithId(endId, endLabel, null, new SourceSpan(objectSpan.EndLine, 1, objectSpan.EndLine, 1, objectSpan.StartOffset + objectSpan.Length, 0));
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

        var innerRaw = ProceduralDmlExtractor.UnwrapOuterParens(outerTokens.Skip(openIdx + 1).Take(closeIdx - openIdx - 1).ToList());
        var innerBranches = ProceduralDmlExtractor.SplitTopLevelSetBranches(innerRaw);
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

    public void BuildAdHocBatch(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0 || tokens.All(t => t.Kind is SqlTokenKind.Semicolon or SqlTokenKind.Eof))
        {
            return;
        }

        var first = tokens[0];
        var last = tokens[^1].Kind == SqlTokenKind.Eof && tokens.Count > 1 ? tokens[^2] : tokens[^1];
        var span = SpanFromTokens(first, last);

        var trimmed = tokens.Where(t => t.Kind != SqlTokenKind.Eof).ToList();
        while (trimmed.Count > 0 && trimmed[^1].Kind == SqlTokenKind.Semicolon) trimmed.RemoveAt(trimmed.Count - 1);
        if (trimmed.Count > 0 && trimmed[0].IsKeyword("WITH") && !HasTopLevelSemicolon(trimmed))
        {
            var verbIdx = ProceduralDmlExtractor.FindPrimaryVerbIndex(trimmed);
            if (verbIdx > 0 && trimmed[verbIdx].IsKeyword("SELECT"))
            {
                BuildStandaloneCteQuery(trimmed, span);
                return;
            }
        }

        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, "Batch", "SQL Script Batch", null, null, span));

        var startId = AddTerminalNode(FlowNodeKind.Start, "Start SQL Batch", null, null, span);
        var endId = NextNodeId();

        var cursor = 0;
        var body = ParseBlockStatements(tokens, ref cursor, null, null, endId, inTriggerContext: false, stopOnEndKeyword: false);

        WireExits([new FlowExit(startId, FlowEdgeKind.Sequential, null)], body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        AddEndNodeWithId(endId, "End Batch", null, new SourceSpan(span.EndLine, 1, span.EndLine, 1, span.StartOffset + span.Length, 0));
    }

    private static bool HasTopLevelSemicolon(IReadOnlyList<SqlToken> tokens)
    {
        var depth = 0;
        foreach (var t in tokens)
        {
            if (t.IsSymbol("(")) depth++;
            else if (t.IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && t.Kind == SqlTokenKind.Semicolon) return true;
        }
        return false;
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
                    var declEnd = ProceduralDmlExtractor.FindDepthZeroKeyword(tokens, "BEGIN", pos + 1);
                    if (declEnd > pos)
                    {
                        var declSpan = SpanFromTokens(tokens[pos], tokens[declEnd - 1]);
                        var declNodeId = AddSimpleNode(FlowNodeKind.Declare, "DECLARE", "Local variables", parentGroupId, declSpan);
                        firstEntry ??= declNodeId;
                        WireExits(currentExits, declNodeId);
                        currentExits = [new FlowExit(declNodeId, FlowEdgeKind.Sequential, null)];
                        pos = declEnd;
                        continue;
                    }
                }
            }

            foreach (var cNodeId in EmitCommentedBlocksBefore(tokens[pos].Line, parentGroupId))
            {
                firstEntry ??= cNodeId;
                WireExits(currentExits, cNodeId);
                currentExits = [new FlowExit(cNodeId, FlowEdgeKind.Sequential, null)];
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
                var id = AddSimpleNode(FlowNodeKind.Transaction, "BEGIN TRANSACTION", null, parentGroupId, span);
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
            var id = AddSimpleNode(FlowNodeKind.Return, "RETURN", Collapse(snippet, 70), parentGroupId, span);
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

            while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof && !tokens[pos].IsKeyword("END"))
            {
                if (tokens[pos].IsKeyword("WHEN"))
                {
                    var whenTokens = ConsumeUntilAnyKeyword(tokens, ref pos, "THEN");
                    var whenCond = string.Join(" ", whenTokens.Skip(1).Select(t => t.Text));
                    if (pos < tokens.Count && tokens[pos].IsKeyword("THEN")) pos++;

                    var handlerRes = ParseBlockStatements(tokens, ref pos, catchGroupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "WHEN");
                    if (handlerRes.EntryId is not null)
                    {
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
        var condTokens = ConsumeUntilAnyKeyword(tokens, ref pos, "THEN");
        if (pos < tokens.Count && tokens[pos].IsKeyword("THEN")) pos++;
        else AddDiagnostic(DiagnosticSeverity.Error, "Expected THEN after IF condition.", startTok.Line, startTok.Column);

        var condText = Collapse(string.Join(" ", condTokens.Select(t => t.Text)), 110);
        var condSpan = SpanFromTokens(startTok, condTokens.Count > 0 ? condTokens[^1] : startTok);
        var extraction = ProceduralDmlExtractor.Extract(condTokens, inTriggerContext);

        var condId = NextNodeId();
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
            Span: condSpan));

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
        var headerTokens = ConsumeUntilAnyKeyword(tokens, ref pos, "WHEN");
        var header = Collapse(string.Join(" ", headerTokens.Select(t => t.Text)), 90);
        var caseSpan = SpanFromTokens(caseTok, headerTokens.Count > 0 ? headerTokens[^1] : caseTok);

        var caseId = NextNodeId();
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
            Span: caseSpan));

        var exits = new List<FlowExit>();
        var hasElse = false;

        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof && !tokens[pos].IsKeyword("END"))
        {
            if (tokens[pos].IsKeyword("WHEN"))
            {
                pos++;
                var whenCond = Collapse(string.Join(" ", ConsumeUntilAnyKeyword(tokens, ref pos, "THEN").Select(t => t.Text)), 30);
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

        var condId = NextNodeId();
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
            Span: SpanFromTokens(startTok, startTok)));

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
        var condId = NextNodeId();
        var loopCtx = new LoopContext(condId);

        var bodyRes = ParseBlockStatements(tokens, ref pos, groupId, loopCtx, endNodeId, inTriggerContext, stopOnEndKeyword: true, "UNTIL");
        var condText = "condition";
        if (pos < tokens.Count && tokens[pos].IsKeyword("UNTIL"))
        {
            pos++;
            var untilTokens = ConsumeUntilAnyKeyword(tokens, ref pos, "END");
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
            Span: SpanFromTokens(startTok, startTok)));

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

            var ifId = NextNodeId();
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
                Span: span));

            var brkId = AddSimpleNode(FlowNodeKind.Other, "EXIT LOOP", "Break out of loop", parentGroupId, span);
            AddEdge(ifId, brkId, FlowEdgeKind.TrueBranch, "Exit");
            loopCtx?.BreakExits.Add(new FlowExit(brkId, FlowEdgeKind.BreakExit, "Break"));

            return new BuildResult(ifId, [new FlowExit(ifId, FlowEdgeKind.FalseBranch, "Continue")]);
        }

        var id = AddSimpleNode(FlowNodeKind.Other, slice[0].Value.ToUpperInvariant(), "Exit loop", parentGroupId, span);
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
        var id = AddSimpleNode(FlowNodeKind.Other, slice[0].Value.ToUpperInvariant(), "Next loop iteration", parentGroupId, span);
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
        var extraction = ProceduralDmlExtractor.Extract(slice, inTriggerContext);

        var (kind, label, subtitle, execTarget, isDynamicSql, terminates) = ClassifyLeaf(slice, snippet, extraction);

        var nodeId = NextNodeId();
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
            Span: span));

        if (terminates)
        {
            AddEdge(nodeId, endNodeId, FlowEdgeKind.ReturnExit, "Throw");
            return new BuildResult(nodeId, []);
        }

        return new BuildResult(nodeId, [new FlowExit(nodeId, FlowEdgeKind.Sequential, null)]);
    }

    private static (FlowNodeKind Kind, string Label, string? Subtitle, string? ExecTarget, bool IsDyn, bool Terminates) ClassifyLeaf(
        List<SqlToken> slice,
        string snippet,
        ProceduralDmlExtractor.ExtractionResult extraction)
    {
        var first = slice[0];

        if (first.IsKeyword("INSERT") || first.IsKeyword("REPLACE"))
        {
            return (FlowNodeKind.Insert, extraction.TargetTable?.TableName ?? "INSERT", BuildSourceSummary(extraction.Tables, extraction.WhereSummary), null, false, false);
        }
        if (first.IsKeyword("UPDATE"))
        {
            return (FlowNodeKind.Update, extraction.TargetTable?.TableName ?? "UPDATE", BuildSourceSummary(extraction.Tables, extraction.WhereSummary), null, false, false);
        }
        if (first.IsKeyword("DELETE"))
        {
            return (FlowNodeKind.Delete, extraction.TargetTable?.TableName ?? "DELETE", BuildSourceSummary(extraction.Tables, extraction.WhereSummary), null, false, false);
        }
        if (first.IsKeyword("MERGE"))
        {
            return (FlowNodeKind.Merge, extraction.TargetTable?.TableName ?? "MERGE", BuildSourceSummary(extraction.Tables, extraction.WhereSummary), null, false, false);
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
            return (opKind, extraction.TargetTable?.TableName ?? "WITH CTE", Collapse(snippet, 75), null, false, false);
        }
        if (first.IsKeyword("SELECT"))
        {
            return (FlowNodeKind.Select, extraction.Tables.FirstOrDefault()?.TableName ?? "SELECT", Collapse(snippet, 75), null, false, false);
        }
        if (first.IsKeyword("CALL") || first.IsKeyword("PERFORM") || first.IsKeyword("EXEC"))
        {
            var target = ReadQualifiedCallName(slice, 1);
            return (FlowNodeKind.Exec, target ?? first.Value.ToUpperInvariant(), "Stored Routine call", target, false, false);
        }
        if (first.IsKeyword("EXECUTE"))
        {
            var isDyn = (slice.Count > 1 && slice[1].IsKeyword("IMMEDIATE")) ||
                        slice.Any(t => t.Kind is SqlTokenKind.StringLiteral or SqlTokenKind.DollarQuoted) ||
                        slice.Any(t => t.IsKeyword("FORMAT"));
            var target = isDyn ? "EXECUTE IMMEDIATE / Dynamic SQL" : ReadQualifiedCallName(slice, 1);
            return (FlowNodeKind.Exec, target ?? "EXECUTE", isDyn ? "Dynamic SQL execution" : "Execute statement", target, isDyn, false);
        }
        if (first.IsKeyword("RAISE"))
        {
            if (slice.Count > 1 && slice[1].IsKeyword("NOTICE"))
            {
                return (FlowNodeKind.Print, "RAISE NOTICE", Collapse(snippet, 75), null, false, false);
            }
            return (FlowNodeKind.Throw, "RAISE EXCEPTION", Collapse(snippet, 75), null, false, true);
        }
        if (first.IsKeyword("SIGNAL") || first.IsKeyword("RESIGNAL") || first.IsKeyword("RAISE_APPLICATION_ERROR"))
        {
            return (FlowNodeKind.Throw, first.Value.ToUpperInvariant(), Collapse(snippet, 75), null, false, true);
        }
        if (first.IsKeyword("DBMS_OUTPUT"))
        {
            return (FlowNodeKind.Print, "DBMS_OUTPUT", Collapse(snippet, 75), null, false, false);
        }
        if (first.IsKeyword("SET") || (slice.Count >= 2 && slice[1].IsSymbol(":=")))
        {
            var target = first.Value;
            return (FlowNodeKind.Set, $"SET {target}", Collapse(snippet, 75), null, false, false);
        }
        if (first.IsKeyword("DECLARE"))
        {
            return (FlowNodeKind.Declare, "DECLARE", Collapse(snippet, 75), null, false, false);
        }
        if (first.IsKeyword("COMMIT") || first.IsKeyword("ROLLBACK") || first.IsKeyword("START") || first.IsKeyword("SAVEPOINT"))
        {
            return (FlowNodeKind.Transaction, Collapse(snippet, 40), null, null, false, false);
        }
        if (first.IsKeyword("CREATE") || first.IsKeyword("ALTER") || first.IsKeyword("DROP") || first.IsKeyword("TRUNCATE"))
        {
            return (FlowNodeKind.Ddl, extraction.TargetTable?.TableName ?? Collapse(snippet, 50), "DDL Operation", null, false, false);
        }
        if (first.IsKeyword("OPEN") || first.IsKeyword("FETCH") || first.IsKeyword("CLOSE"))
        {
            return (FlowNodeKind.Cursor, Collapse(snippet, 45), "Cursor operation", null, false, false);
        }

        // Oracle bare procedure call: proc_name(...) or pkg.proc_name(...)
        if (first.IsIdentOrWord && slice.Any(t => t.IsSymbol("(")))
        {
            var callName = ReadQualifiedCallName(slice, 0);
            if (!string.IsNullOrEmpty(callName))
            {
                return (FlowNodeKind.Exec, callName, "Procedure call", callName, false, false);
            }
        }

        return (FlowNodeKind.Other, Collapse(snippet, 45), Collapse(snippet, 75), null, false, false);
    }

    private static string? ReadQualifiedCallName(List<SqlToken> slice, int startIdx) =>
        TryReadQualifiedName(slice, ref startIdx);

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

    internal static List<SqlToken> ExtractBalancedBeginEnd(IReadOnlyList<SqlToken> tokens, ref int pos)
    {
        var result = new List<SqlToken>();
        if (pos >= tokens.Count || !tokens[pos].IsKeyword("BEGIN")) return result;

        var depth = 0;
        var inLoopHeader = false;
        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            var t = tokens[pos];
            result.Add(t);
            pos++;
            if (StepBlockDepth(tokens, pos - 1, ref depth, ref inLoopHeader))
            {
                if (pos < tokens.Count &&
                    (tokens[pos].IsKeyword("IF") || tokens[pos].IsKeyword("LOOP") ||
                     tokens[pos].IsKeyword("WHILE") || tokens[pos].IsKeyword("REPEAT") ||
                     tokens[pos].IsKeyword("CASE")))
                {
                    result.Add(tokens[pos++]);
                }
                if (depth <= 0)
                {
                    if (pos < tokens.Count && tokens[pos].Kind == SqlTokenKind.Semicolon) result.Add(tokens[pos++]);
                    break;
                }
            }
        }
        return result;
    }

    private static bool StepBlockDepth(IReadOnlyList<SqlToken> tokens, int idx, ref int depth, ref bool inLoopHeader)
    {
        var t = tokens[idx];
        if (t.IsKeyword("BEGIN") && !(idx + 1 < tokens.Count &&
            (tokens[idx + 1].IsKeyword("TRANSACTION") || tokens[idx + 1].IsKeyword("TRAN") || tokens[idx + 1].IsKeyword("WORK"))))
        {
            depth++;
            inLoopHeader = false;
        }
        else if ((t.IsKeyword("FOR") || t.IsKeyword("WHILE")) && (idx == 0 || !tokens[idx - 1].IsKeyword("END")))
        {
            depth++;
            inLoopHeader = true;
        }
        else if (t.IsKeyword("LOOP"))
        {
            if (idx > 0 && tokens[idx - 1].IsKeyword("END")) { }
            else if (inLoopHeader) inLoopHeader = false;
            else depth++;
        }
        else if ((t.IsKeyword("IF") || t.IsKeyword("CASE") || t.IsKeyword("REPEAT")) &&
                 (idx == 0 || !tokens[idx - 1].IsKeyword("END")))
        {
            depth++;
        }
        else if (t.IsKeyword("END"))
        {
            inLoopHeader = false;
            depth--;
            return true;
        }
        return false;
    }

    private static bool HasExceptionAtCurrentLevel(IReadOnlyList<SqlToken> tokens, int start)
    {
        var depth = 0;
        var inLoopHeader = false;
        for (var i = start; i < tokens.Count && tokens[i].Kind != SqlTokenKind.Eof; i++)
        {
            if (depth == 0 && tokens[i].IsKeyword("EXCEPTION")) return true;
            if (StepBlockDepth(tokens, i, ref depth, ref inLoopHeader) && depth < 0) return false;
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
            if (depth == 0 && ((stopOnEnd && t.IsKeyword("END")) || extraStops.Any(kw => t.IsKeyword(kw)) || t.IsKeyword("EXCEPTION")))
            {
                break;
            }
            if (StepBlockDepth(tokens, pos, ref depth, ref inLoopHeader) && depth < 0)
            {
                depth = 0;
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

    private string? ClaimLeadingComment(int startLine) =>
        _commentAnalyzer.ClaimLeadingComment(startLine);

    private string AddSimpleNode(FlowNodeKind kind, string label, string? subtitle, string? parentGroupId, SourceSpan span)
    {
        var id = NextNodeId();
        _nodes.Add(new FlowNode(id, kind, label, subtitle, parentGroupId, null, Array.Empty<TableReference>(), SliceSql(span, 200), ClaimLeadingComment(span.StartLine), null, span));
        return id;
    }

    private SourceSpan SpanFromSlice(List<SqlToken> slice) => SpanFromTokens(slice[0], slice[^1]);

    public static SourceSpan SpanFromTokens(SqlToken first, SqlToken last)
    {
        var endLine = last.Line + last.Text.Count(c => c == '\n');
        var endCol = last.Column + last.Length;
        var len = Math.Max(last.Length, (last.Offset + last.Length) - first.Offset);
        return new SourceSpan(first.Line, first.Column, endLine, endCol, first.Offset, len);
    }

    private static string Collapse(string s, int maxLen) =>
        TSql.TSqlFragmentHelpers.CollapseAndTruncate(s, maxLen);
}
