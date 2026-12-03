using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Models;

namespace SmartDiagram.Core.Parsing.TSql;

internal static partial class TSqlFragmentHelpers
{
    public static SourceSpan GetSpan(TSqlFragment fragment, string sql)
    {
        if (fragment.StartOffset < 0 || fragment.FragmentLength <= 0)
        {
            var line = Math.Max(1, fragment.StartLine);
            var col = Math.Max(1, fragment.StartColumn);
            return new SourceSpan(line, col, line, col, Math.Max(0, fragment.StartOffset), 0);
        }

        var startOffset = Math.Clamp(fragment.StartOffset, 0, sql.Length);
        var length = Math.Clamp(fragment.FragmentLength, 0, sql.Length - startOffset);
        var snippet = sql.AsSpan(startOffset, length);

        var startLine = Math.Max(1, fragment.StartLine);
        var startCol = Math.Max(1, fragment.StartColumn);
        var endLine = startLine;
        var lastNewlineIdx = -1;

        for (var i = 0; i < snippet.Length; i++)
        {
            if (snippet[i] == '\n')
            {
                endLine++;
                lastNewlineIdx = i;
            }
        }

        var endCol = lastNewlineIdx >= 0
            ? snippet.Length - lastNewlineIdx
            : startCol + snippet.Length;

        return new SourceSpan(startLine, startCol, endLine, Math.Max(1, endCol), startOffset, length);
    }

    public static string GetSnippet(TSqlFragment fragment, string sql)
    {
        if (fragment.StartOffset < 0 || fragment.FragmentLength <= 0)
        {
            return string.Empty;
        }

        var start = Math.Clamp(fragment.StartOffset, 0, sql.Length);
        var len = Math.Clamp(fragment.FragmentLength, 0, sql.Length - start);
        return sql.Substring(start, len).Trim();
    }

    public static string CollapseAndTruncate(string text, int maxLength = 140)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var collapsed = WhitespaceRegex().Replace(text.Trim(), " ");
        if (collapsed.Length <= maxLength)
        {
            return collapsed;
        }

        return string.Concat(collapsed.AsSpan(0, maxLength - 1), "…");
    }

    public static string FormatSchemaObjectName(SchemaObjectName name)
    {
        var parts = new List<string>(4);
        if (name.ServerIdentifier is not null) parts.Add(FormatPart(name.ServerIdentifier.Value));
        if (name.DatabaseIdentifier is not null) parts.Add(FormatPart(name.DatabaseIdentifier.Value));
        if (name.SchemaIdentifier is not null) parts.Add(FormatPart(name.SchemaIdentifier.Value));
        if (name.BaseIdentifier is not null) parts.Add(FormatPart(name.BaseIdentifier.Value));
        return string.Join(".", parts);
    }

    private static string FormatPart(string value)
    {
        return value.Any(char.IsWhiteSpace) ? $"[{value}]" : value;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
