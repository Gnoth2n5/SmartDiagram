using System.Text;
using System.Text.RegularExpressions;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.Procedural;

internal sealed partial class ProceduralSqlTokenizer
{
    private readonly TokenizerOptions _options;

    public ProceduralSqlTokenizer(TokenizerOptions options)
    {
        _options = options;
    }

    public (List<SqlToken> Tokens, List<CommentedBlockInfo> CommentedBlocks) Tokenize(
        string sql,
        int baseLine = 1,
        int baseColumn = 1,
        int baseOffset = 0)
    {
        var comments = new List<SqlToken>();
        return TokenizeInternal(sql, comments, baseLine, baseColumn, baseOffset);
    }

    public (List<SqlToken> Tokens, List<SqlToken> Comments, List<CommentedBlockInfo> CommentedBlocks) TokenizeFull(
        string sql,
        int baseLine = 1,
        int baseColumn = 1,
        int baseOffset = 0)
    {
        var allComments = new List<SqlToken>();
        var (tokens, blocks) = TokenizeInternal(sql, allComments, baseLine, baseColumn, baseOffset);
        return (tokens, allComments, blocks);
    }

    private (List<SqlToken> Tokens, List<CommentedBlockInfo> CommentedBlocks) TokenizeInternal(
        string sql,
        List<SqlToken> commentsOut,
        int baseLine,
        int baseColumn,
        int baseOffset)
    {
        // Reuse Tokenize by capturing comments inline
        var tokens = new List<SqlToken>();
        var delimiter = ";";
        var i = 0;
        var line = baseLine;
        var col = baseColumn;
        var len = sql.Length;

        void Advance(int count)
        {
            for (var k = 0; k < count && i < len; k++)
            {
                if (sql[i] == '\n')
                {
                    line++;
                    col = 1;
                }
                else
                {
                    col++;
                }
                i++;
            }
        }

        while (i < len)
        {
            var ch = sql[i];
            if (char.IsWhiteSpace(ch))
            {
                Advance(1);
                continue;
            }

            if (_options.SupportDelimiterDirective &&
                i + 9 <= len &&
                sql.AsSpan(i, 9).Equals("DELIMITER", StringComparison.OrdinalIgnoreCase) &&
                (i == 0 || sql[i - 1] is '\n' or '\r' or ' ' or '\t') &&
                (i + 9 == len || char.IsWhiteSpace(sql[i + 9])))
            {
                Advance(9);
                while (i < len && sql[i] is ' ' or '\t') Advance(1);
                var dStart = i;
                while (i < len && !char.IsWhiteSpace(sql[i])) Advance(1);
                var newDelim = sql[dStart..i].Trim();
                if (!string.IsNullOrEmpty(newDelim)) delimiter = newDelim;
                continue;
            }

            if (delimiter != ";" &&
                i + delimiter.Length <= len &&
                sql.AsSpan(i, delimiter.Length).Equals(delimiter, StringComparison.Ordinal))
            {
                var sl = line; var sc = col; var so = baseOffset + i;
                Advance(delimiter.Length);
                tokens.Add(new SqlToken(SqlTokenKind.Semicolon, delimiter, ";", sl, sc, so, delimiter.Length));
                continue;
            }

            if ((ch == '-' && i + 1 < len && sql[i + 1] == '-') ||
                (_options.SupportHashLineComment && ch == '#'))
            {
                var start = i; var sl = line; var sc = col;
                while (i < len && sql[i] != '\n') Advance(1);
                var raw = sql[start..i];
                commentsOut.Add(new SqlToken(SqlTokenKind.LineComment, raw, raw, sl, sc, baseOffset + start, raw.Length));
                continue;
            }

            if (ch == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                var start = i; var sl = line; var sc = col;
                Advance(2);
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/')) Advance(1);
                if (i + 1 < len) Advance(2); else Advance(len - i);
                var raw = sql[start..i];
                commentsOut.Add(new SqlToken(SqlTokenKind.BlockComment, raw, raw, sl, sc, baseOffset + start, raw.Length));
                continue;
            }

            if (_options.SupportDollarQuoting && ch == '$')
            {
                var tagEnd = i + 1;
                while (tagEnd < len && (char.IsLetterOrDigit(sql[tagEnd]) || sql[tagEnd] == '_')) tagEnd++;
                if (tagEnd < len && sql[tagEnd] == '$')
                {
                    var tag = sql[i..(tagEnd + 1)];
                    var start = i; var sl = line; var sc = col;
                    Advance(tag.Length);
                    var bodyStart = i;
                    var closeIdx = sql.IndexOf(tag, i, StringComparison.Ordinal);
                    if (closeIdx >= 0)
                    {
                        Advance(closeIdx - i);
                        var inner = sql[bodyStart..i];
                        Advance(tag.Length);
                        var raw = sql[start..i];
                        tokens.Add(new SqlToken(SqlTokenKind.DollarQuoted, raw, inner, sl, sc, baseOffset + start, raw.Length));
                        continue;
                    }
                    else
                    {
                        Advance(len - i);
                        var raw = sql[start..i];
                        tokens.Add(new SqlToken(SqlTokenKind.DollarQuoted, raw, sql[bodyStart..i], sl, sc, baseOffset + start, raw.Length));
                        continue;
                    }
                }
            }

            if (ch == '\'')
            {
                var start = i; var sl = line; var sc = col;
                var sb = new StringBuilder();
                Advance(1);
                while (i < len)
                {
                    if (sql[i] == '\'' && i + 1 < len && sql[i + 1] == '\'')
                    {
                        sb.Append('\''); Advance(2);
                    }
                    else if (sql[i] == '\\' && i + 1 < len)
                    {
                        sb.Append(sql[i + 1]); Advance(2);
                    }
                    else if (sql[i] == '\'')
                    {
                        Advance(1); break;
                    }
                    else
                    {
                        sb.Append(sql[i]); Advance(1);
                    }
                }
                var raw = sql[start..i];
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, raw, sb.ToString(), sl, sc, baseOffset + start, raw.Length));
                continue;
            }

            if (ch == '"' || (_options.SupportBacktickIdent && ch == '`') || ch == '[')
            {
                var closeChar = ch == '[' ? ']' : ch;
                var start = i; var sl = line; var sc = col;
                Advance(1);
                var valStart = i;
                while (i < len && sql[i] != closeChar) Advance(1);
                var val = sql[valStart..i];
                if (i < len) Advance(1);
                var raw = sql[start..i];
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdent, raw, val, sl, sc, baseOffset + start, raw.Length));
                continue;
            }

            if (ch == ';')
            {
                var sl = line; var sc = col; var so = baseOffset + i;
                Advance(1);
                tokens.Add(new SqlToken(SqlTokenKind.Semicolon, ";", ";", sl, sc, so, 1));
                continue;
            }

            if (_options.SupportColonBind && ch == ':' && i + 1 < len && IsWordStart(sql[i + 1]))
            {
                var start = i; var sl = line; var sc = col;
                Advance(1);
                while (i < len && IsWordPart(sql[i])) Advance(1);
                var text = sql[start..i];
                tokens.Add(new SqlToken(SqlTokenKind.Word, text, text, sl, sc, baseOffset + start, text.Length));
                continue;
            }

            if (IsWordStart(ch) || (ch == '#' && !_options.SupportHashLineComment && i + 1 < len && IsWordStart(sql[i + 1])))
            {
                var start = i; var sl = line; var sc = col;
                Advance(1);
                while (i < len && IsWordPart(sql[i])) Advance(1);
                var text = sql[start..i];
                tokens.Add(new SqlToken(SqlTokenKind.Word, text, text, sl, sc, baseOffset + start, text.Length));
                continue;
            }

            if (char.IsDigit(ch))
            {
                var start = i; var sl = line; var sc = col;
                while (i < len && (char.IsDigit(sql[i]) || sql[i] == '.')) Advance(1);
                var text = sql[start..i];
                tokens.Add(new SqlToken(SqlTokenKind.Number, text, text, sl, sc, baseOffset + start, text.Length));
                continue;
            }

            if (i + 1 < len)
            {
                var two = sql.Substring(i, 2);
                if (two is ":=" or "<>" or "!=" or "<=" or ">=" or "||" or "::" or "=>")
                {
                    var sl = line; var sc = col; var so = baseOffset + i;
                    Advance(2);
                    tokens.Add(new SqlToken(SqlTokenKind.Symbol, two, two, sl, sc, so, 2));
                    continue;
                }
            }

            {
                var sym = sql.Substring(i, 1);
                var sl = line; var sc = col; var so = baseOffset + i;
                Advance(1);
                tokens.Add(new SqlToken(SqlTokenKind.Symbol, sym, sym, sl, sc, so, 1));
            }
        }

        tokens.Add(new SqlToken(SqlTokenKind.Eof, string.Empty, string.Empty, line, col, baseOffset + len, 0));
        return (tokens, DetectCommentedSqlBlocks(commentsOut));
    }

    private static List<CommentedBlockInfo> DetectCommentedSqlBlocks(List<SqlToken> comments)
    {
        var blocks = new List<CommentedBlockInfo>();
        var idx = 0;
        var seq = 0;

        while (idx < comments.Count)
        {
            var c = comments[idx];
            var lineBreaks = c.Text.Count(ch => ch == '\n');
            if (c.Kind == SqlTokenKind.BlockComment)
            {
                var lc = lineBreaks + 1;
                if (lc >= 2 && CommentSqlRegex().Matches(c.Text).Count >= 1)
                {
                    blocks.Add(new CommentedBlockInfo(
                        $"cmt_{++seq}",
                        CollapseComment(c.Text),
                        lc,
                        new SourceSpan(c.Line, c.Column, c.Line + lineBreaks, 1, c.Offset, c.Length)));
                }
                idx++;
                continue;
            }

            var runEnd = idx;
            while (runEnd + 1 < comments.Count &&
                   comments[runEnd + 1].Kind == SqlTokenKind.LineComment &&
                   comments[runEnd + 1].Line <= comments[runEnd].Line + 1)
            {
                runEnd++;
            }

            var runLines = comments[runEnd].Line - c.Line + 1;
            if (runLines >= 3)
            {
                var combined = string.Join("\n", comments.Skip(idx).Take(runEnd - idx + 1).Select(x => x.Text));
                if (CommentSqlRegex().Matches(combined).Count >= 1)
                {
                    var last = comments[runEnd];
                    blocks.Add(new CommentedBlockInfo(
                        $"cmt_{++seq}",
                        CollapseComment(combined),
                        runLines,
                        new SourceSpan(c.Line, c.Column, last.Line, 1, c.Offset, (last.Offset + last.Length) - c.Offset)));
                }
            }

            idx = runEnd + 1;
        }

        return blocks;
    }

    private static string CollapseComment(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("/*", StringComparison.Ordinal)) s = s[2..];
        if (s.EndsWith("*/", StringComparison.Ordinal)) s = s[..^2];
        var cleaned = string.Join(" ", s.Split('\n').Select(l => l.Trim().TrimStart('-', '#', '*').Trim()).Where(l => l.Length > 0));
        return cleaned.Length > 120 ? string.Concat(cleaned.AsSpan(0, 119), "…") : cleaned;
    }

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_' || c == '@';
    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#';

    [GeneratedRegex(@"\b(INSERT\s+INTO|UPDATE\s+\w|DELETE\s+FROM|SELECT\s+|CALL\s+|PERFORM\s+|EXECUTE\s+|IF\s+.*THEN)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CommentSqlRegex();
}
