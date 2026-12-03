using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.TSql;

internal sealed partial class TSqlCommentMapper
{
    private sealed record TokenComment(
        int StartLine,
        int EndLine,
        int StartOffset,
        int Length,
        string Text,
        bool IsMultiline
    );

    private readonly List<TokenComment> _comments = [];
    private readonly List<CommentedBlockInfo> _commentedBlocks = [];
    private readonly HashSet<int> _claimedCommentIndexes = [];

    public IReadOnlyList<CommentedBlockInfo> CommentedBlocks => _commentedBlocks;

    public TSqlCommentMapper(IList<TSqlParserToken>? tokens)
    {
        if (tokens is null || tokens.Count == 0)
        {
            return;
        }

        foreach (var token in tokens)
        {
            if (token.TokenType is not (TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment))
            {
                continue;
            }

            var raw = token.Text ?? string.Empty;
            var lineBreaks = raw.Count(c => c == '\n');
            var startLine = Math.Max(1, token.Line);
            var endLine = startLine + lineBreaks;
            _comments.Add(new TokenComment(
                startLine,
                endLine,
                Math.Max(0, token.Offset),
                raw.Length,
                raw,
                token.TokenType == TSqlTokenType.MultilineComment
            ));
        }

        DetectCommentedSqlBlocks();
    }

    public string? ClaimLeadingComment(int statementStartLine)
    {
        // Prefer the nearest unclaimed comment ending 1-2 lines before statementStartLine
        for (var i = _comments.Count - 1; i >= 0; i--)
        {
            if (_claimedCommentIndexes.Contains(i))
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
            if (IsSqlCommentedOut(c.Text, c.EndLine - c.StartLine + 1))
            {
                continue;
            }

            _claimedCommentIndexes.Add(i);
            var cleaned = CleanCommentText(c.Text);
            return string.IsNullOrWhiteSpace(cleaned) ? null : TSqlFragmentHelpers.CollapseAndTruncate(cleaned, 160);
        }

        return null;
    }

    private void DetectCommentedSqlBlocks()
    {
        var idx = 0;
        var blockCounter = 0;

        while (idx < _comments.Count)
        {
            var c = _comments[idx];
            var lineCount = c.EndLine - c.StartLine + 1;

            if (c.IsMultiline)
            {
                if (IsSqlCommentedOut(c.Text, lineCount))
                {
                    blockCounter++;
                    _commentedBlocks.Add(BuildBlockInfo(
                        $"cmt_{blockCounter}",
                        c.Text,
                        c.StartLine,
                        c.EndLine,
                        c.StartOffset,
                        c.Length));
                }
                idx++;
                continue;
            }

            // Merge consecutive single-line comments if they form a commented-out SQL block
            var runStart = idx;
            var runEnd = idx;
            while (runEnd + 1 < _comments.Count &&
                   !_comments[runEnd + 1].IsMultiline &&
                   _comments[runEnd + 1].StartLine <= _comments[runEnd].EndLine + 1)
            {
                runEnd++;
            }

            var runLines = _comments[runEnd].EndLine - _comments[runStart].StartLine + 1;
            if (runLines >= 3)
            {
                var combined = string.Join("\n", _comments.Skip(runStart).Take(runEnd - runStart + 1).Select(x => x.Text));
                if (IsSqlCommentedOut(combined, runLines))
                {
                    blockCounter++;
                    var first = _comments[runStart];
                    var last = _comments[runEnd];
                    _commentedBlocks.Add(BuildBlockInfo(
                        $"cmt_{blockCounter}",
                        combined,
                        first.StartLine,
                        last.EndLine,
                        first.StartOffset,
                        (last.StartOffset + last.Length) - first.StartOffset));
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
            new SourceSpan(startLine, 1, endLine, 1, startOffset, length));
    }

    private static bool IsSqlCommentedOut(string text, int lineCount)
    {
        if (lineCount < 2)
        {
            return false;
        }

        var dmlMatches = SqlKeywordRegex().Matches(text);
        return dmlMatches.Count >= 2 || (lineCount >= 4 && dmlMatches.Count >= 1);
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
            .Select(l => l.Trim().TrimStart('-', '*').Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l));

        return string.Join(" ", lines);
    }

    [GeneratedRegex(@"\b(INSERT\s+INTO|UPDATE\s+\w|DELETE\s+(FROM|\w)|SELECT\s+|EXEC\s+|IF\s*\(|WHILE\s+|WAITFOR\s+DELAY|CREATE\s+PROCEDURE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SqlKeywordRegex();
}
