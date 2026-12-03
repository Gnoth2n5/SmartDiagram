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
}
