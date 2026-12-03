using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Analysis;
using SmartDiagram.Core.Models;
using ModelTableReference = SmartDiagram.Core.Models.TableReference;

namespace SmartDiagram.Core.Parsing.TSql;

internal sealed class TSqlFlowGraphBuilder
{
    private sealed record FlowExit(string NodeId, FlowEdgeKind EdgeKind, string? Label);

    private sealed record BuildResult(string? EntryId, List<FlowExit> Exits);

    private sealed class LoopContext(string conditionNodeId)
    {
        public string ConditionNodeId { get; } = conditionNodeId;
        public List<FlowExit> BreakExits { get; } = [];
    }

    private readonly string _sql;
    private readonly TSqlCommentMapper _commentMapper;
    private readonly TSqlTableExtractor _tableExtractor = new();
    private readonly ParseOptions _options;

    private readonly List<SqlObjectSummary> _objects = [];
    private readonly List<FlowNode> _nodes = [];
    private readonly List<FlowEdge> _edges = [];
    private readonly List<FlowGroup> _groups = [];
    private readonly HashSet<string> _emittedEdgeKeys = [];

    private int _nodeSeq;
    private int _edgeSeq;
    private int _groupSeq;
    private int _objSeq;
    private int _nextCommentBlockIdx;

    public TSqlFlowGraphBuilder(string sql, TSqlCommentMapper commentMapper, ParseOptions options)
    {
        _sql = sql;
        _commentMapper = commentMapper;
        _options = options;
    }

    public FlowGraphDocument Build(TSqlScript script, IReadOnlyList<DiagnosticItem> diagnostics, long parseTimeMs)
    {
        foreach (var batch in script.Batches)
        {
            BuildBatch(batch);
        }

        // Flush any remaining commented blocks at the end if requested
        if (_options.IncludeCommentedBlocks && _nodes.Count > 0)
        {
            EmitRemainingCommentedBlocksAfterLastNode();
        }

        var tableSummaries = BuildTableSummaries();
        var lineage = DataLineageBuilder.Build(_nodes, _edges, _groups);
        var joinGraph = JoinGraphBuilder.Build(_nodes);
        var totalLines = string.IsNullOrEmpty(_sql) ? 0 : _sql.Count(c => c == '\n') + 1;

        return new FlowGraphDocument(
            Dialect: "tsql",
            Objects: _objects,
            Nodes: _nodes,
            Edges: _edges,
            Groups: _groups,
            Tables: tableSummaries,
            CommentedBlocks: _commentMapper.CommentedBlocks,
            Diagnostics: diagnostics,
            Metrics: new ParseMetrics(
                ParseTimeMs: parseTimeMs,
                TotalLines: totalLines,
                NodeCount: _nodes.Count,
                EdgeCount: _edges.Count,
                GroupCount: _groups.Count,
                TableCount: tableSummaries.Count,
                CommentedBlockCount: _commentMapper.CommentedBlocks.Count
            ),
            Lineage: lineage,
            JoinGraph: joinGraph
        );
    }

    private void BuildBatch(TSqlBatch batch)
    {
        if (batch.Statements.Count == 0)
        {
            return;
        }

        var pendingAdHoc = new List<TSqlStatement>();

        foreach (var stmt in batch.Statements)
        {
            if (IsNoOpStatement(stmt))
            {
                continue;
            }

            if (stmt is ProcedureStatementBody procBody)
            {
                FlushAdHoc(pendingAdHoc);
                BuildProcedure(procBody);
            }
            else if (stmt is TriggerStatementBody trigBody)
            {
                FlushAdHoc(pendingAdHoc);
                BuildTrigger(trigBody);
            }
            else if (stmt is FunctionStatementBody funcBody)
            {
                FlushAdHoc(pendingAdHoc);
                BuildFunction(funcBody);
            }
            else if (stmt is ViewStatementBody viewBody)
            {
                FlushAdHoc(pendingAdHoc);
                BuildView(viewBody);
            }
            else
            {
                pendingAdHoc.Add(stmt);
            }
        }

        FlushAdHoc(pendingAdHoc);
    }

    private void FlushAdHoc(List<TSqlStatement> statements)
    {
        if (statements.Count == 0)
        {
            return;
        }

        var firstSpan = TSqlFragmentHelpers.GetSpan(statements[0], _sql);
        var lastSpan = TSqlFragmentHelpers.GetSpan(statements[^1], _sql);
        var batchSpan = new SourceSpan(
            firstSpan.StartLine,
            firstSpan.StartColumn,
            lastSpan.EndLine,
            lastSpan.EndColumn,
            firstSpan.StartOffset,
            Math.Max(0, (lastSpan.StartOffset + lastSpan.Length) - firstSpan.StartOffset));

        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, "Batch", "SQL Script Batch", null, null, batchSpan));

        var startId = AddTerminalNode(FlowNodeKind.Start, "Start SQL Batch", null, null, firstSpan);
        var endId = NextNodeId();

        var body = BuildStatementList(statements, parentGroupId: null, loopCtx: null, endNodeId: endId, inTriggerContext: false);
        WireExits(new List<FlowExit> { new(startId, FlowEdgeKind.Sequential, null) }, body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        AddEndNodeWithId(endId, "End Batch", null, lastSpan);
        statements.Clear();
    }

    private void BuildProcedure(ProcedureStatementBody proc)
    {
        var name = proc.ProcedureReference?.Name is not null
            ? TSqlFragmentHelpers.FormatSchemaObjectName(proc.ProcedureReference.Name)
            : "Procedure";
        var span = TSqlFragmentHelpers.GetSpan(proc, _sql);

        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, "Procedure", name, null, null, span));

        var startId = AddTerminalNode(FlowNodeKind.Start, $"PROC {name}", "Stored Procedure", null, span);
        var endId = NextNodeId();

        var stmts = proc.StatementList?.Statements ?? (IList<TSqlStatement>)Array.Empty<TSqlStatement>();
        var body = BuildStatementList(stmts, parentGroupId: null, loopCtx: null, endNodeId: endId, inTriggerContext: false);

        WireExits(new List<FlowExit> { new(startId, FlowEdgeKind.Sequential, null) }, body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        AddEndNodeWithId(endId, "End Procedure", null, new SourceSpan(span.EndLine, 1, span.EndLine, 1, span.StartOffset + span.Length, 0));
    }

    private void BuildTrigger(TriggerStatementBody trig)
    {
        var name = trig.Name is not null
            ? TSqlFragmentHelpers.FormatSchemaObjectName(trig.Name)
            : "Trigger";
        var targetTable = trig.TriggerObject?.Name is not null
            ? TSqlFragmentHelpers.FormatSchemaObjectName(trig.TriggerObject.Name)
            : "Unknown Table";

        var actionType = trig.TriggerType switch
        {
            TriggerType.After => "AFTER",
            TriggerType.InsteadOf => "INSTEAD OF",
            TriggerType.For => "FOR",
            _ => "AFTER"
        };

        var events = trig.TriggerActions?
            .Select(a => a.TriggerActionType.ToString().ToUpperInvariant())
            .Distinct()
            .ToList() ?? [];

        var subtitle = $"{actionType} {string.Join(", ", events)} ON {targetTable}";
        var span = TSqlFragmentHelpers.GetSpan(trig, _sql);

        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, "Trigger", name, targetTable, events, span));

        var triggerNodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: triggerNodeId,
            Kind: FlowNodeKind.TriggerEntry,
            Label: $"TRIGGER {name}",
            Subtitle: subtitle,
            ParentGroupId: null,
            TargetTable: null,
            Tables: Array.Empty<ModelTableReference>(),
            SqlSnippet: TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(trig, _sql), 200),
            LeadingComment: _commentMapper.ClaimLeadingComment(span.StartLine),
            Details: new NodeDetails(null, Array.Empty<string>(), null, null, false, targetTable, events),
            Span: span,
            IsNoise: false
        ));

        var endId = NextNodeId();
        var stmts = trig.StatementList?.Statements ?? (IList<TSqlStatement>)Array.Empty<TSqlStatement>();
        var body = BuildStatementList(stmts, parentGroupId: null, loopCtx: null, endNodeId: endId, inTriggerContext: true);

        WireExits(new List<FlowExit> { new(triggerNodeId, FlowEdgeKind.Sequential, null) }, body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        AddEndNodeWithId(endId, "End Trigger", null, new SourceSpan(span.EndLine, 1, span.EndLine, 1, span.StartOffset + span.Length, 0));
    }

    private void BuildFunction(FunctionStatementBody func)
    {
        var name = func.Name is not null
            ? TSqlFragmentHelpers.FormatSchemaObjectName(func.Name)
            : "Function";
        var span = TSqlFragmentHelpers.GetSpan(func, _sql);

        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, "Function", name, null, null, span));

        var startId = AddTerminalNode(FlowNodeKind.Start, $"FN {name}", "SQL Function", null, span);
        var endId = NextNodeId();

        var stmts = func.StatementList?.Statements ?? (IList<TSqlStatement>)Array.Empty<TSqlStatement>();
        var body = BuildStatementList(stmts, parentGroupId: null, loopCtx: null, endNodeId: endId, inTriggerContext: false);

        WireExits(new List<FlowExit> { new(startId, FlowEdgeKind.Sequential, null) }, body.EntryId ?? endId);
        if (body.EntryId is not null)
        {
            WireExits(body.Exits, endId);
        }

        AddEndNodeWithId(endId, "End Function", null, new SourceSpan(span.EndLine, 1, span.EndLine, 1, span.StartOffset + span.Length, 0));
    }

    private void BuildView(ViewStatementBody view)
    {
        var schemaObj = view.SchemaObjectName;
        var viewFullName = schemaObj is not null
            ? TSqlFragmentHelpers.FormatSchemaObjectName(schemaObj)
            : "View";
        var viewTableName = schemaObj?.BaseIdentifier?.Value ?? viewFullName;
        var span = TSqlFragmentHelpers.GetSpan(view, _sql);

        var objId = NextObjectId();
        _objects.Add(new SqlObjectSummary(objId, "View", viewFullName, null, null, span));

        var viewTargetRef = new ModelTableReference(
            Server: schemaObj?.ServerIdentifier?.Value,
            Database: schemaObj?.DatabaseIdentifier?.Value,
            Schema: schemaObj?.SchemaIdentifier?.Value,
            TableName: viewTableName,
            FullName: viewFullName,
            Alias: null,
            Operation: TableOperation.Read,
            IsTempTable: false,
            IsCte: false,
            IsVirtualTriggerTable: false,
            IsFilterOnly: false,
            IsView: true);

        var startId = AddTerminalNode(FlowNodeKind.Start, $"VIEW {viewFullName}", "SQL View", null, span);
        var endId = NextNodeId();
        var viewHeaderCols = view.Columns?.Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();

        var cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ctes = view.SelectStatement?.WithCtesAndXmlNamespaces?.CommonTableExpressions;
        if (ctes is not null)
        {
            foreach (var cte in ctes)
            {
                if (!string.IsNullOrWhiteSpace(cte.ExpressionName?.Value))
                {
                    cteNames.Add(cte.ExpressionName.Value);
                }
            }
        }

        var cteNodeIdByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unconsumedCteIds = new HashSet<string>(StringComparer.Ordinal);
        var allCteNodeIds = new List<string>();

        if (ctes is not null)
        {
            foreach (var cte in ctes)
            {
                var cteName = cte.ExpressionName?.Value ?? "CTE";
                var cteSpan = TSqlFragmentHelpers.GetSpan(cte, _sql);
                var ext = cte.QueryExpression is not null
                    ? _tableExtractor.Extract(cte.QueryExpression, _sql, inTriggerContext: false, externalCteNames: cteNames)
                    : new TSqlTableExtractor.ExtractionResult(null, Array.Empty<ModelTableReference>(), Array.Empty<string>(), null, Array.Empty<ExtractedJoinRelation>());

                var tables = new List<ModelTableReference> { viewTargetRef };
                tables.AddRange(ext.Tables);

                var readTargets = ext.Tables
                    .Where(t => !t.IsCte && !string.Equals(t.FullName, viewFullName, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.TableName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .ToList();

                var cteNodeId = NextNodeId();
                _nodes.Add(new FlowNode(
                    Id: cteNodeId,
                    Kind: FlowNodeKind.Select,
                    Label: $"CTE {cteName}",
                    Subtitle: readTargets.Count > 0 ? $"← {string.Join(", ", readTargets)}" : "Common Table Expression",
                    ParentGroupId: null,
                    TargetTable: viewTargetRef,
                    Tables: tables,
                    SqlSnippet: TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(cte, _sql), 220),
                    LeadingComment: _commentMapper.ClaimLeadingComment(cteSpan.StartLine),
                    Details: new NodeDetails(null, ext.Joins, ext.WhereSummary, null, false, null, null, ext.JoinRelations, ext.SelectedColumns),
                    Span: cteSpan,
                    IsNoise: false));

                var parentCtes = ext.Tables
                    .Where(t => t.IsCte && cteNodeIdByName.ContainsKey(t.TableName))
                    .Select(t => cteNodeIdByName[t.TableName])
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (parentCtes.Count > 0)
                {
                    foreach (var pId in parentCtes)
                    {
                        AddEdge(pId, cteNodeId, FlowEdgeKind.Sequential, null);
                        unconsumedCteIds.Remove(pId);
                    }
                }
                else
                {
                    AddEdge(startId, cteNodeId, FlowEdgeKind.Sequential, null);
                }

                cteNodeIdByName[cteName] = cteNodeId;
                unconsumedCteIds.Add(cteNodeId);
                allCteNodeIds.Add(cteNodeId);
            }
        }

        var branches = new List<(QuerySpecification Spec, string? SetOpLabel)>();
        FlattenViewQueryBranches(view.SelectStatement?.QueryExpression, null, branches);

        if (branches.Count == 0)
        {
            if (allCteNodeIds.Count > 0)
            {
                foreach (var leafCte in allCteNodeIds.Where(unconsumedCteIds.Contains))
                {
                    AddEdge(leafCte, endId, FlowEdgeKind.Sequential, null);
                }
            }
            else
            {
                AddEdge(startId, endId, FlowEdgeKind.Sequential, null);
            }
        }
        else
        {
            var isMultiBranch = branches.Count > 1;
            for (var idx = 0; idx < branches.Count; idx++)
            {
                var (spec, setOpLabel) = branches[idx];
                var branchSpan = TSqlFragmentHelpers.GetSpan(spec, _sql);
                var ext = _tableExtractor.Extract(spec, _sql, inTriggerContext: false, externalCteNames: cteNames);

                var tables = new List<ModelTableReference> { viewTargetRef };
                tables.AddRange(ext.Tables);

                var srcPreview = ext.Tables
                    .Where(t => !string.Equals(t.FullName, viewFullName, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.TableName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .ToList();

                var branchLabel = isMultiBranch
                    ? $"Branch {idx + 1} → {viewTableName}"
                    : $"SELECT → {viewTableName}";

                var subtitleParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(setOpLabel)) subtitleParts.Add(setOpLabel);
                if (srcPreview.Count > 0) subtitleParts.Add($"← {string.Join(", ", srcPreview)}");
                var subtitle = subtitleParts.Count > 0 ? string.Join(" · ", subtitleParts) : "View Query";

                var branchProjections = ext.SelectedColumns;
                if (idx == 0 && viewHeaderCols is { Count: > 0 } && branchProjections is { Count: > 0 })
                {
                    branchProjections = branchProjections
                        .Select((c, ci) => ci < viewHeaderCols.Count ? c with { OutputName = viewHeaderCols[ci] } : c)
                        .ToList();
                }

                var branchNodeId = NextNodeId();
                _nodes.Add(new FlowNode(
                    Id: branchNodeId,
                    Kind: FlowNodeKind.Select,
                    Label: branchLabel,
                    Subtitle: subtitle,
                    ParentGroupId: null,
                    TargetTable: viewTargetRef,
                    Tables: tables,
                    SqlSnippet: TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(spec, _sql), 220),
                    LeadingComment: _commentMapper.ClaimLeadingComment(branchSpan.StartLine),
                    Details: new NodeDetails(null, ext.Joins, ext.WhereSummary, null, false, null, null, ext.JoinRelations, branchProjections),
                    Span: branchSpan,
                    IsNoise: false));

                var parentCtes = ext.Tables
                    .Where(t => t.IsCte && cteNodeIdByName.ContainsKey(t.TableName))
                    .Select(t => cteNodeIdByName[t.TableName])
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (parentCtes.Count > 0)
                {
                    foreach (var pId in parentCtes)
                    {
                        AddEdge(pId, branchNodeId, FlowEdgeKind.Sequential, null);
                        unconsumedCteIds.Remove(pId);
                    }
                }
                else if (branches.Count == 1 && allCteNodeIds.Count > 0)
                {
                    foreach (var leafCte in allCteNodeIds.Where(unconsumedCteIds.Contains).ToList())
                    {
                        AddEdge(leafCte, branchNodeId, FlowEdgeKind.Sequential, null);
                        unconsumedCteIds.Remove(leafCte);
                    }
                }
                else
                {
                    AddEdge(startId, branchNodeId, FlowEdgeKind.Sequential, null);
                }

                AddEdge(branchNodeId, endId, FlowEdgeKind.Sequential, isMultiBranch ? setOpLabel : null);
            }
        }

        AddEndNodeWithId(endId, "End View", null, new SourceSpan(span.EndLine, 1, span.EndLine, 1, span.StartOffset + span.Length, 0));
    }

    private static void FlattenViewQueryBranches(
        QueryExpression? expr,
        string? inheritedOp,
        List<(QuerySpecification Spec, string? SetOpLabel)> output)
    {
        switch (expr)
        {
            case QuerySpecification qs:
                output.Add((qs, inheritedOp));
                break;

            case BinaryQueryExpression bq:
                var opLabel = bq.BinaryQueryExpressionType switch
                {
                    BinaryQueryExpressionType.Union => bq.All ? "UNION ALL" : "UNION",
                    BinaryQueryExpressionType.Except => "EXCEPT",
                    BinaryQueryExpressionType.Intersect => "INTERSECT",
                    _ => "UNION"
                };
                FlattenViewQueryBranches(bq.FirstQueryExpression, inheritedOp, output);
                FlattenViewQueryBranches(bq.SecondQueryExpression, opLabel, output);
                break;

            case QueryParenthesisExpression qp:
                FlattenViewQueryBranches(qp.QueryExpression, inheritedOp, output);
                break;
        }
    }

    private BuildResult BuildStatementList(
        IList<TSqlStatement> statements,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        string? firstEntry = null;
        var currentExits = new List<FlowExit>();

        foreach (var rawStmt in FlattenBeginEnd(statements))
        {
            var span = TSqlFragmentHelpers.GetSpan(rawStmt, _sql);

            // Interleave any commented-out SQL blocks sitting right before this statement
            if (_options.IncludeCommentedBlocks)
            {
                var commentedRes = EmitCommentedBlocksBefore(span.StartLine, parentGroupId);
                foreach (var cNodeId in commentedRes)
                {
                    firstEntry ??= cNodeId;
                    WireExits(currentExits, cNodeId);
                    currentExits = [new FlowExit(cNodeId, FlowEdgeKind.Sequential, null)];
                }
            }

            var step = BuildSingleStatement(rawStmt, parentGroupId, loopCtx, endNodeId, inTriggerContext);
            if (step.EntryId is null)
            {
                continue;
            }

            firstEntry ??= step.EntryId;
            WireExits(currentExits, step.EntryId);
            currentExits = step.Exits;

            // If a statement completely terminates normal flow (e.g. RETURN/THROW/BREAK/CONTINUE),
            // stop wiring subsequent dead statements in the same block sequentially
            if (currentExits.Count == 0)
            {
                break;
            }
        }

        return new BuildResult(firstEntry, currentExits);
    }

    private IEnumerable<TSqlStatement> FlattenBeginEnd(IList<TSqlStatement> statements)
    {
        foreach (var stmt in statements)
        {
            if (IsNoOpStatement(stmt))
            {
                continue;
            }

            if (stmt is BeginEndBlockStatement block && block.StatementList is not null)
            {
                foreach (var inner in FlattenBeginEnd(block.StatementList.Statements))
                {
                    yield return inner;
                }
            }
            else
            {
                yield return stmt;
            }
        }
    }

    private bool IsNoOpStatement(TSqlStatement stmt)
    {
        var snippet = TSqlFragmentHelpers.GetSnippet(stmt, _sql);
        return string.IsNullOrWhiteSpace(snippet) || snippet == ";";
    }

    private BuildResult BuildSingleStatement(
        TSqlStatement stmt,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        return stmt switch
        {
            BeginEndBlockStatement block => BuildStatementList(
                block.StatementList?.Statements ?? (IList<TSqlStatement>)Array.Empty<TSqlStatement>(),
                parentGroupId,
                loopCtx,
                endNodeId,
                inTriggerContext),
            IfStatement ifStmt => BuildIfStatement(ifStmt, parentGroupId, loopCtx, endNodeId, inTriggerContext),
            WhileStatement whileStmt => BuildWhileStatement(whileStmt, parentGroupId, endNodeId, inTriggerContext),
            TryCatchStatement tryCatch => BuildTryCatchStatement(tryCatch, parentGroupId, loopCtx, endNodeId, inTriggerContext),
            BreakStatement brk => BuildBreakStatement(brk, parentGroupId, loopCtx),
            ContinueStatement cont => BuildContinueStatement(cont, parentGroupId, loopCtx),
            ReturnStatement ret => BuildTerminatingStatement(ret, FlowNodeKind.Return, "RETURN", parentGroupId, endNodeId, inTriggerContext),
            ThrowStatement thr => BuildTerminatingStatement(thr, FlowNodeKind.Throw, "THROW", parentGroupId, endNodeId, inTriggerContext),
            _ => BuildLeafStatement(stmt, parentGroupId, inTriggerContext)
        };
    }

    private BuildResult BuildIfStatement(
        IfStatement ifStmt,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        var span = TSqlFragmentHelpers.GetSpan(ifStmt, _sql);
        var condText = TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(ifStmt.Predicate, _sql), 110);
        var leadingComment = _commentMapper.ClaimLeadingComment(span.StartLine);
        var extraction = _tableExtractor.Extract(ifStmt.Predicate, _sql, inTriggerContext);

        var condNodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: condNodeId,
            Kind: FlowNodeKind.IfCondition,
            Label: $"IF {condText}",
            Subtitle: null,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: extraction.Tables,
            SqlSnippet: $"IF {TSqlFragmentHelpers.GetSnippet(ifStmt.Predicate, _sql)}",
            LeadingComment: leadingComment,
            Details: new NodeDetails(condText, extraction.Joins, null, null, false, null, null),
            Span: span,
            IsNoise: false
        ));

        var exits = new List<FlowExit>();

        // THEN branch
        var thenStmts = UnwrapBlock(ifStmt.ThenStatement);
        var wrapThenInGroup = ShouldWrapInGroup(ifStmt.ThenStatement, thenStmts);
        string? thenGroupId = parentGroupId;

        if (wrapThenInGroup)
        {
            var thenSpan = TSqlFragmentHelpers.GetSpan(ifStmt.ThenStatement, _sql);
            thenGroupId = AddGroup(
                FlowGroupKind.IfTrue,
                $"IF True: {TSqlFragmentHelpers.CollapseAndTruncate(condText, 55)}",
                null,
                parentGroupId,
                thenSpan,
                CountActiveStatements(thenStmts));
        }

        var thenResult = BuildStatementList(thenStmts, thenGroupId, loopCtx, endNodeId, inTriggerContext);
        if (thenResult.EntryId is not null)
        {
            AddEdge(condNodeId, thenResult.EntryId, FlowEdgeKind.TrueBranch, "True");
            exits.AddRange(thenResult.Exits);
        }
        else
        {
            exits.Add(new FlowExit(condNodeId, FlowEdgeKind.TrueBranch, "True"));
        }

        // ELSE branch
        if (ifStmt.ElseStatement is not null)
        {
            if (ifStmt.ElseStatement is IfStatement elseIf)
            {
                var elseIfResult = BuildIfStatement(elseIf, parentGroupId, loopCtx, endNodeId, inTriggerContext);
                if (elseIfResult.EntryId is not null)
                {
                    AddEdge(condNodeId, elseIfResult.EntryId, FlowEdgeKind.FalseBranch, "False");
                    exits.AddRange(elseIfResult.Exits);
                }
            }
            else
            {
                var elseStmts = UnwrapBlock(ifStmt.ElseStatement);
                var wrapElseInGroup = ShouldWrapInGroup(ifStmt.ElseStatement, elseStmts);
                string? elseGroupId = parentGroupId;

                if (wrapElseInGroup)
                {
                    var elseSpan = TSqlFragmentHelpers.GetSpan(ifStmt.ElseStatement, _sql);
                    elseGroupId = AddGroup(
                        FlowGroupKind.IfFalse,
                        $"ELSE: {TSqlFragmentHelpers.CollapseAndTruncate(condText, 55)}",
                        null,
                        parentGroupId,
                        elseSpan,
                        CountActiveStatements(elseStmts));
                }

                var elseResult = BuildStatementList(elseStmts, elseGroupId, loopCtx, endNodeId, inTriggerContext);
                if (elseResult.EntryId is not null)
                {
                    AddEdge(condNodeId, elseResult.EntryId, FlowEdgeKind.FalseBranch, "False");
                    exits.AddRange(elseResult.Exits);
                }
                else
                {
                    exits.Add(new FlowExit(condNodeId, FlowEdgeKind.FalseBranch, "False"));
                }
            }
        }
        else
        {
            exits.Add(new FlowExit(condNodeId, FlowEdgeKind.FalseBranch, "False"));
        }

        return new BuildResult(condNodeId, exits);
    }

    private BuildResult BuildWhileStatement(
        WhileStatement whileStmt,
        string? parentGroupId,
        string endNodeId,
        bool inTriggerContext)
    {
        var span = TSqlFragmentHelpers.GetSpan(whileStmt, _sql);
        var condText = TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(whileStmt.Predicate, _sql), 110);
        var leadingComment = _commentMapper.ClaimLeadingComment(span.StartLine);
        var extraction = _tableExtractor.Extract(whileStmt.Predicate, _sql, inTriggerContext);

        var bodyStmts = UnwrapBlock(whileStmt.Statement);
        var loopGroupId = AddGroup(
            FlowGroupKind.WhileLoop,
            $"WHILE {TSqlFragmentHelpers.CollapseAndTruncate(condText, 60)}",
            null,
            parentGroupId,
            span,
            CountActiveStatements(bodyStmts));

        var condNodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: condNodeId,
            Kind: FlowNodeKind.WhileCondition,
            Label: $"WHILE {condText}",
            Subtitle: null,
            ParentGroupId: loopGroupId,
            TargetTable: null,
            Tables: extraction.Tables,
            SqlSnippet: $"WHILE {TSqlFragmentHelpers.GetSnippet(whileStmt.Predicate, _sql)}",
            LeadingComment: leadingComment,
            Details: new NodeDetails(condText, extraction.Joins, null, null, false, null, null),
            Span: span,
            IsNoise: false
        ));

        var loopCtx = new LoopContext(condNodeId);
        var bodyResult = BuildStatementList(bodyStmts, loopGroupId, loopCtx, endNodeId, inTriggerContext);

        if (bodyResult.EntryId is not null)
        {
            AddEdge(condNodeId, bodyResult.EntryId, FlowEdgeKind.TrueBranch, "Loop");
            foreach (var bodyExit in bodyResult.Exits)
            {
                AddEdge(bodyExit.NodeId, condNodeId, FlowEdgeKind.LoopBack, "Next");
            }
        }

        var exits = new List<FlowExit> { new(condNodeId, FlowEdgeKind.FalseBranch, "Done") };
        exits.AddRange(loopCtx.BreakExits);

        return new BuildResult(condNodeId, exits);
    }

    private BuildResult BuildTryCatchStatement(
        TryCatchStatement tryCatch,
        string? parentGroupId,
        LoopContext? loopCtx,
        string endNodeId,
        bool inTriggerContext)
    {
        var trySpan = TSqlFragmentHelpers.GetSpan(tryCatch.TryStatements, _sql);
        var catchSpan = TSqlFragmentHelpers.GetSpan(tryCatch.CatchStatements, _sql);

        var tryGroupId = AddGroup(
            FlowGroupKind.TryBlock,
            "BEGIN TRY",
            null,
            parentGroupId,
            trySpan,
            CountActiveStatements(tryCatch.TryStatements.Statements));

        var catchGroupId = AddGroup(
            FlowGroupKind.CatchBlock,
            "BEGIN CATCH",
            null,
            parentGroupId,
            catchSpan,
            CountActiveStatements(tryCatch.CatchStatements.Statements));

        var tryResult = BuildStatementList(tryCatch.TryStatements.Statements, tryGroupId, loopCtx, endNodeId, inTriggerContext);
        var catchResult = BuildStatementList(tryCatch.CatchStatements.Statements, catchGroupId, loopCtx, endNodeId, inTriggerContext);

        if (tryResult.EntryId is not null && catchResult.EntryId is not null)
        {
            AddEdge(tryResult.EntryId, catchResult.EntryId, FlowEdgeKind.CatchBranch, "On Error");
        }

        var exits = new List<FlowExit>();
        exits.AddRange(tryResult.Exits);
        exits.AddRange(catchResult.Exits);

        return new BuildResult(tryResult.EntryId ?? catchResult.EntryId, exits);
    }

    private BuildResult BuildBreakStatement(BreakStatement brk, string? parentGroupId, LoopContext? loopCtx)
    {
        var span = TSqlFragmentHelpers.GetSpan(brk, _sql);
        var nodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: FlowNodeKind.Other,
            Label: "BREAK",
            Subtitle: "Exit WHILE loop",
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<ModelTableReference>(),
            SqlSnippet: "BREAK",
            LeadingComment: _commentMapper.ClaimLeadingComment(span.StartLine),
            Details: null,
            Span: span,
            IsNoise: false
        ));

        loopCtx?.BreakExits.Add(new FlowExit(nodeId, FlowEdgeKind.BreakExit, "Break"));
        return new BuildResult(nodeId, []);
    }

    private BuildResult BuildContinueStatement(ContinueStatement cont, string? parentGroupId, LoopContext? loopCtx)
    {
        var span = TSqlFragmentHelpers.GetSpan(cont, _sql);
        var nodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: FlowNodeKind.Other,
            Label: "CONTINUE",
            Subtitle: "Next loop iteration",
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<ModelTableReference>(),
            SqlSnippet: "CONTINUE",
            LeadingComment: _commentMapper.ClaimLeadingComment(span.StartLine),
            Details: null,
            Span: span,
            IsNoise: false
        ));

        if (loopCtx is not null)
        {
            AddEdge(nodeId, loopCtx.ConditionNodeId, FlowEdgeKind.LoopBack, "Continue");
        }

        return new BuildResult(nodeId, []);
    }

    private BuildResult BuildTerminatingStatement(
        TSqlStatement stmt,
        FlowNodeKind kind,
        string label,
        string? parentGroupId,
        string endNodeId,
        bool inTriggerContext)
    {
        var span = TSqlFragmentHelpers.GetSpan(stmt, _sql);
        var snippet = TSqlFragmentHelpers.GetSnippet(stmt, _sql);
        var extraction = _tableExtractor.Extract(stmt, _sql, inTriggerContext);

        var nodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: kind,
            Label: label,
            Subtitle: TSqlFragmentHelpers.CollapseAndTruncate(snippet, 70),
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: extraction.Tables,
            SqlSnippet: snippet,
            LeadingComment: _commentMapper.ClaimLeadingComment(span.StartLine),
            Details: null,
            Span: span,
            IsNoise: false
        ));

        AddEdge(nodeId, endNodeId, FlowEdgeKind.ReturnExit, kind == FlowNodeKind.Throw ? "Throw" : "Return");
        return new BuildResult(nodeId, []);
    }

    private BuildResult BuildLeafStatement(TSqlStatement stmt, string? parentGroupId, bool inTriggerContext)
    {
        var span = TSqlFragmentHelpers.GetSpan(stmt, _sql);
        var snippet = TSqlFragmentHelpers.GetSnippet(stmt, _sql);
        var leadingComment = _commentMapper.ClaimLeadingComment(span.StartLine);
        var extraction = _tableExtractor.Extract(stmt, _sql, inTriggerContext);

        var (kind, label, subtitle, execTarget, isDynamicSql, isNoise) = ClassifyStatement(stmt, snippet, extraction);

        var nodeId = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: kind,
            Label: label,
            Subtitle: subtitle,
            ParentGroupId: parentGroupId,
            TargetTable: extraction.TargetTable,
            Tables: extraction.Tables,
            SqlSnippet: snippet,
            LeadingComment: leadingComment,
            Details: new NodeDetails(
                ConditionSummary: null,
                Joins: extraction.Joins,
                WhereSummary: extraction.WhereSummary,
                ExecTarget: execTarget,
                IsDynamicSql: isDynamicSql,
                TriggerTable: null,
                TriggerEvents: null,
                JoinRelations: extraction.JoinRelations,
                SelectedColumns: extraction.SelectedColumns),
            Span: span,
            IsNoise: isNoise
        ));

        return new BuildResult(nodeId, [new FlowExit(nodeId, FlowEdgeKind.Sequential, null)]);
    }

    private static (FlowNodeKind Kind, string Label, string? Subtitle, string? ExecTarget, bool IsDynamicSql, bool IsNoise) ClassifyStatement(
        TSqlStatement stmt,
        string snippet,
        TSqlTableExtractor.ExtractionResult extraction)
    {
        switch (stmt)
        {
            case InsertStatement:
                return (FlowNodeKind.Insert,
                    extraction.TargetTable?.TableName ?? "INSERT",
                    BuildSourceSummary(extraction),
                    null, false, false);

            case UpdateStatement:
                return (FlowNodeKind.Update,
                    extraction.TargetTable?.TableName ?? "UPDATE",
                    BuildSourceSummary(extraction),
                    null, false, false);

            case DeleteStatement:
                return (FlowNodeKind.Delete,
                    extraction.TargetTable?.TableName ?? "DELETE",
                    BuildSourceSummary(extraction),
                    null, false, false);

            case MergeStatement:
                return (FlowNodeKind.Merge,
                    extraction.TargetTable?.TableName ?? "MERGE",
                    BuildSourceSummary(extraction),
                    null, false, false);

            case SelectStatement sel:
                if (sel.Into is not null && extraction.TargetTable is not null)
                {
                    return (FlowNodeKind.Insert,
                        extraction.TargetTable.TableName,
                        "SELECT ... INTO",
                        null, false, false);
                }

                var selectTarget = extraction.Tables.FirstOrDefault()?.TableName ?? "SELECT";
                return (FlowNodeKind.Select,
                    selectTarget,
                    TSqlFragmentHelpers.CollapseAndTruncate(snippet, 75),
                    null, false, false);

            case ExecuteStatement exec:
                var (execName, isDyn) = ExtractExecInfo(exec);
                return (FlowNodeKind.Exec,
                    execName ?? "EXEC",
                    isDyn ? "Dynamic SQL execution" : "Stored Procedure call",
                    execName, isDyn, false);

            case PrintStatement:
                return (FlowNodeKind.Print,
                    "PRINT",
                    TSqlFragmentHelpers.CollapseAndTruncate(snippet, 75),
                    null, false, true);

            case SetVariableStatement setVar:
                var varName = setVar.Variable?.Name ?? "Variable";
                return (FlowNodeKind.Set,
                    $"SET {varName}",
                    TSqlFragmentHelpers.CollapseAndTruncate(snippet, 75),
                    null, false, true);

            case WaitForStatement:
                return (FlowNodeKind.Waitfor,
                    "WAITFOR",
                    TSqlFragmentHelpers.CollapseAndTruncate(snippet, 75),
                    null, false, true);

            case DeclareVariableStatement decl:
                var declNames = string.Join(", ", decl.Declarations.Select(d => d.VariableName.Value).Take(3));
                var extra = decl.Declarations.Count > 3 ? $" (+{decl.Declarations.Count - 3})" : string.Empty;
                return (FlowNodeKind.Declare,
                    $"DECLARE {declNames}{extra}",
                    $"{decl.Declarations.Count} variable(s)",
                    null, false, true);

            case DeclareTableVariableStatement declTbl:
                return (FlowNodeKind.Declare,
                    $"DECLARE {declTbl.Body?.VariableName?.Value ?? "@table"}",
                    "Table variable",
                    null, false, true);

            case BeginTransactionStatement:
                return (FlowNodeKind.Transaction, "BEGIN TRANSACTION", null, null, false, false);
            case CommitTransactionStatement:
                return (FlowNodeKind.Transaction, "COMMIT TRANSACTION", null, null, false, false);
            case RollbackTransactionStatement:
                return (FlowNodeKind.Transaction, "ROLLBACK TRANSACTION", null, null, false, false);

            case RaiseErrorStatement:
                return (FlowNodeKind.Throw, "RAISERROR", TSqlFragmentHelpers.CollapseAndTruncate(snippet, 75), null, false, false);

            case DeclareCursorStatement cur:
                return (FlowNodeKind.Cursor, $"DECLARE CURSOR {cur.Name?.Value}", null, null, false, false);
            case OpenCursorStatement openCur:
                return (FlowNodeKind.Cursor, $"OPEN {openCur.Cursor?.Name?.Value}", null, null, false, false);
            case FetchCursorStatement fetchCur:
                return (FlowNodeKind.Cursor, $"FETCH {fetchCur.Cursor?.Name?.Value}", null, null, false, false);
            case CloseCursorStatement closeCur:
                return (FlowNodeKind.Cursor, $"CLOSE {closeCur.Cursor?.Name?.Value}", null, null, false, false);
            case DeallocateCursorStatement deallocCur:
                return (FlowNodeKind.Cursor, $"DEALLOCATE {deallocCur.Cursor?.Name?.Value}", null, null, false, false);

            case CreateTableStatement:
            case AlterTableStatement:
            case DropTableStatement:
            case TruncateTableStatement:
                return (FlowNodeKind.Ddl,
                    TSqlFragmentHelpers.CollapseAndTruncate(snippet, 55),
                    "DDL Operation",
                    null, false, false);

            default:
                return (FlowNodeKind.Other,
                    stmt.GetType().Name.Replace("Statement", string.Empty),
                    TSqlFragmentHelpers.CollapseAndTruncate(snippet, 75),
                    null, false, false);
        }
    }

    private static (string? ExecName, bool IsDynamic) ExtractExecInfo(ExecuteStatement exec)
    {
        if (exec.ExecuteSpecification?.ExecutableEntity is ExecutableProcedureReference procRef)
        {
            var procName = procRef.ProcedureReference?.ProcedureReference?.Name is { } name
                ? TSqlFragmentHelpers.FormatSchemaObjectName(name)
                : null;
            var isDyn = string.Equals(procName, "sp_executesql", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(procName, "dbo.sp_executesql", StringComparison.OrdinalIgnoreCase);
            return (procName, isDyn);
        }

        if (exec.ExecuteSpecification?.ExecutableEntity is ExecutableStringList)
        {
            return ("EXEC(@sql)", true);
        }

        return (null, false);
    }

    private static string? BuildSourceSummary(TSqlTableExtractor.ExtractionResult extraction)
    {
        var sources = extraction.Tables
            .Where(t => t.Operation == TableOperation.Read)
            .Select(t => t.TableName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();

        if (sources.Count > 0)
        {
            return $"← {string.Join(", ", sources)}";
        }

        return extraction.WhereSummary is not null
            ? $"WHERE {TSqlFragmentHelpers.CollapseAndTruncate(extraction.WhereSummary, 55)}"
            : null;
    }

    private List<string> EmitCommentedBlocksBefore(int lineNumber, string? parentGroupId)
    {
        var emitted = new List<string>();
        var blocks = _commentMapper.CommentedBlocks;
        while (_nextCommentBlockIdx < blocks.Count && blocks[_nextCommentBlockIdx].Span.EndLine < lineNumber)
        {
            var block = blocks[_nextCommentBlockIdx++];
            emitted.Add(AddCommentedBlockNode(block, parentGroupId));
        }

        return emitted;
    }

    private void EmitRemainingCommentedBlocksAfterLastNode()
    {
        var blocks = _commentMapper.CommentedBlocks;
        while (_nextCommentBlockIdx < blocks.Count)
        {
            AddCommentedBlockNode(blocks[_nextCommentBlockIdx++], parentGroupId: null);
        }
    }

    private string AddCommentedBlockNode(CommentedBlockInfo block, string? parentGroupId)
    {
        var nodeId = NextNodeId();
        var snippet = block.Span.StartOffset >= 0 && block.Span.StartOffset + block.Span.Length <= _sql.Length
            ? _sql.Substring(block.Span.StartOffset, block.Span.Length)
            : block.Preview;

        _nodes.Add(new FlowNode(
            Id: nodeId,
            Kind: FlowNodeKind.CommentedBlock,
            Label: $"Commented Block ({block.LineCount} lines)",
            Subtitle: TSqlFragmentHelpers.CollapseAndTruncate(block.Preview, 70),
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<ModelTableReference>(),
            SqlSnippet: snippet,
            LeadingComment: null,
            Details: null,
            Span: block.Span,
            IsNoise: true
        ));

        return nodeId;
    }

    private static IList<TSqlStatement> UnwrapBlock(TSqlStatement stmt)
    {
        if (stmt is BeginEndBlockStatement block && block.StatementList is not null)
        {
            return block.StatementList.Statements;
        }

        return [stmt];
    }

    private bool ShouldWrapInGroup(TSqlStatement rawStmt, IList<TSqlStatement> unwrapped)
    {
        if (rawStmt is BeginEndBlockStatement)
        {
            return CountActiveStatements(unwrapped) >= 1;
        }

        return unwrapped.Any(s => s is IfStatement or WhileStatement or TryCatchStatement);
    }

    private int CountActiveStatements(IList<TSqlStatement> statements)
    {
        return FlattenBeginEnd(statements).Count();
    }

    private string AddTerminalNode(FlowNodeKind kind, string label, string? subtitle, string? parentGroupId, SourceSpan span)
    {
        var id = NextNodeId();
        _nodes.Add(new FlowNode(
            Id: id,
            Kind: kind,
            Label: label,
            Subtitle: subtitle,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<ModelTableReference>(),
            SqlSnippet: label,
            LeadingComment: null,
            Details: null,
            Span: span,
            IsNoise: false
        ));
        return id;
    }

    private void AddEndNodeWithId(string id, string label, string? parentGroupId, SourceSpan span)
    {
        _nodes.Add(new FlowNode(
            Id: id,
            Kind: FlowNodeKind.End,
            Label: label,
            Subtitle: null,
            ParentGroupId: parentGroupId,
            TargetTable: null,
            Tables: Array.Empty<ModelTableReference>(),
            SqlSnippet: "END",
            LeadingComment: null,
            Details: null,
            Span: span,
            IsNoise: false
        ));
    }

    private string AddGroup(
        FlowGroupKind kind,
        string title,
        string? subtitle,
        string? parentGroupId,
        SourceSpan span,
        int statementCount)
    {
        var id = $"grp_{++_groupSeq}";
        _groups.Add(new FlowGroup(id, kind, title, subtitle, parentGroupId, span, statementCount));
        return id;
    }

    private void WireExits(List<FlowExit> exits, string targetNodeId)
    {
        foreach (var exit in exits)
        {
            AddEdge(exit.NodeId, targetNodeId, exit.EdgeKind, exit.Label);
        }
    }

    private void AddEdge(string source, string target, FlowEdgeKind kind, string? label)
    {
        if (string.Equals(source, target, StringComparison.Ordinal) && kind != FlowEdgeKind.LoopBack)
        {
            return;
        }

        var key = $"{source}->{target}:{kind}:{label}";
        if (!_emittedEdgeKeys.Add(key))
        {
            return;
        }

        _edges.Add(new FlowEdge($"e_{++_edgeSeq}", source, target, kind, label));
    }

    private IReadOnlyList<TableSummary> BuildTableSummaries()
    {
        var groups = new Dictionary<string, (ModelTableReference Sample, HashSet<TableOperation> Ops, int Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in _nodes)
        {
            foreach (var tbl in node.Tables)
            {
                if (tbl.IsCte)
                {
                    continue;
                }

                if (!groups.TryGetValue(tbl.FullName, out var entry))
                {
                    entry = (tbl, [], 0);
                }

                entry.Ops.Add(tbl.Operation);
                entry.Count++;
                groups[tbl.FullName] = entry;
            }
        }

        return groups.Values
            .Select(g => new TableSummary(
                g.Sample.FullName,
                g.Sample.Server,
                g.Sample.Database,
                g.Sample.Schema,
                g.Sample.TableName,
                g.Ops.OrderBy(o => o).ToList(),
                g.Count,
                g.Sample.IsTempTable,
                g.Sample.IsVirtualTriggerTable))
            .OrderByDescending(t => t.ReferenceCount)
            .ThenBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string NextNodeId() => $"n_{++_nodeSeq}";
    private string NextObjectId() => $"obj_{++_objSeq}";
}
