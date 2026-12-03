using System.Diagnostics;
using SmartDiagram.Core.Models;
using SmartDiagram.Core.Parsing.Procedural;

namespace SmartDiagram.Core.Parsing.PostgreSql;

public sealed class PostgreSqlParser : ISqlParser
{
    public string Dialect => "pgsql";
    public string DisplayName => "PostgreSQL (PL/pgSQL)";

    private static readonly TokenizerOptions Options = new(
        SupportHashLineComment: false,
        SupportDollarQuoting: true,
        SupportBacktickIdent: false,
        SupportColonBind: false,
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
            if (pendingAdHoc.Count == 0 && tokens[pos].Kind == SqlTokenKind.Semicolon)
            {
                pos++;
                continue;
            }

            if (tokens[pos].IsKeyword("CREATE"))
            {
                var routineKind = DetectRoutineKind(tokens, pos);
                if (routineKind is not null)
                {
                    FlushAdHoc(engine, pendingAdHoc);
                    ParseCreateRoutineOrTrigger(engine, tokenizer, tokens, ref pos, routineKind);
                    continue;
                }
            }

            // Collect non-CREATE-routine tokens as ad-hoc batch until next top-level routine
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
        var i = createIdx + 1;
        if (i + 2 < tokens.Count && tokens[i].IsKeyword("OR") && tokens[i + 1].IsKeyword("REPLACE")) i += 2;
        if (i >= tokens.Count) return null;
        if (tokens[i].IsKeyword("PROCEDURE")) return "Procedure";
        if (tokens[i].IsKeyword("FUNCTION")) return "Function";
        if (tokens[i].IsKeyword("TRIGGER") || (tokens[i].IsKeyword("CONSTRAINT") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("TRIGGER")))
            return "Trigger";
        if (tokens[i].IsKeyword("VIEW") ||
            ((tokens[i].IsKeyword("TEMP") || tokens[i].IsKeyword("TEMPORARY") || tokens[i].IsKeyword("MATERIALIZED")) &&
             i + 1 < tokens.Count && tokens[i + 1].IsKeyword("VIEW")))
            return "View";
        return null;
    }

    private static void ParseCreateRoutineOrTrigger(
        ProceduralFlowParserBase engine,
        ProceduralSqlTokenizer tokenizer,
        List<SqlToken> tokens,
        ref int pos,
        string kind)
    {
        var startTok = tokens[pos];
        var i = pos + 1;
        if (i + 2 < tokens.Count && tokens[i].IsKeyword("OR") && tokens[i + 1].IsKeyword("REPLACE")) i += 2;
        if (i < tokens.Count && (tokens[i].IsKeyword("CONSTRAINT") || tokens[i].IsKeyword("TEMP") || tokens[i].IsKeyword("TEMPORARY") || tokens[i].IsKeyword("MATERIALIZED"))) i++;
        if (i < tokens.Count) i++; // PROCEDURE / FUNCTION / TRIGGER / VIEW

        var name = ReadQualifiedName(tokens, ref i);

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

        if (kind == "Trigger")
        {
            // CREATE TRIGGER trg_name BEFORE|AFTER|INSTEAD OF INSERT OR UPDATE ON tbl ... EXECUTE FUNCTION fn()
            string? timing = null;
            var events = new List<string>();
            string? targetTable = null;
            string? execFunc = null;

            while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Semicolon && tokens[i].Kind != SqlTokenKind.Eof)
            {
                var t = tokens[i];
                if (t.IsKeyword("BEFORE") || t.IsKeyword("AFTER")) timing = t.Value.ToUpperInvariant();
                else if (t.IsKeyword("INSTEAD") && i + 1 < tokens.Count && tokens[i + 1].IsKeyword("OF"))
                {
                    timing = "INSTEAD OF";
                    i++;
                }
                else if (t.IsKeyword("INSERT") || t.IsKeyword("UPDATE") || t.IsKeyword("DELETE") || t.IsKeyword("TRUNCATE"))
                {
                    events.Add(t.Value.ToUpperInvariant());
                }
                else if (t.IsKeyword("ON"))
                {
                    i++;
                    targetTable = ReadQualifiedName(tokens, ref i);
                    continue;
                }
                else if (t.IsKeyword("EXECUTE") && i + 2 < tokens.Count &&
                         (tokens[i + 1].IsKeyword("FUNCTION") || tokens[i + 1].IsKeyword("PROCEDURE")))
                {
                    i += 2;
                    execFunc = ReadQualifiedName(tokens, ref i);
                    break;
                }
                i++;
            }

            while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Semicolon && tokens[i].Kind != SqlTokenKind.Eof) i++;
            var endTok = i < tokens.Count ? tokens[i] : tokens[^1];
            if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon) i++;
            pos = i;

            var bodyTokens = new List<SqlToken>();
            if (!string.IsNullOrWhiteSpace(execFunc))
            {
                bodyTokens.Add(new SqlToken(SqlTokenKind.Word, "CALL", "CALL", endTok.Line, 1, endTok.Offset, 4));
                bodyTokens.Add(new SqlToken(SqlTokenKind.Word, execFunc, execFunc, endTok.Line, 6, endTok.Offset, execFunc.Length));
                bodyTokens.Add(new SqlToken(SqlTokenKind.Symbol, "(", "(", endTok.Line, 6, endTok.Offset, 1));
                bodyTokens.Add(new SqlToken(SqlTokenKind.Symbol, ")", ")", endTok.Line, 7, endTok.Offset, 1));
                bodyTokens.Add(new SqlToken(SqlTokenKind.Semicolon, ";", ";", endTok.Line, 8, endTok.Offset, 1));
            }

            engine.BuildObject("Trigger", name, targetTable, events.Distinct().ToList(), timing, bodyTokens, ProceduralFlowParserBase.SpanFromTokens(startTok, endTok), true);
            return;
        }

        // Procedure / Function: locate DollarQuoted body ($$ ... $$) or AS/BEGIN ... END
        SqlToken? dollarTok = null;
        while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Eof)
        {
            if (tokens[i].Kind == SqlTokenKind.DollarQuoted)
            {
                dollarTok = tokens[i];
                i++;
                break;
            }
            if (tokens[i].Kind == SqlTokenKind.Semicolon)
            {
                break;
            }
            i++;
        }

        // Consume trailing LANGUAGE plpgsql;
        while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.Semicolon && tokens[i].Kind != SqlTokenKind.Eof) i++;
        var objEndTok = i < tokens.Count ? tokens[i] : (dollarTok ?? tokens[^1]);
        if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Semicolon) i++;
        pos = i;

        List<SqlToken> innerTokens;
        if (dollarTok is not null)
        {
            var tagLen = dollarTok.Text.IndexOf('$', 1) + 1;
            if (tagLen <= 0) tagLen = 2;
            var bodyStartOffset = dollarTok.Offset + tagLen;
            var (nestedTokens, _, _) = tokenizer.TokenizeFull(
                dollarTok.Value,
                baseLine: dollarTok.Line,
                baseColumn: dollarTok.Column + tagLen,
                baseOffset: bodyStartOffset);
            innerTokens = nestedTokens;
        }
        else
        {
            innerTokens = [];
        }

        var isTriggerFn = kind == "Function" && innerTokens.Any(t =>
            t.IsKeyword("NEW") || t.IsKeyword("OLD") || t.IsKeyword("TG_OP"));

        engine.BuildObject(
            kind,
            name,
            null,
            null,
            null,
            innerTokens,
            ProceduralFlowParserBase.SpanFromTokens(startTok, objEndTok),
            inTriggerContext: isTriggerFn);
    }

    internal static string ReadQualifiedName(List<SqlToken> tokens, ref int idx)
    {
        if (idx >= tokens.Count || !tokens[idx].IsIdentOrWord) return "unknown";
        var parts = new List<string> { tokens[idx].Value };
        idx++;
        while (idx + 1 < tokens.Count && tokens[idx].IsSymbol(".") && tokens[idx + 1].IsIdentOrWord)
        {
            parts.Add(tokens[idx + 1].Value);
            idx += 2;
        }
        return string.Join(".", parts);
    }
}
