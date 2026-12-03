using System.Diagnostics;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.Procedural;

namespace SmartDiagram.Core.Parsing.MySql;

public sealed class MySqlParser : ISqlParser
{
    public string Dialect => "mysql";
    public string DisplayName => "MySQL (Stored Routines)";

    private static readonly TokenizerOptions Options = new(
        SupportHashLineComment: true,
        SupportDollarQuoting: false,
        SupportBacktickIdent: true,
        SupportColonBind: false,
        SupportDelimiterDirective: true);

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
            if (pendingAdHoc.Count == 0 && tokens[pos].Kind == SqlTokenKind.Semicolon)
            {
                pos++;
                continue;
            }

            if (tokens[pos].IsKeyword("CREATE") || tokens[pos].IsKeyword("ALTER"))
            {
                var kind = DetectRoutineKind(tokens, pos);
                if (kind is not null && (tokens[pos].IsKeyword("CREATE") || kind == "View"))
                {
                    FlushAdHoc(engine, pendingAdHoc);
                    ParseCreateRoutine(engine, tokens, ref pos, kind);
                    continue;
                }
            }

            pendingAdHoc.Add(tokens[pos++]);
        }

        FlushAdHoc(engine, pendingAdHoc);
        return engine.FinalizeDocument(sw);
    }

    private static void FlushAdHoc(ProceduralFlowParserBase engine, List<SqlToken> pending)
    {
        if (pending.Count == 0) return;
        engine.BuildAdHocBatch(pending);
        pending.Clear();
    }

    private static string? DetectRoutineKind(List<SqlToken> tokens, int createIdx)
    {
        for (var i = createIdx + 1; i < Math.Min(tokens.Count, createIdx + 12); i++)
        {
            if (tokens[i].IsKeyword("PROCEDURE")) return "Procedure";
            if (tokens[i].IsKeyword("FUNCTION")) return "Function";
            if (tokens[i].IsKeyword("TRIGGER")) return "Trigger";
            if (tokens[i].IsKeyword("VIEW")) return "View";
            if (tokens[i].IsKeyword("TABLE") || tokens[i].IsKeyword("INDEX")) return null;
        }
        return null;
    }

    private static void ParseCreateRoutine(
        ProceduralFlowParserBase engine,
        List<SqlToken> tokens,
        ref int pos,
        string kind)
    {
        var startTok = tokens[pos];
        var i = pos + 1;
        while (i < tokens.Count && !tokens[i].IsKeyword("PROCEDURE") && !tokens[i].IsKeyword("FUNCTION") && !tokens[i].IsKeyword("TRIGGER") && !tokens[i].IsKeyword("VIEW"))
        {
            i++;
        }
        if (i < tokens.Count) i++; // consume PROCEDURE / FUNCTION / TRIGGER / VIEW

        var name = PostgreSql.PostgreSqlParser.ReadQualifiedName(tokens, ref i);

        if (kind == "View")
        {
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
            while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Semicolon && tokens[i].Kind != SqlTokenKind.Eof)
            {
                queryTokens.Add(tokens[i++]);
            }
            var viewEndTok = i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon
                ? tokens[i]
                : (queryTokens.Count > 0 ? queryTokens[^1] : startTok);
            if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon) i++;
            pos = i;

            engine.BuildView(name, queryTokens, ProceduralFlowParserBase.SpanFromTokens(startTok, viewEndTok));
            return;
        }
        string? timing = null;
        string? triggerTable = null;
        var events = new List<string>();

        if (kind == "Trigger")
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("FOR") && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof)
            {
                if (tokens[i].IsKeyword("BEFORE") || tokens[i].IsKeyword("AFTER")) timing = tokens[i].Value.ToUpperInvariant();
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
            while (i < tokens.Count && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof) i++;
        }
        else
        {
            // Advance to BEGIN
            while (i < tokens.Count && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof) i++;
        }

        var bodyTokens = ExtractBalancedBeginEnd(tokens, ref i);
        var endTok = i > 0 ? tokens[i - 1] : tokens[^1];
        if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon) i++;
        pos = i;

        engine.BuildObject(
            kind,
            name,
            triggerTable,
            events.Count > 0 ? events.Distinct().ToList() : null,
            timing,
            bodyTokens,
            ProceduralFlowParserBase.SpanFromTokens(startTok, endTok),
            inTriggerContext: kind == "Trigger");
    }

    internal static List<SqlToken> ExtractBalancedBeginEnd(List<SqlToken> tokens, ref int pos)
    {
        var result = new List<SqlToken>();
        if (pos >= tokens.Count || !tokens[pos].IsKeyword("BEGIN"))
        {
            return result;
        }

        var depth = 0;
        var inLoopHeader = false;
        while (pos < tokens.Count && tokens[pos].Kind != SqlTokenKind.Eof)
        {
            var t = tokens[pos];
            if (t.IsKeyword("BEGIN") && !(pos + 1 < tokens.Count && (tokens[pos + 1].IsKeyword("TRANSACTION") || tokens[pos + 1].IsKeyword("TRAN") || tokens[pos + 1].IsKeyword("WORK"))))
            {
                depth++;
                inLoopHeader = false;
                result.Add(t);
                pos++;
                continue;
            }
            if ((t.IsKeyword("FOR") || t.IsKeyword("WHILE")) &&
                (pos == 0 || !tokens[pos - 1].IsKeyword("END")))
            {
                depth++;
                inLoopHeader = true;
                result.Add(t);
                pos++;
                continue;
            }
            if (t.IsKeyword("LOOP") &&
                (pos == 0 || !tokens[pos - 1].IsKeyword("END")))
            {
                if (inLoopHeader)
                {
                    inLoopHeader = false;
                }
                else
                {
                    depth++;
                }
                result.Add(t);
                pos++;
                continue;
            }
            if ((t.IsKeyword("IF") || t.IsKeyword("CASE") || t.IsKeyword("REPEAT")) &&
                (pos == 0 || !tokens[pos - 1].IsKeyword("END")))
            {
                depth++;
                result.Add(t);
                pos++;
                continue;
            }
            if (t.IsKeyword("END"))
            {
                inLoopHeader = false;
                depth--;
                result.Add(t);
                pos++;
                // Consume END IF / END LOOP / END WHILE / END REPEAT / END CASE
                if (pos < tokens.Count && (tokens[pos].IsKeyword("IF") || tokens[pos].IsKeyword("LOOP") ||
                                           tokens[pos].IsKeyword("WHILE") || tokens[pos].IsKeyword("REPEAT") ||
                                           tokens[pos].IsKeyword("CASE")))
                {
                    result.Add(tokens[pos++]);
                }
                if (depth <= 0)
                {
                    if (pos < tokens.Count && tokens[pos].Kind == SqlTokenKind.Semicolon) result.Add(tokens[pos++]);
                    break;
                }
                continue;
            }
            result.Add(t);
            pos++;
        }

        return result;
    }
}
