using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing;

public interface ISqlParser
{
    string Dialect { get; }
    string DisplayName { get; }
    FlowGraphDocument Parse(string sql, ParseOptions? options = null);
}
