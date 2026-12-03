using System.Text.RegularExpressions;

namespace SmartDiagram.Core.Parsing;

public sealed record SqlDialectDescriptor(string Id, string Name, bool Available);

public sealed class SqlParserRegistry
{
    private readonly Dictionary<string, ISqlParser> _parsers;

    public SqlParserRegistry(IEnumerable<ISqlParser> parsers)
    {
        _parsers = parsers.ToDictionary(p => p.Dialect, StringComparer.OrdinalIgnoreCase);
    }

    public ISqlParser? Resolve(string? dialect)
    {
        var key = string.IsNullOrWhiteSpace(dialect) ? "tsql" : dialect.Trim();
        return _parsers.GetValueOrDefault(key);
    }

    public IReadOnlyList<SqlDialectDescriptor> ListDialects()
    {
        return _parsers.Values
            .Select(p => new SqlDialectDescriptor(p.Dialect, p.DisplayName, true))
            .ToList();
    }

    public string DetectDialect(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return "tsql";
        }

        var upper = sql.ToUpperInvariant();

        if (upper.Contains("$$", StringComparison.Ordinal) ||
            upper.Contains("LANGUAGE PLPGSQL", StringComparison.Ordinal) ||
            upper.Contains("RAISE NOTICE", StringComparison.Ordinal) ||
            upper.Contains("PERFORM ", StringComparison.Ordinal) ||
            upper.Contains("ON CONFLICT", StringComparison.Ordinal))
        {
            return "pgsql";
        }

        if (upper.Contains("DELIMITER ", StringComparison.Ordinal) ||
            upper.Contains("DECLARE EXIT HANDLER", StringComparison.Ordinal) ||
            upper.Contains("DECLARE CONTINUE HANDLER", StringComparison.Ordinal) ||
            upper.Contains("ON DUPLICATE KEY", StringComparison.Ordinal) ||
            upper.Contains("END WHILE", StringComparison.Ordinal) ||
            upper.Contains("END REPEAT", StringComparison.Ordinal))
        {
            return "mysql";
        }

        if (upper.Contains("PACKAGE BODY", StringComparison.Ordinal) ||
            upper.Contains("DBMS_OUTPUT", StringComparison.Ordinal) ||
            upper.Contains("EXECUTE IMMEDIATE", StringComparison.Ordinal) ||
            upper.Contains(":NEW.", StringComparison.Ordinal) ||
            upper.Contains(":OLD.", StringComparison.Ordinal) ||
            upper.Contains("RAISE_APPLICATION_ERROR", StringComparison.Ordinal) ||
            upper.Contains("(+)", StringComparison.Ordinal) ||
            Regex.IsMatch(sql, @"\b(DECODE|NVL)\s*\(", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(sql, @"\b(SYSDATE|VARCHAR2)\b", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(sql, @"\bFROM\s+DUAL\b", RegexOptions.IgnoreCase))
        {
            return "oracle";
        }

        return "tsql";
    }
}
