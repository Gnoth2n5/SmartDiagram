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

    public FlowGraphDocument Parse(string sql) =>
        ProceduralFlowParserBase.ParseWith(Dialect, sql, Options, HandleToken);

    private static bool HandleToken(
        ProceduralFlowParserBase engine,
        ProceduralSqlTokenizer tokenizer,
        List<SqlToken> tokens,
        ref int pos,
        List<SqlToken> pendingAdHoc)
    {
        if (tokens[pos].IsKeyword("CREATE") || tokens[pos].IsKeyword("ALTER"))
        {
            var kind = DetectRoutineKind(tokens, pos);
            if (kind is not null && (tokens[pos].IsKeyword("CREATE") || kind == "View"))
            {
                ProceduralFlowParserBase.FlushAdHoc(engine, pendingAdHoc);
                ParseCreateRoutine(engine, tokens, ref pos, kind);
                return true;
            }
        }
        return false;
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

        if (kind == "View")
        {
            engine.ParseAndBuildView(tokens, ref i, startTok);
            pos = i;
            return;
        }

        var name = ProceduralFlowParserBase.ReadQualifiedName(tokens, ref i);
        string? timing = null;
        string? triggerTable = null;
        var events = new List<string>();

        if (kind == "Trigger")
        {
            ProceduralFlowParserBase.ParseTriggerHeader(
                tokens, ref i, stopAtDeclare: false, allowInsteadOf: false,
                out timing, out triggerTable, out events);
        }
        else
        {
            while (i < tokens.Count && !tokens[i].IsKeyword("BEGIN") && tokens[i].Kind != SqlTokenKind.Eof) i++;
        }

        var bodyTokens = ProceduralFlowParserBase.ExtractBalancedBeginEnd(tokens, ref i);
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
}
