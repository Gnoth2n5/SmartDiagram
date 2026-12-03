using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.Procedural;

internal static class ProceduralDmlExtractor
{
    public sealed record ExtractionResult(
        TableReference? TargetTable,
        IReadOnlyList<TableReference> Tables,
        IReadOnlyList<string> Joins,
        string? WhereSummary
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
        TableReference? targetTable = null;

        if (tokens.Count == 0)
        {
            return new ExtractionResult(null, tables, joins, null);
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
            CollectReadTablesFromClause(tokens, pos, cteNames, inTriggerContext, tables, seen, joins, null);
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
                CollectReadTablesFromClause(tokens, pos, cteNames, inTriggerContext, tables, seen, joins, aliasMap);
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
                    CollectReadTablesFromClause(tokens, pos, cteNames, inTriggerContext, tables, seen, joins, aliasMap);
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
                    CollectReadTablesFromClause(tokens, parsed.Value.NextIdx, cteNames, inTriggerContext, tables, seen, joins, null);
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
                CollectReadTablesFromClause(tokens, parsed.Value.NextIdx, cteNames, inTriggerContext, tables, seen, joins, null);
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
            CollectReadTablesFromClause(tokens, 0, cteNames, inTriggerContext, tables, seen, joins, null);
        }

        // Also detect :NEW / :OLD or NEW.col / OLD.col references in trigger context
        if (inTriggerContext)
        {
            DetectTriggerVirtualTables(tokens, tables, seen);
        }

        var whereSummary = ExtractWhereSummary(tokens);
        return new ExtractionResult(targetTable, tables, joins.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList(), whereSummary);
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
        Dictionary<string, TableReference>? aliasMap)
    {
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
                    AddUnique(tables, seen, tblRef);
                    if (aliasMap is not null && !string.IsNullOrWhiteSpace(tblRef.Alias))
                    {
                        aliasMap.TryAdd(tblRef.Alias, tblRef);
                    }
                    if (joinLabel is not null)
                    {
                        joins.Add($"{joinLabel} {tblRef.FullName}{(tblRef.Alias is not null ? " " + tblRef.Alias : "")}");
                    }
                    i = parsed.Value.NextIdx - 1;
                }
            }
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
