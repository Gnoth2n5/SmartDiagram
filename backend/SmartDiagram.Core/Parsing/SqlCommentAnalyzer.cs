using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.Procedural;
using SmartDiagram.Core.Parsing.TSql;

namespace SmartDiagram.Core.Parsing;

internal sealed partial class SqlCommentAnalyzer
{
    private sealed record CommentEntry(
        int StartLine,
        int EndLine,
        int Column,
        int StartOffset,
        int Length,
        string Text,
        bool IsBlockComment
    );

    private readonly List<CommentEntry> _comments = [];
    private readonly List<CommentedBlockInfo> _commentedBlocks = [];
    private readonly HashSet<int> _claimedIndexes = [];
    private readonly bool _strictBlockDetection;
    private readonly int _leadingMaxLength;

    public IReadOnlyList<CommentedBlockInfo> CommentedBlocks => _commentedBlocks;

    private SqlCommentAnalyzer(bool strictBlockDetection, int leadingMaxLength)
    {
        _strictBlockDetection = strictBlockDetection;
        _leadingMaxLength = leadingMaxLength;
    }

    public static SqlCommentAnalyzer FromTSqlTokens(IList<TSqlParserToken>? tokens)
    {
        var analyzer = new SqlCommentAnalyzer(strictBlockDetection: true, leadingMaxLength: 160);
        if (tokens is null || tokens.Count == 0)
        {
            return analyzer;
        }

        foreach (var token in tokens)
        {
            if (token.TokenType is not (TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment))
            {
                continue;
            }

            var raw = token.Text ?? string.Empty;
            var startLine = Math.Max(1, token.Line);
            var endLine = startLine + raw.Count(c => c == '\n');
            analyzer._comments.Add(new CommentEntry(
                startLine,
                endLine,
                Column: 1,
                Math.Max(0, token.Offset),
                raw.Length,
                raw,
                token.TokenType == TSqlTokenType.MultilineComment));
        }

        analyzer.DetectCommentedSqlBlocks();
        return analyzer;
    }

    public static SqlCommentAnalyzer FromProceduralTokens(IReadOnlyList<SqlToken> comments)
    {
        var analyzer = new SqlCommentAnalyzer(strictBlockDetection: false, leadingMaxLength: 150);
        foreach (var c in comments)
        {
            var endLine = c.Line + c.Text.Count(ch => ch == '\n');
            analyzer._comments.Add(new CommentEntry(
                c.Line,
                endLine,
                c.Column,
                c.Offset,
                c.Length,
                c.Text,
                c.Kind == SqlTokenKind.BlockComment));
        }

        analyzer.DetectCommentedSqlBlocks();
        return analyzer;
    }

    public string? ClaimLeadingComment(int statementStartLine)
    {
        // Prefer the nearest unclaimed comment ending 1-2 lines before statementStartLine
        for (var i = _comments.Count - 1; i >= 0; i--)
        {
            if (_claimedIndexes.Contains(i))
            {
                continue;
            }

            var c = _comments[i];
            if (c.EndLine > statementStartLine - 1)
            {
                continue;
            }

            if (statementStartLine - c.EndLine > 2)
            {
                break;
            }

            // Do not attach giant commented-out SQL blocks as a leading comment
            if (_strictBlockDetection && IsSqlCommentedOut(c.Text, c.EndLine - c.StartLine + 1))
            {
                continue;
            }

            _claimedIndexes.Add(i);
            var cleaned = CleanCommentText(c.Text);
            return string.IsNullOrWhiteSpace(cleaned)
                ? null
                : TSqlFragmentHelpers.CollapseAndTruncate(cleaned, _leadingMaxLength);
        }

        return null;
    }

    private void DetectCommentedSqlBlocks()
    {
        var idx = 0;
        var seq = 0;

        while (idx < _comments.Count)
        {
            var c = _comments[idx];
            var lineCount = c.EndLine - c.StartLine + 1;

            if (c.IsBlockComment)
            {
                if (IsSqlCommentedOut(c.Text, lineCount))
                {
                    _commentedBlocks.Add(BuildBlockInfo(
                        $"cmt_{++seq}",
                        c.Text,
                        c.StartLine,
                        c.EndLine,
                        c.Column,
                        c.StartOffset,
                        c.Length));
                }
                idx++;
                continue;
            }

            // Merge consecutive single-line comments if they form a commented-out SQL block
            var runEnd = idx;
            while (runEnd + 1 < _comments.Count &&
                   !_comments[runEnd + 1].IsBlockComment &&
                   _comments[runEnd + 1].StartLine <= _comments[runEnd].EndLine + 1)
            {
                runEnd++;
            }

            var runLines = _comments[runEnd].EndLine - c.StartLine + 1;
            if (runLines >= 3)
            {
                var combined = string.Join("\n", _comments.Skip(idx).Take(runEnd - idx + 1).Select(x => x.Text));
                if (IsSqlCommentedOut(combined, runLines))
                {
                    var last = _comments[runEnd];
                    _commentedBlocks.Add(BuildBlockInfo(
                        $"cmt_{++seq}",
                        combined,
                        c.StartLine,
                        last.EndLine,
                        c.Column,
                        c.StartOffset,
                        (last.StartOffset + last.Length) - c.StartOffset));
                }
            }

            idx = runEnd + 1;
        }
    }

    private static CommentedBlockInfo BuildBlockInfo(
        string id,
        string rawText,
        int startLine,
        int endLine,
        int column,
        int startOffset,
        int length)
    {
        var lineCount = endLine - startLine + 1;
        var cleaned = CleanCommentText(rawText);
        var preview = TSqlFragmentHelpers.CollapseAndTruncate(cleaned, 120);
        return new CommentedBlockInfo(
            id,
            preview,
            lineCount,
            new SourceSpan(startLine, column, endLine, 1, startOffset, length));
    }

    private bool IsSqlCommentedOut(string text, int lineCount)
    {
        if (lineCount < 2)
        {
            return false;
        }

        if (_strictBlockDetection)
        {
            var matches = TSqlKeywordRegex().Matches(text);
            return matches.Count >= 2 || (lineCount >= 4 && matches.Count >= 1);
        }

        return ProcKeywordRegex().Matches(text).Count >= 1;
    }

    private static string CleanCommentText(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("/*", StringComparison.Ordinal))
        {
            s = s[2..];
            if (s.EndsWith("*/", StringComparison.Ordinal))
            {
                s = s[..^2];
            }
        }

        var lines = s.Split('\n')
            .Select(l => l.Trim().TrimStart('-', '#', '/', '*').Trim())
            .Where(l => l.Length > 0);

        return string.Join(" ", lines);
    }

    [GeneratedRegex(@"\b(INSERT\s+INTO|UPDATE\s+\w|DELETE\s+(FROM|\w)|SELECT\s+|EXEC\s+|IF\s*\(|WHILE\s+|WAITFOR\s+DELAY|CREATE\s+PROCEDURE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TSqlKeywordRegex();

    [GeneratedRegex(@"\b(INSERT\s+INTO|UPDATE\s+\w|DELETE\s+FROM|SELECT\s+|CALL\s+|PERFORM\s+|EXECUTE\s+|IF\s+.*THEN)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProcKeywordRegex();
}
