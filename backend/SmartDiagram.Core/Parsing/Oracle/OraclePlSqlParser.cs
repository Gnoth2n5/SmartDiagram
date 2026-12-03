using System.Diagnostics;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.MySql;
using SmartDiagram.Core.Parsing.Procedural;

namespace SmartDiagram.Core.Parsing.Oracle;

public sealed class OraclePlSqlParser : ISqlParser
{
    public string Dialect => "oracle";
    public string DisplayName => "Oracle (PL/SQL)";

    private static readonly TokenizerOptions Options = new(
        SupportHashLineComment: false,
        SupportDollarQuoting: false,
        SupportBacktickIdent: false,
        SupportColonBind: true,
        SupportDelimiterDirective: false);

    public FlowGraphDocument Parse(string sql, ParseOptions? options = null)
    {
        var effectiveOptions = options ?? new ParseOptions();
        var sw = Stopwatch.StartNew();
        var tokenizer = new ProceduralSqlTokenizer(Options);
        var (tokens, comments, commentedBlocks) = tokenizer.TokenizeFull(sql ?? string.Empty);

        var engine = new ProceduralFlowParserBase(Dialect, sql ?? string.Empty, comments, commentedBlocks, effectiveOptions);
        if (tokens.Count <= 1)
        {
            return engine.FinalizeDocument(sw);
        }

        var pos = 0;
        var pendingAdHoc = new List<SqlToken>();

        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            if (pendingAdHoc.Count == 0 && (tokens[pos].Kind == SqlTokenKind.Semicolon || IsStandaloneSlash(tokens, pos)))
            {
                pos++;
                continue;
            }

            if (IsStandaloneSlash(tokens, pos))
            {
                FlushAdHoc(engine, pendingAdHoc);
                pos++;
                continue;
            }

            if (tokens[pos].IsKeyword("CREATE"))
            {
                var kind = DetectOracleObjectKind(tokens, pos);
                if (kind == "PackageBody")
                {
                    FlushAdHoc(engine, pendingAdHoc);
                    ParsePackageBody(engine, tokens, ref pos);
                    continue;
                }
                if (kind is not null)
                {
                    FlushAdHoc(engine, pendingAdHoc);
                    ParseCreatePlSqlObject(engine, tokens, ref pos, kind, packagePrefix: null);
                    continue;
                }
            }

            if (tokens[pos].IsKeyword("DECLARE") ||
                (tokens[pos].IsKeyword("BEGIN") && !(pos + 1 < tokens.Count &&
                    (tokens[pos + 1].IsKeyword("TRANSACTION") || tokens[pos + 1].IsKeyword("TRAN") ||
                     tokens[pos + 1].IsKeyword("WORK") || tokens[pos + 1].Kind == SqlTokenKind.Semicolon))))
            {
                FlushAdHoc(engine, pendingAdHoc);
                ParseAnonymousBlock(engine, tokens, ref pos);
                continue;
            }

            pendingAdHoc.Add(tokens[pos++]);
        }

        FlushAdHoc(engine, pendingAdHoc);
        return engine.FinalizeDocument(sw);
    }

    private static bool IsStandaloneSlash(List<SqlToken> tokens, int idx)
    {
        return tokens[idx].IsSymbol("/") &&
               (idx == 0 || tokens[idx - 1].Line < tokens[idx].Line) &&
               (idx + 1 >= tokens.Count || tokens[idx + 1].Kind == SqlTokenKind.Eof || tokens[idx + 1].Line > tokens[idx].Line);
    }

    private static void ParseAnonymousBlock(ProceduralFlowParserBase engine, List<SqlToken> tokens, ref int pos)
    {
        var startTok = tokens[pos];
        var i = pos;
        var bodyTokens = new List<SqlToken>();

        if (tokens[i].IsKeyword("DECLARE"))
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof)
            {
                bodyTokens.Add(tokens[i++]);
            }
        }

        var beginTokens = MySqlParser.ExtractBalancedBeginEnd(tokens, ref i);
        bodyTokens.AddRange(beginTokens);

        if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon)
        {
            i++;
        }
        if (i < tokens.Count && IsStandaloneSlash(tokens, i))
        {
            i++;
        }

        var endTok = i > 0 ? tokens[i - 1] : startTok;
        pos = i;

        engine.BuildObject(
            "AnonymousBlock",
            "PL/SQL Block",
            triggerTable: null,
            triggerEvents: null,
            triggerTiming: null,
            bodyTokens,
            ProceduralFlowParserBase.SpanFromTokens(startTok, endTok),
            inTriggerContext: false);
    }

    private static void FlushAdHoc(ProceduralFlowParserBase engine, List<SqlToken> pending)
    {
        if (pending.Count == 0) return;
        engine.BuildAdHocBatch(pending);
        pending.Clear();
    }

    private static string? DetectOracleObjectKind(List<SqlToken> tokens, int createIdx)
    {
        var i = createIdx + 1;
        if (i + 2 < tokens.Count && tokens[i].IsKeyword("OR") && tokens[i + 1].IsKeyword("REPLACE")) i += 2;
        if (i >= tokens.Count) return null;
        if (tokens[i].IsKeyword("PROCEDURE")) return "Procedure";
        if (tokens[i].IsKeyword("FUNCTION")) return "Function";
        if (tokens[i].IsKeyword("TRIGGER")) return "Trigger";
        if (tokens[i].IsKeyword("PACKAGE") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("BODY")) return "PackageBody";
        for (var j = i; j < Math.Min(tokens.Count, i + 5); j++)
        {
            if (tokens[j].IsKeyword("VIEW")) return "View";
            if (tokens[j].IsKeyword("TABLE") || tokens[j].IsKeyword("INDEX")) return null;
        }
        return null;
    }

    private static void ParsePackageBody(ProceduralFlowParserBase engine, List<SqlToken> tokens, ref int pos)
    {
        var i = pos + 1;
        if (i + 2 < tokens.Count && tokens[i].IsKeyword("OR") && tokens[i + 1].IsKeyword("REPLACE")) i += 2;
        i += 2; // PACKAGE BODY
        var pkgName = PostgreSql.PostgreSqlParser.ReadQualifiedName(tokens, ref i);
        while (i < tokens.Count && !tokens[i].IsKeyword("IS") && !tokens[i].IsKeyword("AS") && tokens[i].Kind != SqlTokenKind.Eof) i++;
        if (i < tokens.Count) i++; // IS / AS

        while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Eof)
        {
            if (tokens[i].IsKeyword("END"))
            {
                while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Semicolon && !tokens[i].IsSymbol("/") && tokens[i].Kind != SqlTokenKind.Eof) i++;
                if (i < tokens.Count) i++;
                break;
            }
            if (tokens[i].IsKeyword("PROCEDURE") || tokens[i].IsKeyword("FUNCTION"))
            {
                var memberKind = tokens[i].IsKeyword("FUNCTION") ? "Function" : "Procedure";
                ParseCreatePlSqlObject(engine, tokens, ref i, memberKind, pkgName);
                continue;
            }
            i++;
        }

        pos = i;
    }

    private static void ParseCreatePlSqlObject(
        ProceduralFlowParserBase engine,
        List<SqlToken> tokens,
        ref int pos,
        string kind,
        string? packagePrefix)
    {
        var startTok = tokens[pos];
        var i = pos;
        if (tokens[i].IsKeyword("CREATE"))
        {
            i++;
            if (i + 2 < tokens.Count && tokens[i].IsKeyword("OR") && tokens[i + 1].IsKeyword("REPLACE")) i += 2;
        }
        if (kind == "View")
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("VIEW")) i++;
            if (i < tokens.Count) i++; // VIEW
            var viewName = PostgreSql.PostgreSqlParser.ReadQualifiedName(tokens, ref i);
            if (i < tokens.Count && tokens[i].IsSymbol("("))
            {
                var pDepth = 1;
                i++;
                while (i < tokens.Count && pDepth > 0)
                {
                    if (tokens[i].IsSymbol("(")) pDepth++;
                    else if (tokens[i].IsSymbol(")")) pDepth--;
                    i++;
                }
            }
            while (i < tokens.Count && !tokens[i].IsKeyword("AS") && tokens[i].Kind != SqlTokenKind.Eof) i++;
            if (i < tokens.Count && tokens[i].IsKeyword("AS")) i++;

            var queryTokens = new List<SqlToken>();
            while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Semicolon && !tokens[i].IsSymbol("/") && tokens[i].Kind != SqlTokenKind.Eof)
            {
                queryTokens.Add(tokens[i++]);
            }
            var viewEndTok = i < tokens.Count && (tokens[i].Kind == SqlTokenKind.Semicolon || tokens[i].IsSymbol("/"))
                ? tokens[i]
                : (queryTokens.Count > 0 ? queryTokens[^1] : startTok);
            if (i < tokens.Count && (tokens[i].Kind == SqlTokenKind.Semicolon || tokens[i].IsSymbol("/"))) i++;
            pos = i;

            engine.BuildView(viewName, queryTokens, ProceduralFlowParserBase.SpanFromTokens(startTok, viewEndTok));
            return;
        }

        if (i < tokens.Count) i++; // PROCEDURE / FUNCTION / TRIGGER

        var rawName = PostgreSql.PostgreSqlParser.ReadQualifiedName(tokens, ref i);
        var fullName = packagePrefix is not null ? $"{packagePrefix}.{rawName}" : rawName;

        string? timing = null;
        string? triggerTable = null;
        var events = new List<string>();

        if (kind == "Trigger")
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("DECLARE") && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof)
            {
                if (tokens[i].IsKeyword("BEFORE") || tokens[i].IsKeyword("AFTER")) timing = tokens[i].Value.ToUpperInvariant();
                else if (tokens[i].IsKeyword("INSTEAD") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("OF"))
                {
                    timing = "INSTEAD OF";
                    i++;
                }
                else if (tokens[i].IsKeyword("INSERT") || tokens[i].IsKeyword("UPDATE") || tokens[i].IsKeyword("DELETE"))
                    events.Add(tokens[i].Value.ToUpperInvariant());
                else if (tokens[i].IsKeyword("ON"))
                {
                    i++;
                    triggerTable = PostgreSql.PostgreSqlParser.ReadQualifiedName(tokens, ref i);
                    continue;
                }
                i++;
            }
        }
        else
        {
            // Advance past parameters and IS/AS to DECLARE or BEGIN
            var parenDepth = 0;
            while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Eof)
            {
                if (tokens[i].IsSymbol("(")) parenDepth++;
                else if (tokens[i].IsSymbol(")")) parenDepth = Math.Max(0, parenDepth - 1);
                else if (parenDepth == 0 && (tokens[i].IsKeyword("BEGIN") || tokens[i].IsKeyword("DECLARE")))
                {
                    break;
                }
                i++;
            }
        }

        // Capture optional DECLARE section + balanced BEGIN...END
        var bodyTokens = new List<SqlToken>();
        if (i < tokens.Count && tokens[i].IsKeyword("DECLARE"))
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof)
            {
                bodyTokens.Add(tokens[i++]);
            }
        }

        var beginTokens = MySqlParser.ExtractBalancedBeginEnd(tokens, ref i);
        bodyTokens.AddRange(beginTokens);

        // Consume optional trailing object name + ';' or '/'
        if (i < tokens.Count && tokens[i].IsIdentOrWord && i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Semicolon)
        {
            i += 2;
        }
        else if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon)
        {
            i++;
        }

        var endTok = i > 0 ? tokens[i - 1] : tokens[^1];
        pos = i;

        engine.BuildObject(
            kind,
            fullName,
            triggerTable,
            events.Count > 0 ? events.Distinct().ToList() : null,
            timing,
            bodyTokens,
            ProceduralFlowParserBase.SpanFromTokens(startTok, endTok),
            inTriggerContext: kind == "Trigger");
    }
}
