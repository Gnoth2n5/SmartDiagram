using System.Text;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.Procedural;

internal static class ProceduralDmlExtractor
{
    internal const string DerivedPlaceholderToken = "__smartdiagram_derived__";

    public sealed record ExtractionResult(
        TableReference? TargetTable,
        IReadOnlyList<TableReference> Tables,
        IReadOnlyList<string> Joins,
        string? WhereSummary,
        IReadOnlyList<ExtractedJoinRelation> JoinRelations,
        IReadOnlyList<SelectedColumnInfo>? SelectedColumns = null,
        IReadOnlyDictionary<string, List<string>>? SelectedColumnsByTable = null,
        TableReference? PrimaryAnchor = null
    );

    private sealed record ScopeAnalysisResult(
        TableReference? PrimaryAnchor,
        IReadOnlyList<SelectedColumnInfo> FirstBranchProjections,
        bool IsMultiTableOrUnion
    );

    private static readonly HashSet<string> StopKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SET", "WHERE", "VALUES", "SELECT", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS",
        "ON", "USING", "RETURNING", "INTO", "AS", "GROUP", "ORDER", "HAVING", "LIMIT", "FETCH",
        "UNION", "INTERSECT", "EXCEPT", "WHEN", "THEN", "ELSE", "END", "FROM", "AND", "OR", "BULK"
    };

    private static readonly HashSet<string> NonAliasKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "END", "NULL", "TRUE", "FALSE", "FROM", "INTO", "WHERE", "AS", "AND", "OR", "NOT", "IS", "IN",
        "CASE", "WHEN", "THEN", "ELSE", "DISTINCT", "ALL", "UNIQUE"
    };

    private static readonly HashSet<string> SqlExprKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "CASE", "WHEN", "THEN", "ELSE", "END", "NULL", "AND", "OR", "NOT", "IS", "IN", "AS", "DISTINCT"
    };

    public static ExtractionResult Extract(
        IReadOnlyList<SqlToken> tokens,
        bool inTriggerContext,
        IReadOnlySet<string>? externalCteNames = null,
        string? branchId = null,
        IReadOnlyDictionary<string, TableReference>? externalDerivedAnchors = null,
        IReadOnlyDictionary<string, IReadOnlyList<SelectedColumnInfo>>? externalDerivedProjections = null)
    {
        var cteNames = CollectCteNames(tokens);
        if (externalCteNames is not null)
        {
            foreach (var name in externalCteNames)
            {
                cteNames.Add(name);
            }
        }

        var tables = new List<TableReference>();
        var seenKeyIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var joins = new List<string>();
        var joinRelations = new List<ExtractedJoinRelation>();
        var selectedColumnsByTable = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<SelectedColumnInfo> topProjections = Array.Empty<SelectedColumnInfo>();
        TableReference? targetTable = null;
        TableReference? primaryAnchor = null;

        if (tokens.Count == 0)
        {
            return new ExtractionResult(null, tables, joins, null, joinRelations, topProjections, selectedColumnsByTable, null);
        }

        var verbIdx = FindPrimaryVerbIndex(tokens);
        var first = verbIdx < tokens.Count ? tokens[verbIdx] : tokens[0];

        if (first.IsKeyword("INSERT") || first.IsKeyword("REPLACE"))
        {
            var pos = verbIdx + 1;
            if (pos < tokens.Count && tokens[pos].IsKeyword("IGNORE")) pos++;
            if (pos < tokens.Count && tokens[pos].IsKeyword("INTO")) pos++;
            var parsed = ReadTableName(tokens, pos, TableOperation.Insert, cteNames, inTriggerContext);
            if (parsed is not null)
            {
                targetTable = parsed.Value.Ref;
                AddUnique(tables, seenKeyIndexes, targetTable);
                pos = parsed.Value.NextIdx;
            }
            var scope = AnalyzeQueryScope(
                tokens, pos, cteNames, inTriggerContext, isFilterSubquery: false, branchId,
                tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                updateAliasMap: null, externalDerivedAnchors, externalDerivedProjections);
            topProjections = scope.FirstBranchProjections;
            primaryAnchor = scope.PrimaryAnchor;
        }
        else if (first.IsKeyword("UPDATE"))
        {
            var pos = verbIdx + 1;
            var parsed = ReadTableName(tokens, pos, TableOperation.Update, cteNames, inTriggerContext);
            if (parsed is not null)
            {
                targetTable = parsed.Value.Ref;
                pos = parsed.Value.NextIdx;
                var aliasMap = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
                AnalyzeQueryScope(
                    tokens, pos, cteNames, inTriggerContext, isFilterSubquery: false, branchId,
                    tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                    updateAliasMap: aliasMap, externalDerivedAnchors, externalDerivedProjections);
                if (targetTable.Schema is null && targetTable.Database is null && targetTable.Server is null &&
                    aliasMap.TryGetValue(targetTable.TableName, out var resolved))
                {
                    targetTable = resolved with { Operation = TableOperation.Update };
                }
                AddUnique(tables, seenKeyIndexes, targetTable);
            }
        }
        else if (first.IsKeyword("DELETE"))
        {
            var pos = verbIdx + 1;
            if (pos < tokens.Count && !tokens[pos].IsKeyword("FROM") && tokens[pos].IsIdentOrWord)
            {
                var aliasName = tokens[pos].Value;
                pos++;
                if (pos < tokens.Count && tokens[pos].IsKeyword("FROM")) pos++;
                var parsed = ReadTableName(tokens, pos, TableOperation.Delete, cteNames, inTriggerContext);
                if (parsed is not null)
                {
                    targetTable = parsed.Value.Ref;
                    AddUnique(tables, seenKeyIndexes, targetTable);
                    pos = parsed.Value.NextIdx;
                    var aliasMap = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
                    AnalyzeQueryScope(
                        tokens, pos, cteNames, inTriggerContext, isFilterSubquery: false, branchId,
                        tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                        updateAliasMap: aliasMap, externalDerivedAnchors, externalDerivedProjections);
                    if (!string.Equals(aliasName, targetTable.TableName, StringComparison.OrdinalIgnoreCase) &&
                        aliasMap.TryGetValue(aliasName, out var resolved))
                    {
                        targetTable = resolved with { Operation = TableOperation.Delete };
                    }
                }
            }
            else
            {
                if (pos < tokens.Count && tokens[pos].IsKeyword("FROM")) pos++;
                var parsed = ReadTableName(tokens, pos, TableOperation.Delete, cteNames, inTriggerContext);
                if (parsed is not null)
                {
                    targetTable = parsed.Value.Ref;
                    AddUnique(tables, seenKeyIndexes, targetTable);
                    AnalyzeQueryScope(
                        tokens, parsed.Value.NextIdx, cteNames, inTriggerContext, isFilterSubquery: false, branchId,
                        tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                        updateAliasMap: null, externalDerivedAnchors, externalDerivedProjections);
                }
            }
        }
        else if (first.IsKeyword("MERGE"))
        {
            var pos = verbIdx + 1;
            if (pos < tokens.Count && tokens[pos].IsKeyword("INTO")) pos++;
            var parsed = ReadTableName(tokens, pos, TableOperation.Merge, cteNames, inTriggerContext);
            if (parsed is not null)
            {
                targetTable = parsed.Value.Ref;
                AddUnique(tables, seenKeyIndexes, targetTable);
                AnalyzeQueryScope(
                    tokens, parsed.Value.NextIdx, cteNames, inTriggerContext, isFilterSubquery: false, branchId,
                    tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                    updateAliasMap: null, externalDerivedAnchors, externalDerivedProjections);
            }
        }
        else if (first.IsKeyword("CREATE") || first.IsKeyword("TRUNCATE") || first.IsKeyword("DROP"))
        {
            var op = first.IsKeyword("CREATE") ? TableOperation.Insert : TableOperation.Delete;
            var tblIdx = FindKeyword(tokens, verbIdx, "TABLE");
            if (tblIdx >= 0)
            {
                var pos = tblIdx + 1;
                if (pos + 2 < tokens.Count && tokens[pos].IsKeyword("IF") && tokens[pos + 1].IsKeyword("NOT") && tokens[pos + 2].IsKeyword("EXISTS"))
                    pos += 3;
                else if (pos + 1 < tokens.Count && tokens[pos].IsKeyword("IF") && tokens[pos + 1].IsKeyword("EXISTS"))
                    pos += 2;
                var parsed = ReadTableName(tokens, pos, op, cteNames, inTriggerContext);
                if (parsed is not null)
                {
                    targetTable = parsed.Value.Ref;
                    AddUnique(tables, seenKeyIndexes, targetTable);
                }
            }
        }
        else
        {
            var scope = AnalyzeQueryScope(
                tokens, verbIdx, cteNames, inTriggerContext, isFilterSubquery: false, branchId,
                tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                updateAliasMap: null, externalDerivedAnchors, externalDerivedProjections);
            topProjections = scope.FirstBranchProjections;
            primaryAnchor = scope.PrimaryAnchor;
        }

        if (inTriggerContext)
        {
            DetectTriggerVirtualTables(tokens, tables, seenKeyIndexes);
        }

        var whereSummary = ExtractWhereSummary(tokens);
        return new ExtractionResult(
            targetTable,
            tables,
            joins.Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList(),
            whereSummary,
            joinRelations,
            topProjections,
            selectedColumnsByTable,
            primaryAnchor);
    }

    private static ScopeAnalysisResult AnalyzeQueryScope(
        IReadOnlyList<SqlToken> tokens,
        int startIdx,
        HashSet<string> cteNames,
        bool inTriggerContext,
        bool isFilterSubquery,
        string? branchId,
        List<TableReference> tables,
        Dictionary<string, int> seenKeyIndexes,
        List<string> joins,
        List<ExtractedJoinRelation> joinRelations,
        Dictionary<string, List<string>> selectedColumnsByTable,
        Dictionary<string, TableReference>? updateAliasMap,
        IReadOnlyDictionary<string, TableReference>? externalDerivedAnchors = null,
        IReadOnlyDictionary<string, IReadOnlyList<SelectedColumnInfo>>? externalDerivedProjections = null)
    {
        if (startIdx >= tokens.Count)
        {
            return new ScopeAnalysisResult(null, Array.Empty<SelectedColumnInfo>(), false);
        }

        var slice = UnwrapOuterParens(tokens.Skip(startIdx).ToList());
        if (slice.Count == 0)
        {
            return new ScopeAnalysisResult(null, Array.Empty<SelectedColumnInfo>(), false);
        }

        var branches = SplitTopLevelSetBranches(slice);
        TableReference? primaryAnchor = null;
        IReadOnlyList<SelectedColumnInfo> firstBranchProjections = Array.Empty<SelectedColumnInfo>();
        var isMulti = branches.Count > 1;

        for (var bIdx = 0; bIdx < branches.Count; bIdx++)
        {
            var branch = UnwrapOuterParens(branches[bIdx]);
            if (branch.Count == 0) continue;

            var res = AnalyzeSingleBranch(
                branch, cteNames, inTriggerContext, isFilterSubquery, branchId,
                tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable,
                bIdx == 0 ? updateAliasMap : null,
                bIdx == 0 ? externalDerivedAnchors : null,
                bIdx == 0 ? externalDerivedProjections : null);

            if (res.IsMultiTableOrUnion) isMulti = true;

            if (bIdx == 0)
            {
                primaryAnchor = res.PrimaryAnchor;
                firstBranchProjections = res.FirstBranchProjections;
            }
            else if (primaryAnchor is null)
            {
                primaryAnchor = res.PrimaryAnchor;
            }
        }

        return new ScopeAnalysisResult(primaryAnchor, firstBranchProjections, isMulti);
    }

    private static ScopeAnalysisResult AnalyzeSingleBranch(
        IReadOnlyList<SqlToken> branch,
        HashSet<string> cteNames,
        bool inTriggerContext,
        bool isFilterSubquery,
        string? branchId,
        List<TableReference> tables,
        Dictionary<string, int> seenKeyIndexes,
        List<string> joins,
        List<ExtractedJoinRelation> joinRelations,
        Dictionary<string, List<string>> selectedColumnsByTable,
        Dictionary<string, TableReference>? updateAliasMap,
        IReadOnlyDictionary<string, TableReference>? externalDerivedAnchors,
        IReadOnlyDictionary<string, IReadOnlyList<SelectedColumnInfo>>? externalDerivedProjections)
    {
        var localAliases = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
        var derivedProjections = new Dictionary<string, Dictionary<string, SelectedColumnInfo>>(StringComparer.OrdinalIgnoreCase);
        var handledParenIndices = new HashSet<int>();
        TableReference? branchAnchor = null;
        var baseTableCount = 0;

        if (externalDerivedAnchors is not null)
        {
            foreach (var (aliasKey, anchorTbl) in externalDerivedAnchors)
            {
                localAliases[aliasKey] = anchorTbl;
                branchAnchor ??= anchorTbl;
                baseTableCount++;
            }
        }

        if (externalDerivedProjections is not null)
        {
            foreach (var (aliasKey, cols) in externalDerivedProjections)
            {
                var projMap = new Dictionary<string, SelectedColumnInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in cols)
                {
                    projMap.TryAdd(c.OutputName, c);
                }
                derivedProjections[aliasKey] = projMap;
            }
        }

        void RegisterBaseTable(TableReference tblRef)
        {
            var effectiveRef = isFilterSubquery ? tblRef with { IsFilterOnly = true } : tblRef;
            AddUnique(tables, seenKeyIndexes, effectiveRef);
            if (!string.IsNullOrWhiteSpace(effectiveRef.Alias))
            {
                updateAliasMap?.TryAdd(effectiveRef.Alias, effectiveRef);
                localAliases.TryAdd(effectiveRef.Alias, effectiveRef);
            }
            if (!string.IsNullOrWhiteSpace(effectiveRef.TableName))
            {
                localAliases.TryAdd(effectiveRef.TableName, effectiveRef);
            }
            branchAnchor ??= effectiveRef;
            baseTableCount++;
        }

        TableReference? ConsumeFromItem(ref int cur)
        {
            if (cur >= branch.Count) return null;

            // External pre-split derived UNION placeholder
            if (branch[cur].IsIdentOrWord &&
                string.Equals(branch[cur].Value, DerivedPlaceholderToken, StringComparison.Ordinal))
            {
                cur++;
                var derivedAlias = ReadOptionalAlias(branch, ref cur);
                var key = !string.IsNullOrWhiteSpace(derivedAlias) ? derivedAlias : DerivedPlaceholderToken;
                if (externalDerivedAnchors is not null && externalDerivedAnchors.TryGetValue(key, out var extAnchor))
                {
                    if (!string.IsNullOrWhiteSpace(derivedAlias))
                    {
                        localAliases[derivedAlias] = extAnchor with { Alias = extAnchor.Alias };
                    }
                    branchAnchor ??= extAnchor;
                    return extAnchor;
                }
                return null;
            }

            if (branch[cur].IsSymbol("("))
            {
                var openIdx = cur;
                var closeIdx = FindMatchingParen(branch, openIdx);
                if (closeIdx <= openIdx)
                {
                    cur++;
                    return null;
                }

                handledParenIndices.Add(openIdx);
                var subTokens = branch.Skip(openIdx + 1).Take(closeIdx - openIdx - 1).ToList();
                cur = closeIdx + 1;

                var derivedAlias = ReadOptionalAlias(branch, ref cur);
                var subResult = AnalyzeQueryScope(
                    subTokens, 0, cteNames, inTriggerContext, isFilterSubquery, branchId,
                    tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable, updateAliasMap: null);

                if (subResult.IsMultiTableOrUnion) baseTableCount += 2;
                else if (subResult.PrimaryAnchor is not null) baseTableCount++;

                if (!string.IsNullOrWhiteSpace(derivedAlias))
                {
                    if (subResult.PrimaryAnchor is { } anchor)
                    {
                        // Only assign derived alias onto anchor when the subquery selects from 1 base table (e.g. hold);
                        // keep original alias untouched when derived wraps multi-table join or UNION (e.g. 'a').
                        var boundAnchor = subResult.IsMultiTableOrUnion
                            ? anchor
                            : anchor with { Alias = derivedAlias };
                        localAliases[derivedAlias] = boundAnchor;
                        branchAnchor ??= anchor;
                    }
                    if (subResult.FirstBranchProjections.Count > 0)
                    {
                        var projMap = new Dictionary<string, SelectedColumnInfo>(StringComparer.OrdinalIgnoreCase);
                        foreach (var col in subResult.FirstBranchProjections)
                        {
                            projMap.TryAdd(col.OutputName, col);
                        }
                        derivedProjections[derivedAlias] = projMap;
                    }
                }
                else
                {
                    branchAnchor ??= subResult.PrimaryAnchor;
                }

                return subResult.PrimaryAnchor;
            }

            var parsed = ReadTableName(branch, cur, TableOperation.Read, cteNames, inTriggerContext);
            if (parsed is null) return null;

            var tblRef = parsed.Value.Ref;
            RegisterBaseTable(tblRef);
            cur = parsed.Value.NextIdx;
            return tblRef;
        }

        TableReference? prevAnchorTable = null;
        var depth = 0;

        for (var i = 0; i < branch.Count; i++)
        {
            var tok = branch[i];
            if (tok.IsSymbol("(")) { depth++; continue; }
            if (tok.IsSymbol(")")) { depth = Math.Max(0, depth - 1); continue; }
            if (depth != 0) continue;

            if (tok.IsKeyword("FROM") || tok.IsKeyword("USING") || tok.IsKeyword("JOIN"))
            {
                var joinLabel = BuildJoinLabel(branch, i);
                var cur = i + 1;
                var consumed = ConsumeFromItem(ref cur);
                if (consumed is null && cur == i + 1)
                {
                    continue;
                }

                if (joinLabel is not null && consumed is { } joinedTbl)
                {
                    joins.Add($"{joinLabel} {joinedTbl.FullName}{(joinedTbl.Alias is not null ? " " + joinedTbl.Alias : "")}");
                    var joinKind = joinLabel switch
                    {
                        "LEFT JOIN" => JoinEdgeKind.Left,
                        "RIGHT JOIN" => JoinEdgeKind.Right,
                        "FULL JOIN" => JoinEdgeKind.Full,
                        "CROSS JOIN" => JoinEdgeKind.Cross,
                        _ => JoinEdgeKind.Inner
                    };

                    if (cur < branch.Count && branch[cur].IsKeyword("ON"))
                    {
                        ExtractExplicitOnJoin(branch, cur, tok.Line, joinedTbl, joinKind, isFilterSubquery, branchId, localAliases, joinRelations);
                    }
                    else if (cur + 2 < branch.Count && branch[cur].IsKeyword("USING") && branch[cur + 1].IsSymbol("(") &&
                             prevAnchorTable is not null &&
                             !string.Equals(prevAnchorTable.FullName, joinedTbl.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        var uCols = new List<JoinColumnPair>();
                        var uIdx = cur + 2;
                        while (uIdx < branch.Count && !branch[uIdx].IsSymbol(")"))
                        {
                            if (branch[uIdx].IsIdentOrWord)
                            {
                                uCols.Add(new JoinColumnPair(branch[uIdx].Value, branch[uIdx].Value, branch[uIdx].Line));
                            }
                            uIdx++;
                        }
                        joinRelations.Add(new ExtractedJoinRelation(
                            prevAnchorTable, joinedTbl, joinKind, false, uCols, tok.Line, isFilterSubquery, branchId));
                    }
                    else if (prevAnchorTable is not null &&
                             !string.Equals(prevAnchorTable.FullName, joinedTbl.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        joinRelations.Add(new ExtractedJoinRelation(
                            prevAnchorTable, joinedTbl, joinKind, false, Array.Empty<JoinColumnPair>(), tok.Line, isFilterSubquery, branchId));
                    }
                }
                else if (consumed is not null)
                {
                    prevAnchorTable ??= consumed;
                }

                if (tok.IsKeyword("FROM"))
                {
                    while (cur < branch.Count && branch[cur].IsSymbol(","))
                    {
                        cur++;
                        var beforeCur = cur;
                        ConsumeFromItem(ref cur);
                        if (cur == beforeCur) break;
                    }
                }

                i = cur - 1;
            }
        }

        // Depth-0 WHERE implicit & Oracle (+) joins using strictly localAliases
        if (localAliases.Count >= 2)
        {
            CollectImplicitWhereJoins(branch, localAliases, isFilterSubquery, branchId, joins, joinRelations);
        }

        // Recursively analyze nested subqueries in SELECT / WHERE / HAVING (marking WHERE subqueries as filter subqueries)
        var seenTopWhere = false;
        var scanDepth = 0;
        for (var i = 0; i < branch.Count; i++)
        {
            var tk = branch[i];
            if (scanDepth == 0 && tk.IsKeyword("WHERE"))
            {
                seenTopWhere = true;
            }

            if (tk.IsSymbol("("))
            {
                if (!handledParenIndices.Contains(i))
                {
                    var closeIdx = FindMatchingParen(branch, i);
                    if (closeIdx > i && StartsWithSubquery(branch, i + 1, closeIdx))
                    {
                        var subIsFilter = isFilterSubquery || seenTopWhere ||
                                          (i > 0 && (branch[i - 1].IsKeyword("EXISTS") || branch[i - 1].IsKeyword("IN")));
                        var subTokens = branch.Skip(i + 1).Take(closeIdx - i - 1).ToList();
                        AnalyzeQueryScope(
                            subTokens, 0, cteNames, inTriggerContext, subIsFilter, branchId,
                            tables, seenKeyIndexes, joins, joinRelations, selectedColumnsByTable, updateAliasMap: null);
                        i = closeIdx;
                        continue;
                    }
                }
                scanDepth++;
            }
            else if (tk.IsSymbol(")"))
            {
                scanDepth = Math.Max(0, scanDepth - 1);
            }
        }

        var projections = isFilterSubquery
            ? new List<SelectedColumnInfo>()
            : ExtractBranchSelectProjections(branch, localAliases, derivedProjections, selectedColumnsByTable);

        return new ScopeAnalysisResult(branchAnchor, projections, baseTableCount > 1);
    }

    private static List<SelectedColumnInfo> ExtractBranchSelectProjections(
        IReadOnlyList<SqlToken> branch,
        Dictionary<string, TableReference> localAliases,
        Dictionary<string, Dictionary<string, SelectedColumnInfo>> derivedProjections,
        Dictionary<string, List<string>> selectedColumnsByTable)
    {
        var result = new List<SelectedColumnInfo>();
        var selectIdx = -1;
        var depth = 0;

        for (var i = 0; i < branch.Count; i++)
        {
            if (branch[i].IsSymbol("(")) depth++;
            else if (branch[i].IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && branch[i].IsKeyword("SELECT"))
            {
                selectIdx = i;
                break;
            }
        }

        if (selectIdx < 0)
        {
            return result;
        }

        var cursor = selectIdx + 1;
        while (cursor < branch.Count &&
               (branch[cursor].IsKeyword("DISTINCT") || branch[cursor].IsKeyword("ALL") || branch[cursor].IsKeyword("UNIQUE")))
        {
            cursor++;
        }

        var listEnd = cursor;
        depth = 0;
        while (listEnd < branch.Count)
        {
            var t = branch[listEnd];
            if (t.IsSymbol("(")) { depth++; listEnd++; continue; }
            if (t.IsSymbol(")")) { depth = Math.Max(0, depth - 1); listEnd++; continue; }
            if (depth == 0 && (t.IsKeyword("FROM") || t.IsKeyword("INTO") || t.IsKeyword("BULK")))
            {
                break;
            }
            listEnd++;
        }

        if (listEnd <= cursor)
        {
            return result;
        }

        var items = new List<List<SqlToken>>();
        var current = new List<SqlToken>();
        depth = 0;
        for (var i = cursor; i < listEnd; i++)
        {
            var t = branch[i];
            if (t.IsSymbol("(")) depth++;
            else if (t.IsSymbol(")")) depth = Math.Max(0, depth - 1);

            if (depth == 0 && t.IsSymbol(","))
            {
                if (current.Count > 0)
                {
                    items.Add(current);
                    current = [];
                }
                continue;
            }
            current.Add(t);
        }
        if (current.Count > 0)
        {
            items.Add(current);
        }

        foreach (var item in items)
        {
            if (item.Count == 0) continue;

            var line = item[0].Line;
            string outputName;
            List<SqlToken> exprTokens;
            var asIdx = FindTopLevelAs(item);
            if (asIdx >= 0 && asIdx + 1 < item.Count && item[asIdx + 1].IsIdentOrWord)
            {
                outputName = item[asIdx + 1].Value;
                exprTokens = item.Take(asIdx).ToList();
            }
            else if (item.Count >= 3 && item[^2].IsSymbol(".") && (item[^1].IsIdentOrWord || item[^1].IsSymbol("*")))
            {
                outputName = item[^1].Value;
                exprTokens = item;
            }
            else if (item.Count == 1)
            {
                outputName = item[0].Value;
                exprTokens = item;
            }
            else if (HasTrailingBareAlias(item))
            {
                outputName = item[^1].Value;
                exprTokens = item.Take(item.Count - 1).ToList();
            }
            else
            {
                outputName = FormatSqlTokens(item, 40);
                exprTokens = item;
            }

            var displayExpr = FormatSqlTokens(exprTokens, 110);

            var hasFuncOrOp = false;
            for (var e = 0; e < exprTokens.Count; e++)
            {
                var et = exprTokens[e];
                if (et.IsKeyword("CASE") ||
                    et.IsSymbol("+") || et.IsSymbol("-") || et.IsSymbol("*") || et.IsSymbol("/") || et.IsSymbol("||") ||
                    (et.IsIdentOrWord && e + 1 < exprTokens.Count && exprTokens[e + 1].IsSymbol("(")))
                {
                    hasFuncOrOp = true;
                    break;
                }
            }

            var colsByTable = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var orderedTables = new List<string>();
            var inheritedComputed = false;
            string? inheritedExpr = null;

            void AddSourceRef(string? srcTable, IEnumerable<string> srcCols)
            {
                if (string.IsNullOrWhiteSpace(srcTable)) return;
                if (!colsByTable.TryGetValue(srcTable, out var list))
                {
                    list = [];
                    colsByTable[srcTable] = list;
                    orderedTables.Add(srcTable);
                }

                if (!selectedColumnsByTable.TryGetValue(srcTable, out var tblCols))
                {
                    tblCols = [];
                    selectedColumnsByTable[srcTable] = tblCols;
                }

                foreach (var c in srcCols)
                {
                    if (string.IsNullOrWhiteSpace(c) || c == "*") continue;
                    if (!list.Contains(c, StringComparer.OrdinalIgnoreCase)) list.Add(c);
                    if (!tblCols.Contains(c, StringComparer.OrdinalIgnoreCase)) tblCols.Add(c);
                }
            }

            // Scan alias.col references inside exprTokens
            for (var k = 0; k + 2 < exprTokens.Count; k++)
            {
                if (!exprTokens[k].IsIdentOrWord || !exprTokens[k + 1].IsSymbol(".") ||
                    !(exprTokens[k + 2].IsIdentOrWord || exprTokens[k + 2].IsSymbol("*")))
                {
                    continue;
                }
                if (k > 0 && exprTokens[k - 1].IsSymbol("."))
                {
                    continue;
                }

                var alias = exprTokens[k].Value;
                var col = exprTokens[k + 2].Value;

                if (derivedProjections.TryGetValue(alias, out var dMap) && dMap.TryGetValue(col, out var innerProj))
                {
                    var innerCols = innerProj.SourceColumns is { Count: > 0 }
                        ? innerProj.SourceColumns
                        : (!string.IsNullOrWhiteSpace(innerProj.SourceColumn) ? new[] { innerProj.SourceColumn } : Array.Empty<string>());
                    AddSourceRef(innerProj.SourceTable, innerCols);
                    if (innerProj.IsComputed) inheritedComputed = true;
                    if (exprTokens.Count == 3) inheritedExpr ??= innerProj.Expression;
                }
                else if (localAliases.TryGetValue(alias, out var tblRef))
                {
                    AddSourceRef(tblRef.TableName, new[] { col });
                }
            }

            // If unqualified column (e.g. "GEO" / "HOLDTYPE" in outer SELECT ... FROM (...) a), resolve via derivedProjections
            if (orderedTables.Count == 0 && exprTokens.Count == 1 && exprTokens[0].IsIdentOrWord &&
                !SqlExprKeywords.Contains(exprTokens[0].Value))
            {
                var bareName = exprTokens[0].Value;
                foreach (var dMap in derivedProjections.Values)
                {
                    if (dMap.TryGetValue(bareName, out var innerProj))
                    {
                        var innerCols = innerProj.SourceColumns is { Count: > 0 }
                            ? innerProj.SourceColumns
                            : (!string.IsNullOrWhiteSpace(innerProj.SourceColumn) ? new[] { innerProj.SourceColumn } : Array.Empty<string>());
                        AddSourceRef(innerProj.SourceTable, innerCols);
                        if (innerProj.IsComputed) inheritedComputed = true;
                        inheritedExpr = innerProj.Expression;
                        break;
                    }
                }
            }

            string? primarySourceTable = null;
            string? primarySourceColumn = null;
            IReadOnlyList<string>? primarySourceCols = null;

            if (orderedTables.Count > 0)
            {
                primarySourceTable = orderedTables[0];
                var firstCols = colsByTable[primarySourceTable];
                if (firstCols.Count > 0)
                {
                    primarySourceColumn = string.Join(", ", firstCols);
                    primarySourceCols = firstCols;
                }
            }

            var isComputed = hasFuncOrOp || inheritedComputed || (primarySourceCols is { Count: > 1 });
            var finalExpr = !string.IsNullOrWhiteSpace(inheritedExpr) ? inheritedExpr : displayExpr;

            result.Add(new SelectedColumnInfo(
                outputName,
                finalExpr,
                primarySourceTable,
                primarySourceColumn,
                line,
                primarySourceCols,
                isComputed));
        }

        return result;
    }

    private static int FindTopLevelAs(IReadOnlyList<SqlToken> tokens)
    {
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("(")) depth++;
            else if (tokens[i].IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && tokens[i].IsKeyword("AS")) return i;
        }
        return -1;
    }

    private static bool HasTrailingBareAlias(IReadOnlyList<SqlToken> item)
    {
        if (item.Count < 2) return false;
        var last = item[^1];
        if (!last.IsIdentOrWord || NonAliasKeywords.Contains(last.Value)) return false;
        var prev = item[^2];
        if (prev.IsSymbol(".") || prev.IsSymbol("(") || prev.IsSymbol(",") ||
            prev.IsSymbol("+") || prev.IsSymbol("-") || prev.IsSymbol("*") ||
            prev.IsSymbol("/") || prev.IsSymbol("||"))
        {
            return false;
        }
        if (prev.Kind == SqlTokenKind.Word && NonAliasKeywords.Contains(prev.Value) && !prev.IsKeyword("END") && !prev.IsKeyword("NULL"))
        {
            return false;
        }
        return true;
    }

    private static string FormatSqlTokens(IReadOnlyList<SqlToken> tokens, int maxLen)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i].Text;
            if (i > 0)
            {
                var prev = tokens[i - 1].Text;
                if (t != "." && prev != "." && t != "," && t != ")" && prev != "(" && t != "(")
                {
                    sb.Append(' ');
                }
            }
            sb.Append(t);
            if (sb.Length >= maxLen) break;
        }
        var res = sb.ToString();
        return res.Length > maxLen ? string.Concat(res.AsSpan(0, maxLen - 1), "…") : res;
    }

    private static void ExtractExplicitOnJoin(
        IReadOnlyList<SqlToken> branch,
        int onIdx,
        int line,
        TableReference joinedTbl,
        JoinEdgeKind joinKind,
        bool isFilterSubquery,
        string? branchId,
        Dictionary<string, TableReference> localAliases,
        List<ExtractedJoinRelation> joinRelations)
    {
        var onEnd = onIdx + 1;
        var d = 0;
        while (onEnd < branch.Count)
        {
            var t = branch[onEnd];
            if (t.Kind is SqlTokenKind.Semicolon or SqlTokenKind.Eof) break;
            if (t.IsSymbol("(")) { d++; onEnd++; continue; }
            if (t.IsSymbol(")")) { d = Math.Max(0, d - 1); onEnd++; continue; }
            if (d == 0 && (t.IsKeyword("JOIN") || t.IsKeyword("INNER") || t.IsKeyword("LEFT") ||
                           t.IsKeyword("RIGHT") || t.IsKeyword("FULL") || t.IsKeyword("CROSS") ||
                           t.IsKeyword("WHERE") || t.IsKeyword("GROUP") || t.IsKeyword("ORDER") ||
                           t.IsKeyword("HAVING") || t.IsKeyword("UNION") || t.IsKeyword("INTERSECT") ||
                           t.IsKeyword("EXCEPT") || t.IsKeyword("SET") || t.IsKeyword("WHEN")))
            {
                break;
            }
            onEnd++;
        }

        var byAnchor = new Dictionary<string, (TableReference Anchor, List<JoinColumnPair> Pairs)>(StringComparer.OrdinalIgnoreCase);
        for (var k = onIdx + 1; k + 6 < onEnd; k++)
        {
            if (!branch[k].IsIdentOrWord || !branch[k + 1].IsSymbol(".") || !branch[k + 2].IsIdentOrWord) continue;
            if (!branch[k + 3].IsSymbol("=")) continue;
            if (!branch[k + 4].IsIdentOrWord || !branch[k + 5].IsSymbol(".") || !branch[k + 6].IsIdentOrWord) continue;

            var lAlias = branch[k].Value;
            var lCol = branch[k + 2].Value;
            var rAlias = branch[k + 4].Value;
            var rCol = branch[k + 6].Value;
            if (!localAliases.TryGetValue(lAlias, out var lTbl) || !localAliases.TryGetValue(rAlias, out var rTbl)) continue;

            TableReference? anchor = null;
            var aCol = string.Empty;
            var jCol = string.Empty;
            if (string.Equals(rTbl.FullName, joinedTbl.FullName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(lTbl.FullName, joinedTbl.FullName, StringComparison.OrdinalIgnoreCase))
            {
                anchor = lTbl; aCol = lCol; jCol = rCol;
            }
            else if (string.Equals(lTbl.FullName, joinedTbl.FullName, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(rTbl.FullName, joinedTbl.FullName, StringComparison.OrdinalIgnoreCase))
            {
                anchor = rTbl; aCol = rCol; jCol = lCol;
            }
            if (anchor is null) continue;

            if (!byAnchor.TryGetValue(anchor.FullName, out var grp))
            {
                grp = (anchor, []);
                byAnchor[anchor.FullName] = grp;
            }
            grp.Pairs.Add(new JoinColumnPair(aCol, jCol, branch[k].Line));
        }

        foreach (var grp in byAnchor.Values)
        {
            joinRelations.Add(new ExtractedJoinRelation(
                grp.Anchor,
                joinedTbl,
                joinKind,
                false,
                grp.Pairs,
                line,
                isFilterSubquery,
                branchId));
        }
    }

    internal static string? ReadOptionalAlias(IReadOnlyList<SqlToken> tokens, ref int idx)
    {
        if (idx < tokens.Count && tokens[idx].IsKeyword("AS") && idx + 1 < tokens.Count && tokens[idx + 1].IsIdentOrWord)
        {
            var alias = tokens[idx + 1].Value;
            idx += 2;
            return alias;
        }
        if (idx < tokens.Count && tokens[idx].IsIdentOrWord && !StopKeywords.Contains(tokens[idx].Value))
        {
            var alias = tokens[idx].Value;
            idx += 1;
            return alias;
        }
        return null;
    }

    internal static int FindMatchingParen(IReadOnlyList<SqlToken> tokens, int openIdx)
    {
        var depth = 0;
        for (var i = openIdx; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("(")) depth++;
            else if (tokens[i].IsSymbol(")"))
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static bool StartsWithSubquery(IReadOnlyList<SqlToken> tokens, int start, int endExclusive)
    {
        var i = start;
        while (i < endExclusive && tokens[i].IsSymbol("(")) i++;
        return i < endExclusive && (tokens[i].IsKeyword("SELECT") || tokens[i].IsKeyword("WITH"));
    }

    private static List<SqlToken> UnwrapOuterParens(List<SqlToken> tokens)
    {
        var current = tokens;
        while (current.Count >= 2 && current[0].IsSymbol("(") && current[^1].IsSymbol(")"))
        {
            var closeIdx = FindMatchingParen(current, 0);
            if (closeIdx != current.Count - 1) break;
            current = current.Skip(1).Take(current.Count - 2).ToList();
        }
        return current;
    }

    private static List<List<SqlToken>> SplitTopLevelSetBranches(IReadOnlyList<SqlToken> tokens)
    {
        var result = new List<List<SqlToken>>();
        var current = new List<SqlToken>();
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
                    result.Add(current);
                    current = [];
                }
                if (t.IsKeyword("UNION") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("ALL"))
                {
                    i++;
                }
                continue;
            }

            current.Add(t);
        }

        if (current.Count > 0)
        {
            result.Add(current);
        }

        return result;
    }

    private static int FindPrimaryVerbIndex(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0 || !tokens[0].IsKeyword("WITH"))
        {
            return 0;
        }

        var depth = 0;
        for (var i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("(")) depth++;
            else if (tokens[i].IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && (tokens[i].IsKeyword("SELECT") || tokens[i].IsKeyword("INSERT") ||
                                    tokens[i].IsKeyword("UPDATE") || tokens[i].IsKeyword("DELETE") ||
                                    tokens[i].IsKeyword("MERGE")))
            {
                return i;
            }
        }
        return 0;
    }

    private static HashSet<string> CollectCteNames(IReadOnlyList<SqlToken> tokens)
    {
        var ctes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tokens.Count == 0 || !tokens[0].IsKeyword("WITH"))
        {
            return ctes;
        }

        var depth = 0;
        for (var i = 1; i < tokens.Count - 1; i++)
        {
            if (tokens[i].IsSymbol("(")) depth++;
            else if (tokens[i].IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && tokens[i].IsIdentOrWord && tokens[i + 1].IsKeyword("AS"))
            {
                ctes.Add(tokens[i].Value);
            }
            else if (depth == 0 && (tokens[i].IsKeyword("SELECT") || tokens[i].IsKeyword("INSERT") ||
                                    tokens[i].IsKeyword("UPDATE") || tokens[i].IsKeyword("DELETE") ||
                                    tokens[i].IsKeyword("MERGE")))
            {
                break;
            }
        }

        return ctes;
    }

    private static void CollectImplicitWhereJoins(
        IReadOnlyList<SqlToken> tokens,
        Dictionary<string, TableReference> localAliases,
        bool isFilterSubquery,
        string? branchId,
        List<string> joins,
        List<ExtractedJoinRelation> joinRelations)
    {
        var depth = 0;
        var whereIdx = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("(")) depth++;
            else if (tokens[i].IsSymbol(")")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && tokens[i].IsKeyword("WHERE"))
            {
                whereIdx = i;
                break;
            }
        }

        if (whereIdx < 0)
        {
            return;
        }

        var implicitByTarget = new Dictionary<string, (string Kind, string Line)>(StringComparer.OrdinalIgnoreCase);
        var relGroups = new Dictionary<string, (TableReference Left, TableReference Right, JoinEdgeKind Kind, bool IsPlus, List<JoinColumnPair> Pairs, int Line)>(StringComparer.OrdinalIgnoreCase);

        static bool HasOracleOuterPlus(IReadOnlyList<SqlToken> tks, int idx)
        {
            return idx + 2 < tks.Count &&
                   tks[idx].IsSymbol("(") &&
                   tks[idx + 1].IsSymbol("+") &&
                   tks[idx + 2].IsSymbol(")");
        }

        static string FormatJoinTarget(TableReference tbl) =>
            $"{tbl.FullName}{(tbl.Alias is not null ? " " + tbl.Alias : string.Empty)}";

        var d = 0;
        for (var i = whereIdx + 1; i < tokens.Count; i++)
        {
            var tk = tokens[i];
            if (tk.Kind is SqlTokenKind.Semicolon or SqlTokenKind.Eof) break;
            if (tk.IsSymbol("("))
            {
                var closeIdx = FindMatchingParen(tokens, i);
                if (closeIdx > i && StartsWithSubquery(tokens, i + 1, closeIdx))
                {
                    i = closeIdx;
                    continue;
                }
                d++;
                continue;
            }
            if (tk.IsSymbol(")")) { d = Math.Max(0, d - 1); continue; }
            if (d == 0 && (tk.IsKeyword("GROUP") || tk.IsKeyword("ORDER") || tk.IsKeyword("HAVING") ||
                           tk.IsKeyword("UNION") || tk.IsKeyword("INTERSECT") || tk.IsKeyword("EXCEPT") ||
                           tk.IsKeyword("LIMIT") || tk.IsKeyword("FETCH")))
            {
                break;
            }

            if (i + 6 >= tokens.Count) continue;
            if (!tokens[i].IsIdentOrWord || !tokens[i + 1].IsSymbol(".") || !tokens[i + 2].IsIdentOrWord)
            {
                continue;
            }

            var leftAlias = tokens[i].Value;
            var leftCol = tokens[i + 2].Value;
            var lineNo = tokens[i].Line;
            var pos = i + 3;
            var leftPlus = HasOracleOuterPlus(tokens, pos);
            if (leftPlus) pos += 3;

            if (pos >= tokens.Count || !tokens[pos].IsSymbol("=")) continue;
            pos++;

            if (pos + 2 >= tokens.Count || !tokens[pos].IsIdentOrWord || !tokens[pos + 1].IsSymbol(".") || !tokens[pos + 2].IsIdentOrWord)
            {
                continue;
            }

            var rightAlias = tokens[pos].Value;
            var rightCol = tokens[pos + 2].Value;
            pos += 3;
            var rightPlus = HasOracleOuterPlus(tokens, pos);
            if (rightPlus) pos += 3;

            if (!localAliases.TryGetValue(leftAlias, out var leftTbl) ||
                !localAliases.TryGetValue(rightAlias, out var rightTbl) ||
                string.Equals(leftTbl.FullName, rightTbl.FullName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            TableReference relLeft;
            TableReference relRight;
            string colLeft;
            string colRight;
            JoinEdgeKind relKind;
            bool isPlus;

            if (rightPlus)
            {
                implicitByTarget[rightTbl.FullName] = ("OUTER", $"LEFT JOIN (+) {FormatJoinTarget(rightTbl)}");
                relLeft = leftTbl;
                relRight = rightTbl;
                colLeft = leftCol;
                colRight = rightCol;
                relKind = JoinEdgeKind.Left;
                isPlus = true;
            }
            else if (leftPlus)
            {
                implicitByTarget[leftTbl.FullName] = ("OUTER", $"RIGHT JOIN (+) {FormatJoinTarget(leftTbl)}");
                relLeft = rightTbl;
                relRight = leftTbl;
                colLeft = rightCol;
                colRight = leftCol;
                relKind = JoinEdgeKind.Left;
                isPlus = true;
            }
            else
            {
                if (!implicitByTarget.ContainsKey(rightTbl.FullName))
                {
                    implicitByTarget[rightTbl.FullName] = ("INNER", $"INNER JOIN (WHERE) {FormatJoinTarget(rightTbl)}");
                }
                relLeft = leftTbl;
                relRight = rightTbl;
                colLeft = leftCol;
                colRight = rightCol;
                relKind = JoinEdgeKind.Inner;
                isPlus = false;
            }

            var relKey = $"{relLeft.FullName}->{relRight.FullName}";
            if (!relGroups.TryGetValue(relKey, out var rGrp))
            {
                rGrp = (relLeft, relRight, relKind, isPlus, [], lineNo);
                relGroups[relKey] = rGrp;
            }
            else if (isPlus && !rGrp.IsPlus)
            {
                relGroups[relKey] = (rGrp.Left, rGrp.Right, JoinEdgeKind.Left, true, rGrp.Pairs, rGrp.Line);
                rGrp = relGroups[relKey];
            }
            rGrp.Pairs.Add(new JoinColumnPair(colLeft, colRight, lineNo));

            i = pos - 1;
        }

        foreach (var entry in implicitByTarget.Values)
        {
            if (!joins.Contains(entry.Line, StringComparer.OrdinalIgnoreCase))
            {
                joins.Add(entry.Line);
            }
        }

        foreach (var rGrp in relGroups.Values)
        {
            joinRelations.Add(new ExtractedJoinRelation(
                rGrp.Left,
                rGrp.Right,
                rGrp.Kind,
                rGrp.IsPlus,
                rGrp.Pairs,
                rGrp.Line,
                isFilterSubquery,
                branchId));
        }
    }

    private static string? BuildJoinLabel(IReadOnlyList<SqlToken> tokens, int joinIdx)
    {
        if (!tokens[joinIdx].IsKeyword("JOIN")) return null;
        if (joinIdx > 0)
        {
            var prev = tokens[joinIdx - 1];
            if (prev.IsKeyword("INNER")) return "INNER JOIN";
            if (prev.IsKeyword("LEFT")) return "LEFT JOIN";
            if (prev.IsKeyword("RIGHT")) return "RIGHT JOIN";
            if (prev.IsKeyword("FULL")) return "FULL JOIN";
            if (prev.IsKeyword("CROSS")) return "CROSS JOIN";
            if (prev.IsKeyword("OUTER") && joinIdx > 1)
            {
                return $"{tokens[joinIdx - 2].Value.ToUpperInvariant()} JOIN";
            }
        }
        return "JOIN";
    }

    internal static (TableReference Ref, int NextIdx)? ReadTableName(
        IReadOnlyList<SqlToken> tokens,
        int startIdx,
        TableOperation operation,
        HashSet<string> cteNames,
        bool inTriggerContext)
    {
        if (startIdx >= tokens.Count || !tokens[startIdx].IsIdentOrWord)
        {
            return null;
        }

        var parts = new List<string> { tokens[startIdx].Value };
        var idx = startIdx + 1;
        string? dbLink = null;

        while (idx + 1 < tokens.Count && tokens[idx].IsSymbol(".") && tokens[idx + 1].IsIdentOrWord)
        {
            parts.Add(tokens[idx + 1].Value);
            idx += 2;
        }

        if (idx + 1 < tokens.Count && tokens[idx].IsSymbol("@") && tokens[idx + 1].IsIdentOrWord)
        {
            dbLink = tokens[idx + 1].Value;
            idx += 2;
        }
        else if (idx < tokens.Count && tokens[idx].Kind == SqlTokenKind.Word &&
                 tokens[idx].Value.StartsWith('@') && tokens[idx].Value.Length > 1)
        {
            dbLink = tokens[idx].Value[1..];
            idx += 1;
        }
        else if (parts[^1].Contains('@'))
        {
            var atIdx = parts[^1].IndexOf('@');
            dbLink = parts[^1][(atIdx + 1)..];
            parts[^1] = parts[^1][..atIdx];
        }

        var alias = ReadOptionalAlias(tokens, ref idx);

        string? server = dbLink;
        string? database = null;
        string? schema = null;
        var tableName = parts[^1];

        if (parts.Count == 2)
        {
            schema = parts[0];
        }
        else if (parts.Count == 3)
        {
            database = parts[0];
            schema = parts[1];
        }
        else if (parts.Count >= 4)
        {
            server ??= parts[0];
            database = parts[1];
            schema = parts[2];
        }

        var fullName = string.Join(".", parts) + (dbLink is not null ? $"@{dbLink}" : string.Empty);
        var isQualified = server is not null || database is not null || schema is not null;
        var isTemp = tableName.StartsWith('#');
        var isCte = !isQualified && cteNames.Contains(tableName);
        var isVirtual = inTriggerContext && IsVirtualTriggerName(tableName);

        var tblRef = new TableReference(server, database, schema, tableName, fullName, alias, operation, isTemp, isCte, isVirtual);
        return (tblRef, idx);
    }

    private static void DetectTriggerVirtualTables(
        IReadOnlyList<SqlToken> tokens,
        List<TableReference> tables,
        Dictionary<string, int> seenKeyIndexes)
    {
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var t = tokens[i];
            if ((t.IsKeyword("NEW") || t.IsKeyword("OLD") || t.IsKeyword(":NEW") || t.IsKeyword(":OLD")) &&
                tokens[i + 1].IsSymbol("."))
            {
                var name = t.Value.TrimStart(':').ToUpperInvariant();
                var vRef = new TableReference(null, null, null, name, name, null, TableOperation.Read, false, false, true);
                AddUnique(tables, seenKeyIndexes, vRef);
            }
        }
    }

    private static bool IsVirtualTriggerName(string name)
    {
        var clean = name.TrimStart(':');
        return string.Equals(clean, "NEW", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(clean, "OLD", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(clean, "INSERTED", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(clean, "DELETED", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractWhereSummary(IReadOnlyList<SqlToken> tokens)
    {
        var whereIdx = FindKeyword(tokens, 0, "WHERE");
        if (whereIdx < 0 || whereIdx + 1 >= tokens.Count) return null;

        var parts = new List<string>();
        for (var i = whereIdx + 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind is SqlTokenKind.Semicolon or SqlTokenKind.Eof) break;
            if (t.IsKeyword("GROUP") || t.IsKeyword("ORDER") || t.IsKeyword("HAVING") ||
                t.IsKeyword("LIMIT") || t.IsKeyword("RETURNING")) break;
            parts.Add(t.Text);
        }

        if (parts.Count == 0) return null;
        var text = string.Join(" ", parts);
        return text.Length > 150 ? string.Concat(text.AsSpan(0, 149), "…") : text;
    }

    private static int FindKeyword(IReadOnlyList<SqlToken> tokens, int start, string kw)
    {
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].IsKeyword(kw)) return i;
        }
        return -1;
    }

    private static void AddUnique(List<TableReference> list, Dictionary<string, int> seenKeyIndexes, TableReference item)
    {
        var key = $"{item.Operation}:{item.FullName}";
        if (!seenKeyIndexes.TryGetValue(key, out var existingIdx))
        {
            seenKeyIndexes[key] = list.Count;
            list.Add(item);
        }
        else if (list[existingIdx].IsFilterOnly && !item.IsFilterOnly)
        {
            list[existingIdx] = list[existingIdx] with { IsFilterOnly = false };
        }
    }
}
