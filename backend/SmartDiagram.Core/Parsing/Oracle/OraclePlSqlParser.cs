using SmartDiagram.Core.Models;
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

    public FlowGraphDocument Parse(string sql) =>
        ProceduralFlowParserBase.ParseWith(Dialect, sql, Options, HandleToken, IsStandaloneSlash);

    private static bool HandleToken(
        ProceduralFlowParserBase engine,
        ProceduralSqlTokenizer tokenizer,
        List<SqlToken> tokens,
        ref int pos,
        List<SqlToken> pendingAdHoc)
    {
        if (IsStandaloneSlash(tokens, pos))
        {
            ProceduralFlowParserBase.FlushAdHoc(engine, pendingAdHoc);
            pos++;
            return true;
        }

        if (tokens[pos].IsKeyword("CREATE"))
        {
            var kind = DetectOracleObjectKind(tokens, pos);
            if (kind == "PackageBody")
            {
                ProceduralFlowParserBase.FlushAdHoc(engine, pendingAdHoc);
                ParsePackageBody(engine, tokens, ref pos);
                return true;
            }
            if (kind is not null)
            {
                ProceduralFlowParserBase.FlushAdHoc(engine, pendingAdHoc);
                ParseCreatePlSqlObject(engine, tokens, ref pos, kind, packagePrefix: null);
                return true;
            }
        }

        if (tokens[pos].IsKeyword("DECLARE") ||
            (tokens[pos].IsKeyword("BEGIN") && !(pos + 1 < tokens.Count &&
                (tokens[pos + 1].IsKeyword("TRANSACTION") || tokens[pos + 1].IsKeyword("TRAN") ||
                 tokens[pos + 1].IsKeyword("WORK") || tokens[pos + 1].Kind == SqlTokenKind.Semicolon))))
        {
            ProceduralFlowParserBase.FlushAdHoc(engine, pendingAdHoc);
            ParseAnonymousBlock(engine, tokens, ref pos);
            return true;
        }

        return false;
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

        var beginTokens = ProceduralFlowParserBase.ExtractBalancedBeginEnd(tokens, ref i);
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
        var pkgName = ProceduralFlowParserBase.ReadQualifiedName(tokens, ref i);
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
            engine.ParseAndBuildView(tokens, ref i, startTok, stopOnSlash: true);
            pos = i;
            return;
        }

        if (i < tokens.Count) i++; // PROCEDURE / FUNCTION / TRIGGER

        var rawName = ProceduralFlowParserBase.ReadQualifiedName(tokens, ref i);
        var fullName = packagePrefix is not null ? $"{packagePrefix}.{rawName}" : rawName;

        string? timing = null;
        string? triggerTable = null;
        var events = new List<string>();

        if (kind == "Trigger")
        {
            ProceduralFlowParserBase.ParseTriggerHeader(
                tokens, ref i, stopAtDeclare: true, allowInsteadOf: true,
                out timing, out triggerTable, out events);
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

        var beginTokens = ProceduralFlowParserBase.ExtractBalancedBeginEnd(tokens, ref i);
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
