namespace SmartDiagram.Core.Parsing.Procedural;

internal enum SqlTokenKind
{
    Word,
    QuotedIdent,
    StringLiteral,
    DollarQuoted,
    Number,
    Symbol,
    Semicolon,
    LineComment,
    BlockComment,
    Eof
}

internal sealed record SqlToken(
    SqlTokenKind Kind,
    string Text,
    string Value,
    int Line,
    int Column,
    int Offset,
    int Length
)
{
    public bool IsKeyword(string kw) =>
        Kind == SqlTokenKind.Word && string.Equals(Value, kw, StringComparison.OrdinalIgnoreCase);

    public bool IsSymbol(string sym) =>
        Kind == SqlTokenKind.Symbol && string.Equals(Text, sym, StringComparison.Ordinal);

    public bool IsIdentOrWord => Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdent;
}

internal sealed record TokenizerOptions(
    bool SupportHashLineComment = false,
    bool SupportDollarQuoting = false,
    bool SupportBacktickIdent = false,
    bool SupportColonBind = false,
    bool SupportDelimiterDirective = false
);
