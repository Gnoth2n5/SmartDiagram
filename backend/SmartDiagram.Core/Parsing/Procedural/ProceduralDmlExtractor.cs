using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.Procedural;

internal static class ProceduralDmlExtractor
{
    public sealed record ExtractionResult(
        TableReference? TargetTable,
        IReadOnlyList<TableReference> Tables,
        IReadOnlyList<string> Joins,
        string? WhereSummary,
        IReadOnlyList<ExtractedJoinRelation> JoinRelations
    );

    private static readonly HashSet<string> StopKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SET", "WHERE", "VALUES", "SELECT", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS",
        "ON", "USING", "RETURNING", "INTO", "AS", "GROUP", "ORDER", "HAVING", "LIMIT", "FETCH",
        "UNION", "INTERSECT", "EXCEPT", "WHEN", "THEN", "ELSE", "END", "FROM", "AND", "OR"
    };

    public static ExtractionResult Extract(
        IReadOnlyList<SqlToken> tokens,
        bool inTriggerContext,
        IReadOnlySet<string>? externalCteNames = null)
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
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var joins = new List<string>();
        var allAliases = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
        var joinRelations = new List<ExtractedJoinRelation>();
        TableReference? targetTable = null;

        if (tokens.Count == 0)
        {
            return new ExtractionResult(null, tables, joins, null, joinRelations);
        }

        // Skip leading WITH ... CTE header to determine primary DML verb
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
                AddUnique(tables, seen, targetTable);
                pos = parsed.Value.NextIdx;
            }
            CollectReadTablesFromClause(tokens, pos, cteNames, inTriggerContext, tables, seen, joins, null, allAliases, joinRelations);
        }
        else if (first.IsKeyword("UPDATE"))
        {
            var pos = verbIdx + 1;
            var parsed = ReadTableName(tokens, pos, TableOperation.Update, cteNames, inTriggerContext);
            if (parsed is not null)
            {
                targetTable = parsed.Value.Ref;
                pos = parsed.Value.NextIdx;
                // Check MySQL / PG alias target in multi-table UPDATE: e.g. UPDATE a INNER JOIN real_tbl a
                var aliasMap = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
                CollectReadTablesFromClause(tokens, pos, cteNames, inTriggerContext, tables, seen, joins, aliasMap, allAliases, joinRelations);
                if (targetTable.Schema is null && targetTable.Database is null && targetTable.Server is null &&
                    aliasMap.TryGetValue(targetTable.TableName, out var resolved))
                {
                    targetTable = resolved with { Operation = TableOperation.Update };
                }
                AddUnique(tables, seen, targetTable);
            }
        }
        else if (first.IsKeyword("DELETE"))
        {
            var pos = verbIdx + 1;
            if (pos < tokens.Count && !tokens[pos].IsKeyword("FROM") && tokens[pos].IsIdentOrWord)
            {
                // DELETE alias FROM real_table alias ...
                var aliasName = tokens[pos].Value;
                pos++;
                if (pos < tokens.Count && tokens[pos].IsKeyword("FROM")) pos++;
                var parsed = ReadTableName(tokens, pos, TableOperation.Delete, cteNames, inTriggerContext);
                if (parsed is not null)
                {
                    targetTable = parsed.Value.Ref;
                    AddUnique(tables, seen, targetTable);
                    pos = parsed.Value.NextIdx;
                    var aliasMap = new Dictionary<string, TableReference>(StringComparer.OrdinalIgnoreCase);
                    CollectReadTablesFromClause(tokens, pos, cteNames, inTriggerContext, tables, seen, joins, aliasMap, allAliases, joinRelations);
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
                    AddUnique(tables, seen, targetTable);
                    CollectReadTablesFromClause(tokens, parsed.Value.NextIdx, cteNames, inTriggerContext, tables, seen, joins, null, allAliases, joinRelations);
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
                AddUnique(tables, seen, targetTable);
                CollectReadTablesFromClause(tokens, parsed.Value.NextIdx, cteNames, inTriggerContext, tables, seen, joins, null, allAliases, joinRelations);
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
                    AddUnique(tables, seen, targetTable);
                }
            }
        }
        else
        {
            CollectReadTablesFromClause(tokens, 0, cteNames, inTriggerContext, tables, seen, joins, null, allAliases, joinRelations);
        }

        if (tables.Count >= 2)
        {
            CollectImplicitWhereJoins(tokens, allAliases, joins, joinRelations);
        }

        // Also detect :NEW / :OLD or NEW.col / OLD.col references in trigger context
        if (inTriggerContext)
        {
            DetectTriggerVirtualTables(tokens, tables, seen);
        }

        var whereSummary = ExtractWhereSummary(tokens);
        return new ExtractionResult(targetTable, tables, joins.Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList(), whereSummary, joinRelations);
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

    private static void CollectReadTablesFromClause(
        IReadOnlyList<SqlToken> tokens,
        int startIdx,
        HashSet<string> cteNames,
        bool inTriggerContext,
        List<TableReference> tables,
        HashSet<string> seen,
        List<string> joins,
        Dictionary<string, TableReference>? aliasMap,
        Dictionary<string, TableReference> allAliases,
        List<ExtractedJoinRelation> joinRelations)
    {
        static void RegisterTable(
            TableReference tblRef,
            List<TableReference> tables,
            HashSet<string> seen,
            Dictionary<string, TableReference>? aliasMap,
            Dictionary<string, TableReference> allAliases)
        {
            AddUnique(tables, seen, tblRef);
            if (!string.IsNullOrWhiteSpace(tblRef.Alias))
            {
                aliasMap?.TryAdd(tblRef.Alias, tblRef);
                allAliases.TryAdd(tblRef.Alias, tblRef);
            }
            if (!string.IsNullOrWhiteSpace(tblRef.TableName))
            {
                allAliases.TryAdd(tblRef.TableName, tblRef);
            }
        }

        TableReference? prevAnchorTable = null;

        for (var i = startIdx; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.IsKeyword("FROM") || tok.IsKeyword("USING") || tok.IsKeyword("JOIN"))
            {
                var joinLabel = BuildJoinLabel(tokens, i);
                var next = i + 1;
                if (next < tokens.Count && tokens[next].IsSymbol("("))
                {
                    continue; // Subquery
                }

                var parsed = ReadTableName(tokens, next, TableOperation.Read, cteNames, inTriggerContext);
                if (parsed is not null)
                {
                    var tblRef = parsed.Value.Ref;
                    RegisterTable(tblRef, tables, seen, aliasMap, allAliases);

                    var cur = parsed.Value.NextIdx;

                    if (joinLabel is not null)
                    {
                        joins.Add($"{joinLabel} {tblRef.FullName}{(tblRef.Alias is not null ? " " + tblRef.Alias : "")}");

                        var joinKind = joinLabel switch
                        {
                            "LEFT JOIN" => JoinEdgeKind.Left,
                            "RIGHT JOIN" => JoinEdgeKind.Right,
                            "FULL JOIN" => JoinEdgeKind.Full,
                            "CROSS JOIN" => JoinEdgeKind.Cross,
                            _ => JoinEdgeKind.Inner
                        };

                        if (cur < tokens.Count && tokens[cur].IsKeyword("ON"))
                        {
                            var onEnd = cur + 1;
                            var d = 0;
                            while (onEnd < tokens.Count)
                            {
                                var t = tokens[onEnd];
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
                            for (var k = cur + 1; k + 6 < onEnd; k++)
                            {
                                if (!tokens[k].IsIdentOrWord || !tokens[k + 1].IsSymbol(".") || !tokens[k + 2].IsIdentOrWord) continue;
                                if (!tokens[k + 3].IsSymbol("=")) continue;
                                if (!tokens[k + 4].IsIdentOrWord || !tokens[k + 5].IsSymbol(".") || !tokens[k + 6].IsIdentOrWord) continue;

                                var lAlias = tokens[k].Value;
                                var lCol = tokens[k + 2].Value;
                                var rAlias = tokens[k + 4].Value;
                                var rCol = tokens[k + 6].Value;
                                if (!allAliases.TryGetValue(lAlias, out var lTbl) || !allAliases.TryGetValue(rAlias, out var rTbl)) continue;

                                TableReference? anchor = null;
                                string aCol = string.Empty;
                                string jCol = string.Empty;
                                if (string.Equals(rTbl.FullName, tblRef.FullName, StringComparison.OrdinalIgnoreCase) &&
                                    !string.Equals(lTbl.FullName, tblRef.FullName, StringComparison.OrdinalIgnoreCase))
                                {
                                    anchor = lTbl; aCol = lCol; jCol = rCol;
                                }
                                else if (string.Equals(lTbl.FullName, tblRef.FullName, StringComparison.OrdinalIgnoreCase) &&
                                         !string.Equals(rTbl.FullName, tblRef.FullName, StringComparison.OrdinalIgnoreCase))
                                {
                                    anchor = rTbl; aCol = rCol; jCol = lCol;
                                }
                                if (anchor is null) continue;

                                if (!byAnchor.TryGetValue(anchor.FullName, out var grp))
                                {
                                    grp = (anchor, []);
                                    byAnchor[anchor.FullName] = grp;
                                }
                                grp.Pairs.Add(new JoinColumnPair(aCol, jCol, tokens[k].Line));
                            }

                            foreach (var grp in byAnchor.Values)
                            {
                                joinRelations.Add(new ExtractedJoinRelation(
                                    grp.Anchor,
                                    tblRef,
                                    joinKind,
                                    false,
                                    grp.Pairs,
                                    tok.Line));
                            }
                        }
                        else if (cur + 2 < tokens.Count && tokens[cur].IsKeyword("USING") && tokens[cur + 1].IsSymbol("(") &&
                                 prevAnchorTable is not null &&
                                 !string.Equals(prevAnchorTable.FullName, tblRef.FullName, StringComparison.OrdinalIgnoreCase))
                        {
                            var uCols = new List<JoinColumnPair>();
                            var uIdx = cur + 2;
                            while (uIdx < tokens.Count && !tokens[uIdx].IsSymbol(")"))
                            {
                                if (tokens[uIdx].IsIdentOrWord)
                                {
                                    uCols.Add(new JoinColumnPair(tokens[uIdx].Value, tokens[uIdx].Value, tokens[uIdx].Line));
                                }
                                uIdx++;
                            }
                            joinRelations.Add(new ExtractedJoinRelation(prevAnchorTable, tblRef, joinKind, false, uCols, tok.Line));
                        }
                        else if (prevAnchorTable is not null &&
                                 !string.Equals(prevAnchorTable.FullName, tblRef.FullName, StringComparison.OrdinalIgnoreCase))
                        {
                            joinRelations.Add(new ExtractedJoinRelation(prevAnchorTable, tblRef, joinKind, false, Array.Empty<JoinColumnPair>(), tok.Line));
                        }
                    }
                    else
                    {
                        prevAnchorTable ??= tblRef;
                    }

                    if (tok.IsKeyword("FROM"))
                    {
                        // Support classic ANSI-89 comma-separated FROM tables: FROM T1 a, T2 b, schema.T3 c
                        while (cur < tokens.Count && tokens[cur].IsSymbol(","))
                        {
                            cur++;
                            if (cur < tokens.Count && tokens[cur].IsSymbol("("))
                            {
                                break;
                            }

                            var commaParsed = ReadTableName(tokens, cur, TableOperation.Read, cteNames, inTriggerContext);
                            if (commaParsed is null)
                            {
                                break;
                            }

                            RegisterTable(commaParsed.Value.Ref, tables, seen, aliasMap, allAliases);
                            cur = commaParsed.Value.NextIdx;
                        }
                    }

                    i = cur - 1;
                }
            }
        }
    }

    private static void CollectImplicitWhereJoins(
        IReadOnlyList<SqlToken> tokens,
        Dictionary<string, TableReference> allAliases,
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
            if (tk.IsSymbol("(")) { d++; continue; }
            if (tk.IsSymbol(")")) { d = Math.Max(0, d - 1); continue; }
            if (d == 0 && (tk.IsKeyword("GROUP") || tk.IsKeyword("ORDER") || tk.IsKeyword("HAVING") ||
                           tk.IsKeyword("UNION") || tk.IsKeyword("INTERSECT") || tk.IsKeyword("EXCEPT") ||
                           tk.IsKeyword("LIMIT") || tk.IsKeyword("FETCH")))
            {
                break;
            }

            // Look for pattern: leftAlias . leftCol [(+)] = rightAlias . rightCol [(+)]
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

            if (!allAliases.TryGetValue(leftAlias, out var leftTbl) ||
                !allAliases.TryGetValue(rightAlias, out var rightTbl) ||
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
                rGrp.Line));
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

        // Oracle @DBLINK suffix (e.g. emp@ERP_LINK)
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

        // Optional alias
        string? alias = null;
        if (idx < tokens.Count && tokens[idx].IsKeyword("AS") && idx + 1 < tokens.Count && tokens[idx + 1].IsIdentOrWord)
        {
            alias = tokens[idx + 1].Value;
            idx += 2;
        }
        else if (idx < tokens.Count && tokens[idx].IsIdentOrWord && !StopKeywords.Contains(tokens[idx].Value))
        {
            alias = tokens[idx].Value;
            idx += 1;
        }

        string? server = dbLink;
        string? database = null;
        string? schema = null;
        string tableName = parts[^1];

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
        HashSet<string> seen)
    {
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var t = tokens[i];
            if ((t.IsKeyword("NEW") || t.IsKeyword("OLD") || t.IsKeyword(":NEW") || t.IsKeyword(":OLD")) &&
                tokens[i + 1].IsSymbol("."))
            {
                var name = t.Value.TrimStart(':').ToUpperInvariant();
                var vRef = new TableReference(null, null, null, name, name, null, TableOperation.Read, false, false, true);
                AddUnique(tables, seen, vRef);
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

    private static void AddUnique(List<TableReference> list, HashSet<string> seen, TableReference item)
    {
        var key = $"{item.Operation}:{item.FullName}";
        if (seen.Add(key)) list.Add(item);
    }
}
