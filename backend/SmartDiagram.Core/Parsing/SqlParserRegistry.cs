using System.Buffers;
using System.Text.RegularExpressions;

namespace SmartDiagram.Core.Parsing;

public sealed record SqlDialectDescriptor(string Id, string Name, bool Available);

public sealed partial class SqlParserRegistry
{
    private static readonly SearchValues<string> PgSqlHints = SearchValues.Create(
        ["$$", "LANGUAGE PLPGSQL", "RAISE NOTICE", "PERFORM ", "ON CONFLICT"],
        StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> MySqlHints = SearchValues.Create(
        ["DELIMITER ", "DECLARE EXIT HANDLER", "DECLARE CONTINUE HANDLER", "ON DUPLICATE KEY", "END WHILE", "END REPEAT"],
        StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> OracleHints = SearchValues.Create(
        ["PACKAGE BODY", "DBMS_OUTPUT", "EXECUTE IMMEDIATE", ":NEW.", ":OLD.", "RAISE_APPLICATION_ERROR", "(+)"],
        StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b(?:DECODE|NVL)\s*\(|\b(?:SYSDATE|VARCHAR2)\b|\bFROM\s+DUAL\b", RegexOptions.IgnoreCase)]
    private static partial Regex OracleKeywordRegex();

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

        var span = sql.AsSpan();
        if (span.ContainsAny(PgSqlHints)) return "pgsql";
        if (span.ContainsAny(MySqlHints)) return "mysql";
        if (span.ContainsAny(OracleHints) || OracleKeywordRegex().IsMatch(sql)) return "oracle";
        return "tsql";
    }
}
