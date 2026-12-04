using Microsoft.SqlServer.TransactSql.ScriptDom;
using SmartDiagram.Core.Models;
using ModelTableReference = SmartDiagram.Core.Models.TableReference;

namespace SmartDiagram.Core.Parsing.TSql;

internal sealed class TSqlTableExtractor
{
    public sealed record ExtractionResult(
        ModelTableReference? TargetTable,
        IReadOnlyList<ModelTableReference> Tables,
        IReadOnlyList<string> Joins,
        string? WhereSummary,
        IReadOnlyList<ExtractedJoinRelation> JoinRelations,
        IReadOnlyList<SelectedColumnInfo>? SelectedColumns = null
    );

    public ExtractionResult Extract(
        TSqlFragment fragment,
        string sql,
        bool inTriggerContext,
        IReadOnlySet<string>? externalCteNames = null)
    {
        var cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (externalCteNames is not null)
        {
            foreach (var name in externalCteNames)
            {
                cteNames.Add(name);
            }
        }
        CollectCteNames(fragment, cteNames);

        var namedTables = new List<NamedTableReference>();
        var joins = new List<string>();
        WhereClause? topWhere = null;

        var collector = new ReferenceCollector(namedTables, joins, sql, w => topWhere ??= w);
        fragment.Accept(collector);

        var resultTables = new List<ModelTableReference>();
        var seenKeyIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var filterOnlyRefs = new HashSet<NamedTableReference>(ReferenceEqualityComparer.Instance);
        if (fragment is InsertStatement insertStmt)
        {
            CollectInsertFilterOnlyRefs(insertStmt, filterOnlyRefs);
        }

        ModelTableReference? targetTable = null;
        NamedTableReference? targetFragmentToSkip = null;
        NamedTableReference? resolvedTargetFragment = null;

        switch (fragment)
        {
            case InsertStatement ins when ins.InsertSpecification?.Target is NamedTableReference insTarget:
                targetTable = CreateReference(insTarget, TableOperation.Insert, cteNames, inTriggerContext);
                targetFragmentToSkip = insTarget;
                resolvedTargetFragment = insTarget;
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case UpdateStatement upd when upd.UpdateSpecification?.Target is NamedTableReference updTarget:
                targetFragmentToSkip = updTarget;
                var updAliasMap = new Dictionary<string, NamedTableReference>(StringComparer.OrdinalIgnoreCase);
                CollectDirectFromAliases(upd.UpdateSpecification.FromClause, updAliasMap);
                var resolvedUpdateTarget = ResolveAliasTarget(updTarget, updAliasMap);
                resolvedTargetFragment = resolvedUpdateTarget;
                targetTable = CreateReference(resolvedUpdateTarget, TableOperation.Update, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case DeleteStatement del when del.DeleteSpecification?.Target is NamedTableReference delTarget:
                targetFragmentToSkip = delTarget;
                var delAliasMap = new Dictionary<string, NamedTableReference>(StringComparer.OrdinalIgnoreCase);
                CollectDirectFromAliases(del.DeleteSpecification.FromClause, delAliasMap);
                var resolvedDeleteTarget = ResolveAliasTarget(delTarget, delAliasMap);
                resolvedTargetFragment = resolvedDeleteTarget;
                targetTable = CreateReference(resolvedDeleteTarget, TableOperation.Delete, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case MergeStatement mrg when mrg.MergeSpecification?.Target is NamedTableReference mrgTarget:
                targetFragmentToSkip = mrgTarget;
                resolvedTargetFragment = mrgTarget;
                targetTable = CreateReference(mrgTarget, TableOperation.Merge, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case SelectStatement sel when sel.Into is not null:
                targetTable = CreateFromSchemaObject(sel.Into, null, TableOperation.Insert, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case CreateTableStatement createTbl when createTbl.SchemaObjectName is not null:
                targetTable = CreateFromSchemaObject(createTbl.SchemaObjectName, null, TableOperation.Insert, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case TruncateTableStatement truncTbl when truncTbl.TableName is not null:
                targetTable = CreateFromSchemaObject(truncTbl.TableName, null, TableOperation.Delete, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case AlterTableStatement alterTbl when alterTbl.SchemaObjectName is not null:
                targetTable = CreateFromSchemaObject(alterTbl.SchemaObjectName, null, TableOperation.Update, cteNames, inTriggerContext);
                AddUnique(resultTables, seenKeyIndexes, targetTable);
                break;

            case DropTableStatement dropTbl:
                foreach (var obj in dropTbl.Objects)
                {
                    var dropRef = CreateFromSchemaObject(obj, null, TableOperation.Delete, cteNames, inTriggerContext);
                    targetTable ??= dropRef;
                    AddUnique(resultTables, seenKeyIndexes, dropRef);
                }
                break;
        }

        foreach (var tableRef in namedTables)
        {
            if (ReferenceEquals(tableRef, targetFragmentToSkip) ||
                ReferenceEquals(tableRef, resolvedTargetFragment))
            {
                continue;
            }

            var isFilterOnly = filterOnlyRefs.Contains(tableRef);
            var readRef = CreateReference(tableRef, TableOperation.Read, cteNames, inTriggerContext, isFilterOnly);
            AddUnique(resultTables, seenKeyIndexes, readRef);
        }

        var whereSummary = topWhere?.SearchCondition is not null
            ? TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(topWhere.SearchCondition, sql), 160)
            : null;

        var joinRelations = ExtractJoinRelations(fragment, cteNames, inTriggerContext, targetFragmentToSkip, resolvedTargetFragment);
        var selectedColumns = ExtractStatementColumns(
            fragment,
            cteNames,
            inTriggerContext,
            sql,
            targetTable,
            targetFragmentToSkip,
            resolvedTargetFragment);

        return new ExtractionResult(
            targetTable,
            resultTables,
            joins.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList(),
            whereSummary,
            joinRelations,
            selectedColumns
        );
    }

    private static IReadOnlyList<SelectedColumnInfo> ExtractStatementColumns(
        TSqlFragment fragment,
        HashSet<string> cteNames,
        bool inTriggerContext,
        string sql,
        ModelTableReference? targetTable,
        NamedTableReference? targetFragmentToSkip,
        NamedTableReference? resolvedTargetFragment)
    {
        if (fragment is UpdateStatement upd && upd.UpdateSpecification is { SetClauses.Count: > 0 } updSpec)
        {
            return ExtractUpdateSetColumns(updSpec, cteNames, inTriggerContext, sql, targetTable, targetFragmentToSkip, resolvedTargetFragment);
        }

        var spec = UnwrapPrimaryQuerySpec(fragment);
        if (spec?.SelectElements is not { Count: > 0 })
        {
            return Array.Empty<SelectedColumnInfo>();
        }

        var scopeMap = BuildScopeAliasMap(
            spec.FromClause,
            cteNames,
            inTriggerContext,
            fragment is InsertStatement ? targetFragmentToSkip : null,
            resolvedTargetFragment);

        var insertTargetCols = fragment is InsertStatement ins && ins.InsertSpecification?.Columns is { Count: > 0 } cols
            ? cols
            : null;

        var result = new List<SelectedColumnInfo>();
        for (var i = 0; i < spec.SelectElements.Count; i++)
        {
            var elem = spec.SelectElements[i];
            if (elem is not SelectScalarExpression scalar) continue;

            var exprText = scalar.Expression is not null
                ? TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(scalar.Expression, sql), 90)
                : TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(scalar, sql), 90);

            var colRefs = new List<ColumnReferenceExpression>();
            scalar.Expression?.Accept(new ColumnRefVisitor(colRefs));

            string? sourceTable = null;
            string? sourceColumn = null;
            var distinctSourceCols = new List<string>();
            var seenSrcCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var cr in colRefs)
            {
                var ids = cr.MultiPartIdentifier?.Identifiers;
                if (ids is { Count: >= 2 })
                {
                    var alias = ids[^2].Value;
                    var col = ids[^1].Value;
                    if (seenSrcCols.Add(col)) distinctSourceCols.Add(col);
                    if (sourceTable is null && scopeMap.TryGetValue(alias, out var tblList) && tblList.Count > 0)
                    {
                        sourceTable = tblList[0].TableName;
                        sourceColumn = col;
                    }
                }
                else if (ids is { Count: 1 })
                {
                    var col = ids[0].Value;
                    if (seenSrcCols.Add(col)) distinctSourceCols.Add(col);
                    sourceColumn ??= col;
                }
            }

            if (sourceTable is null && scopeMap.Count == 1)
            {
                var onlyList = scopeMap.Values.First();
                if (onlyList.Count == 1) sourceTable = onlyList[0].TableName;
            }

            string outputName;
            if (insertTargetCols is not null && i < insertTargetCols.Count)
            {
                outputName = insertTargetCols[i].MultiPartIdentifier?.Identifiers.LastOrDefault()?.Value ?? $"col_{i + 1}";
            }
            else if (!string.IsNullOrWhiteSpace(scalar.ColumnName?.Value))
            {
                outputName = scalar.ColumnName.Value;
            }
            else if (colRefs.FirstOrDefault()?.MultiPartIdentifier?.Identifiers is { Count: > 0 } outIds)
            {
                outputName = outIds[^1].Value;
            }
            else
            {
                outputName = exprText;
            }

            var isComputed = scalar.Expression is not ColumnReferenceExpression;
            result.Add(new SelectedColumnInfo(
                outputName,
                exprText,
                sourceTable,
                sourceColumn,
                Math.Max(1, scalar.StartLine),
                distinctSourceCols.Count > 1 ? distinctSourceCols : null,
                isComputed));
        }

        return result;
    }

    private static IReadOnlyList<SelectedColumnInfo> ExtractUpdateSetColumns(
        UpdateSpecification updSpec,
        HashSet<string> cteNames,
        bool inTriggerContext,
        string sql,
        ModelTableReference? targetTable,
        NamedTableReference? targetFragmentToSkip,
        NamedTableReference? resolvedTargetFragment)
    {
        var scopeMap = BuildScopeAliasMap(
            updSpec.FromClause,
            cteNames,
            inTriggerContext,
            targetFragmentToSkip is not null && !ReferenceEquals(targetFragmentToSkip, resolvedTargetFragment)
                ? targetFragmentToSkip
                : null,
            resolvedTargetFragment);

        var result = new List<SelectedColumnInfo>();
        foreach (var setClause in updSpec.SetClauses)
        {
            if (setClause is not AssignmentSetClause assign || assign.Column is null) continue;

            var outputName = assign.Column.MultiPartIdentifier?.Identifiers.LastOrDefault()?.Value ?? "col";
            var exprText = assign.NewValue is not null
                ? TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(assign.NewValue, sql), 90)
                : string.Empty;

            var colRefs = new List<ColumnReferenceExpression>();
            assign.NewValue?.Accept(new ColumnRefVisitor(colRefs));

            string? sourceTable = null;
            string? sourceColumn = null;
            var distinctSourceCols = new List<string>();
            var seenSrcCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var cr in colRefs)
            {
                var ids = cr.MultiPartIdentifier?.Identifiers;
                if (ids is { Count: >= 2 })
                {
                    var alias = ids[^2].Value;
                    var col = ids[^1].Value;
                    if (seenSrcCols.Add(col)) distinctSourceCols.Add(col);
                    if (scopeMap.TryGetValue(alias, out var tblList) && tblList.Count > 0)
                    {
                        var candidateTable = tblList[0].TableName;
                        if (sourceTable is null ||
                            (targetTable is not null &&
                             string.Equals(sourceTable, targetTable.TableName, StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(candidateTable, targetTable.TableName, StringComparison.OrdinalIgnoreCase)))
                        {
                            sourceTable = candidateTable;
                            sourceColumn = col;
                        }
                    }
                }
                else if (ids is { Count: 1 })
                {
                    var col = ids[0].Value;
                    if (seenSrcCols.Add(col)) distinctSourceCols.Add(col);
                    sourceColumn ??= col;
                }
            }

            if (sourceTable is null && sourceColumn is not null)
            {
                sourceTable = targetTable?.TableName;
            }

            var isComputed = assign.NewValue is not ColumnReferenceExpression;
            result.Add(new SelectedColumnInfo(
                outputName,
                exprText,
                sourceTable,
                sourceColumn,
                Math.Max(1, assign.StartLine),
                distinctSourceCols.Count > 1 ? distinctSourceCols : null,
                isComputed));
        }

        return result;
    }

    private static QuerySpecification? UnwrapPrimaryQuerySpec(TSqlFragment fragment)
    {
        var qExpr = fragment switch
        {
            InsertStatement ins when ins.InsertSpecification?.InsertSource is SelectInsertSource selSrc => selSrc.Select,
            SelectStatement sel => sel.QueryExpression,
            QueryExpression qe => qe,
            _ => null
        };
        while (qExpr is BinaryQueryExpression bin)
        {
            qExpr = bin.FirstQueryExpression;
        }
        if (qExpr is QueryParenthesisExpression qp)
        {
            return UnwrapPrimaryQuerySpec(qp.QueryExpression);
        }
        return qExpr as QuerySpecification;
    }

    private sealed class ColumnRefVisitor(List<ColumnReferenceExpression> refs) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(ColumnReferenceExpression node)
        {
            refs.Add(node);
            base.ExplicitVisit(node);
        }
    }

    private static Dictionary<string, List<ModelTableReference>> BuildScopeAliasMap(
        FromClause? fromClause,
        HashSet<string> cteNames,
        bool inTriggerContext,
        NamedTableReference? skipRef = null,
        NamedTableReference? preferredTargetRef = null)
    {
        var map = new Dictionary<string, List<ModelTableReference>>(StringComparer.OrdinalIgnoreCase);
        if (fromClause?.TableReferences is null) return map;

        foreach (var tr in fromClause.TableReferences)
        {
            CollectScopeTableRefs(tr, map, null, cteNames, inTriggerContext, skipRef, preferredTargetRef);
        }
        return map;
    }

    private static void CollectScopeTableRefs(
        Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? tr,
        Dictionary<string, List<ModelTableReference>> byAlias,
        Dictionary<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference, List<ModelTableReference>>? byAst,
        HashSet<string> cteNames,
        bool inTriggerContext,
        NamedTableReference? skipRef,
        NamedTableReference? preferredTargetRef)
    {
        static void AddAliasKey(Dictionary<string, List<ModelTableReference>> map, string key, ModelTableReference model)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            if (!map.TryGetValue(key, out var list))
            {
                list = [];
                map[key] = list;
            }
            if (!list.Any(m => string.Equals(m.FullName, model.FullName, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(model);
            }
        }

        switch (tr)
        {
            case NamedTableReference named:
                if (skipRef is not null && ReferenceEquals(named, skipRef))
                {
                    return;
                }
                var model = CreateReference(named, TableOperation.Read, cteNames, inTriggerContext);
                if (model.IsCte || string.IsNullOrWhiteSpace(model.TableName))
                {
                    return;
                }
                if (byAst is not null)
                {
                    byAst[named] = [model];
                }
                if (!string.IsNullOrWhiteSpace(model.Alias))
                {
                    AddAliasKey(byAlias, model.Alias, model);
                }
                AddAliasKey(byAlias, model.TableName, model);
                break;

            case QueryDerivedTable qdt:
                var underlying = CollectDerivedPhysicalTables(qdt.QueryExpression, cteNames, inTriggerContext);
                if (underlying.Count > 0)
                {
                    if (byAst is not null)
                    {
                        byAst[qdt] = underlying;
                    }
                    if (!string.IsNullOrWhiteSpace(qdt.Alias?.Value))
                    {
                        foreach (var u in underlying)
                        {
                            AddAliasKey(byAlias, qdt.Alias.Value, u);
                        }
                    }
                }
                break;

            case QualifiedJoin qj:
                CollectScopeTableRefs(qj.FirstTableReference, byAlias, byAst, cteNames, inTriggerContext, skipRef, preferredTargetRef);
                CollectScopeTableRefs(qj.SecondTableReference, byAlias, byAst, cteNames, inTriggerContext, skipRef, preferredTargetRef);
                break;

            case UnqualifiedJoin uj:
                CollectScopeTableRefs(uj.FirstTableReference, byAlias, byAst, cteNames, inTriggerContext, skipRef, preferredTargetRef);
                CollectScopeTableRefs(uj.SecondTableReference, byAlias, byAst, cteNames, inTriggerContext, skipRef, preferredTargetRef);
                break;

            case JoinParenthesisTableReference jp:
                CollectScopeTableRefs(jp.Join, byAlias, byAst, cteNames, inTriggerContext, skipRef, preferredTargetRef);
                break;
        }
    }

    private static List<ModelTableReference> CollectDerivedPhysicalTables(
        QueryExpression? queryExpr,
        HashSet<string> cteNames,
        bool inTriggerContext)
    {
        var results = new List<ModelTableReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddModel(ModelTableReference m)
        {
            if (!m.IsCte && !string.IsNullOrWhiteSpace(m.TableName) && seen.Add(m.FullName))
            {
                results.Add(m);
            }
        }

        void WalkFromRefs(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? tr)
        {
            switch (tr)
            {
                case NamedTableReference named:
                    AddModel(CreateReference(named, TableOperation.Read, cteNames, inTriggerContext));
                    break;
                case QualifiedJoin qj:
                    WalkFromRefs(qj.FirstTableReference);
                    WalkFromRefs(qj.SecondTableReference);
                    break;
                case UnqualifiedJoin uj:
                    WalkFromRefs(uj.FirstTableReference);
                    WalkFromRefs(uj.SecondTableReference);
                    break;
                case JoinParenthesisTableReference jp:
                    WalkFromRefs(jp.Join);
                    break;
                case QueryDerivedTable nested:
                    foreach (var m in CollectDerivedPhysicalTables(nested.QueryExpression, cteNames, inTriggerContext))
                    {
                        AddModel(m);
                    }
                    break;
            }
        }

        WalkQuerySpecs(queryExpr, spec =>
        {
            if (spec.FromClause?.TableReferences is null) return;
            foreach (var tr in spec.FromClause.TableReferences)
            {
                WalkFromRefs(tr);
            }
        });

        return results;
    }

    private static IReadOnlyList<ExtractedJoinRelation> ExtractJoinRelations(
        TSqlFragment fragment,
        HashSet<string> cteNames,
        bool inTriggerContext,
        NamedTableReference? targetFragmentToSkip,
        NamedTableReference? resolvedTargetFragment)
    {
        var relations = new List<ExtractedJoinRelation>();
        var skipAliasTarget = targetFragmentToSkip is not null && !ReferenceEquals(targetFragmentToSkip, resolvedTargetFragment)
            ? targetFragmentToSkip
            : null;

        void ProcessScope(
            IEnumerable<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference>? tableRefs,
            BooleanExpression? searchCondition,
            ModelTableReference? extraTargetModel = null,
            NamedTableReference? extraTargetAst = null)
        {
            if (tableRefs is null) return;

            var byAlias = new Dictionary<string, List<ModelTableReference>>(StringComparer.OrdinalIgnoreCase);
            var byAst = new Dictionary<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference, List<ModelTableReference>>(ReferenceEqualityComparer.Instance);

            foreach (var tr in tableRefs)
            {
                CollectScopeTableRefs(tr, byAlias, byAst, cteNames, inTriggerContext, skipAliasTarget, resolvedTargetFragment);
            }

            if (extraTargetModel is not null && extraTargetAst is not null)
            {
                byAst[extraTargetAst] = [extraTargetModel];
                if (!string.IsNullOrWhiteSpace(extraTargetModel.Alias))
                {
                    if (!byAlias.TryGetValue(extraTargetModel.Alias, out var lst)) byAlias[extraTargetModel.Alias] = lst = [];
                    if (!lst.Any(m => string.Equals(m.FullName, extraTargetModel.FullName, StringComparison.OrdinalIgnoreCase))) lst.Add(extraTargetModel);
                }
                if (!byAlias.TryGetValue(extraTargetModel.TableName, out var lst2)) byAlias[extraTargetModel.TableName] = lst2 = [];
                if (!lst2.Any(m => string.Equals(m.FullName, extraTargetModel.FullName, StringComparison.OrdinalIgnoreCase))) lst2.Add(extraTargetModel);
            }

            if (byAlias.Count < 2 && byAst.Count < 2) return;

            var explicitPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var joinCollector = new ScopeJoinVisitor(byAst, byAlias, relations, explicitPairs);
            foreach (var tr in tableRefs)
            {
                tr.Accept(joinCollector);
            }

            if (searchCondition is not null)
            {
                var whereEqs = new List<(string LeftAlias, string LeftCol, string RightAlias, string RightCol, int Line)>();
                searchCondition.Accept(new EqualityColumnCollector(whereEqs));

                var implicitGroups = new Dictionary<string, (ModelTableReference Left, ModelTableReference Right, List<JoinColumnPair> Pairs, int Line)>(StringComparer.OrdinalIgnoreCase);
                foreach (var eq in whereEqs)
                {
                    if (!byAlias.TryGetValue(eq.LeftAlias, out var leftList) ||
                        !byAlias.TryGetValue(eq.RightAlias, out var rightList))
                    {
                        continue;
                    }

                    foreach (var leftTbl in leftList)
                    {
                        foreach (var rightTbl in rightList)
                        {
                            if (string.Equals(leftTbl.FullName, rightTbl.FullName, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            var pairKeyFwd = $"{leftTbl.FullName}->{rightTbl.FullName}";
                            var pairKeyRev = $"{rightTbl.FullName}->{leftTbl.FullName}";
                            if (explicitPairs.Contains(pairKeyFwd) || explicitPairs.Contains(pairKeyRev))
                            {
                                continue;
                            }

                            if (!implicitGroups.TryGetValue(pairKeyFwd, out var grp))
                            {
                                grp = (leftTbl, rightTbl, [], eq.Line);
                                implicitGroups[pairKeyFwd] = grp;
                            }
                            grp.Pairs.Add(new JoinColumnPair(eq.LeftCol, eq.RightCol, eq.Line));
                        }
                    }
                }

                foreach (var grp in implicitGroups.Values)
                {
                    relations.Add(new ExtractedJoinRelation(
                        grp.Left,
                        grp.Right,
                        JoinEdgeKind.Inner,
                        false,
                        grp.Pairs,
                        grp.Line));
                }
            }
        }

        // Visit every QuerySpecification, UpdateSpecification, DeleteSpecification, and MergeSpecification in its own scope
        var scopeVisitor = new QueryScopeWalker(
            ProcessScope,
            (targetAst, targetAlias, sourceTr, cond, line) =>
            {
                if (targetAst is NamedTableReference namedTgt)
                {
                    var tgtModel = CreateReference(namedTgt, TableOperation.Merge, cteNames, inTriggerContext);
                    if (!string.IsNullOrWhiteSpace(targetAlias) && string.IsNullOrWhiteSpace(tgtModel.Alias))
                    {
                        tgtModel = tgtModel with { Alias = targetAlias };
                    }
                    var srcByAst = new Dictionary<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference, List<ModelTableReference>>(ReferenceEqualityComparer.Instance);
                    var srcByAlias = new Dictionary<string, List<ModelTableReference>>(StringComparer.OrdinalIgnoreCase);
                    CollectScopeTableRefs(sourceTr, srcByAlias, srcByAst, cteNames, inTriggerContext, null, null);

                    // Add target alias/table too so ON cond equalities resolve both sides
                    if (!string.IsNullOrWhiteSpace(tgtModel.Alias)) srcByAlias[tgtModel.Alias] = [tgtModel];
                    srcByAlias[tgtModel.TableName] = [tgtModel];

                    var srcModels = srcByAst.Values.SelectMany(x => x).GroupBy(x => x.FullName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
                    var eqs = new List<(string LeftAlias, string LeftCol, string RightAlias, string RightCol, int Line)>();
                    cond?.Accept(new EqualityColumnCollector(eqs));

                    foreach (var srcModel in srcModels)
                    {
                        if (string.Equals(srcModel.FullName, tgtModel.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                        var pairs = new List<JoinColumnPair>();
                        foreach (var eq in eqs)
                        {
                            var lIsTgt = MatchesModelAlias(eq.LeftAlias, tgtModel);
                            var rIsTgt = MatchesModelAlias(eq.RightAlias, tgtModel);
                            var lIsSrc = !lIsTgt && srcByAlias.TryGetValue(eq.LeftAlias, out var lList) && lList.Any(m => string.Equals(m.FullName, srcModel.FullName, StringComparison.OrdinalIgnoreCase));
                            var rIsSrc = !rIsTgt && srcByAlias.TryGetValue(eq.RightAlias, out var rList) && rList.Any(m => string.Equals(m.FullName, srcModel.FullName, StringComparison.OrdinalIgnoreCase));

                            if (lIsSrc && rIsTgt)
                            {
                                pairs.Add(new JoinColumnPair(eq.LeftCol, eq.RightCol, eq.Line));
                            }
                            else if (lIsTgt && rIsSrc)
                            {
                                pairs.Add(new JoinColumnPair(eq.RightCol, eq.LeftCol, eq.Line));
                            }
                        }

                        relations.Add(new ExtractedJoinRelation(
                            srcModel,
                            tgtModel,
                            JoinEdgeKind.Inner,
                            false,
                            pairs,
                            Math.Max(1, line)));
                    }

                    // Also extract any JOINs inside the USING source subtree
                    if (sourceTr is not null)
                    {
                        ProcessScope([sourceTr], null, tgtModel, namedTgt);
                    }
                }
            });

        fragment.Accept(scopeVisitor);
        return relations;
    }

    private static bool MatchesModelAlias(string qualifier, ModelTableReference model)
    {
        return (!string.IsNullOrWhiteSpace(model.Alias) && string.Equals(qualifier, model.Alias, StringComparison.OrdinalIgnoreCase))
            || string.Equals(qualifier, model.TableName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class QueryScopeWalker(
        Action<IEnumerable<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference>?, BooleanExpression?, ModelTableReference?, NamedTableReference?> onScope,
        Action<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference?, string?, Microsoft.SqlServer.TransactSql.ScriptDom.TableReference?, BooleanExpression?, int> onMerge) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(QuerySpecification node)
        {
            onScope(node.FromClause?.TableReferences, node.WhereClause?.SearchCondition, null, null);
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(UpdateSpecification node)
        {
            onScope(node.FromClause?.TableReferences, node.WhereClause?.SearchCondition, null, null);
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(DeleteSpecification node)
        {
            onScope(node.FromClause?.TableReferences, node.WhereClause?.SearchCondition, null, null);
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(MergeSpecification node)
        {
            onMerge(node.Target, node.TableAlias?.Value, node.TableReference, node.SearchCondition, node.StartLine);
            base.ExplicitVisit(node);
        }
    }

    private sealed class ScopeJoinVisitor(
        Dictionary<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference, List<ModelTableReference>> byAst,
        Dictionary<string, List<ModelTableReference>> byAlias,
        List<ExtractedJoinRelation> relations,
        HashSet<string> explicitPairs) : TSqlFragmentVisitor
    {
        // Stop descending into nested QueryDerivedTable; nested scopes are processed separately by QueryScopeWalker
        public override void ExplicitVisit(QueryDerivedTable node)
        {
        }

        public override void ExplicitVisit(QualifiedJoin node)
        {
            var joinKind = node.QualifiedJoinType switch
            {
                QualifiedJoinType.Inner => JoinEdgeKind.Inner,
                QualifiedJoinType.LeftOuter => JoinEdgeKind.Left,
                QualifiedJoinType.RightOuter => JoinEdgeKind.Right,
                QualifiedJoinType.FullOuter => JoinEdgeKind.Full,
                _ => JoinEdgeKind.Inner
            };

            if (node.SecondTableReference is not null &&
                byAst.TryGetValue(node.SecondTableReference, out var rightModels) &&
                rightModels.Count > 0)
            {
                var rightAlias = node.SecondTableReference switch
                {
                    NamedTableReference n => n.Alias?.Value ?? n.SchemaObject.BaseIdentifier?.Value,
                    QueryDerivedTable q => q.Alias?.Value,
                    _ => null
                };

                var eqs = new List<(string LeftAlias, string LeftCol, string RightAlias, string RightCol, int Line)>();
                node.SearchCondition?.Accept(new EqualityColumnCollector(eqs));

                foreach (var rightModel in rightModels)
                {
                    var byLeftTable = new Dictionary<string, (ModelTableReference Left, List<JoinColumnPair> Pairs)>(StringComparer.OrdinalIgnoreCase);

                    foreach (var eq in eqs)
                    {
                        if (!byAlias.TryGetValue(eq.LeftAlias, out var lList) ||
                            !byAlias.TryGetValue(eq.RightAlias, out var rList))
                        {
                            continue;
                        }

                        var lMatchesRight = !string.IsNullOrWhiteSpace(rightAlias) && string.Equals(eq.LeftAlias, rightAlias, StringComparison.OrdinalIgnoreCase);
                        var rMatchesRight = !string.IsNullOrWhiteSpace(rightAlias) && string.Equals(eq.RightAlias, rightAlias, StringComparison.OrdinalIgnoreCase);

                        if (!lMatchesRight && !rMatchesRight)
                        {
                            lMatchesRight = lList.Any(m => string.Equals(m.FullName, rightModel.FullName, StringComparison.OrdinalIgnoreCase));
                            rMatchesRight = rList.Any(m => string.Equals(m.FullName, rightModel.FullName, StringComparison.OrdinalIgnoreCase));
                        }

                        if (rMatchesRight && !lMatchesRight)
                        {
                            foreach (var anchor in lList)
                            {
                                if (string.Equals(anchor.FullName, rightModel.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                                if (!byLeftTable.TryGetValue(anchor.FullName, out var grp))
                                {
                                    grp = (anchor, []);
                                    byLeftTable[anchor.FullName] = grp;
                                }
                                grp.Pairs.Add(new JoinColumnPair(eq.LeftCol, eq.RightCol, eq.Line));
                            }
                        }
                        else if (lMatchesRight && !rMatchesRight)
                        {
                            foreach (var anchor in rList)
                            {
                                if (string.Equals(anchor.FullName, rightModel.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                                if (!byLeftTable.TryGetValue(anchor.FullName, out var grp))
                                {
                                    grp = (anchor, []);
                                    byLeftTable[anchor.FullName] = grp;
                                }
                                grp.Pairs.Add(new JoinColumnPair(eq.RightCol, eq.LeftCol, eq.Line));
                            }
                        }
                    }

                    if (byLeftTable.Count > 0)
                    {
                        foreach (var grp in byLeftTable.Values)
                        {
                            explicitPairs.Add($"{grp.Left.FullName}->{rightModel.FullName}");
                            relations.Add(new ExtractedJoinRelation(
                                grp.Left,
                                rightModel,
                                joinKind,
                                false,
                                grp.Pairs,
                                Math.Max(1, node.StartLine)));
                        }
                    }
                    else
                    {
                        var fallbackLefts = FindFirstScopeTables(node.FirstTableReference, byAst);
                        foreach (var fallbackLeft in fallbackLefts)
                        {
                            if (string.Equals(fallbackLeft.FullName, rightModel.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                            explicitPairs.Add($"{fallbackLeft.FullName}->{rightModel.FullName}");
                            relations.Add(new ExtractedJoinRelation(
                                fallbackLeft,
                                rightModel,
                                joinKind,
                                false,
                                Array.Empty<JoinColumnPair>(),
                                Math.Max(1, node.StartLine)));
                        }
                    }
                }
            }

            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(UnqualifiedJoin node)
        {
            if (node.SecondTableReference is not null &&
                byAst.TryGetValue(node.SecondTableReference, out var rightModels) &&
                rightModels.Count > 0)
            {
                var leftModels = FindFirstScopeTables(node.FirstTableReference, byAst);
                var kind = node.UnqualifiedJoinType == UnqualifiedJoinType.OuterApply
                    ? JoinEdgeKind.Left
                    : JoinEdgeKind.Cross;
                foreach (var leftModel in leftModels)
                {
                    foreach (var rightModel in rightModels)
                    {
                        if (string.Equals(leftModel.FullName, rightModel.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                        explicitPairs.Add($"{leftModel.FullName}->{rightModel.FullName}");
                        relations.Add(new ExtractedJoinRelation(
                            leftModel,
                            rightModel,
                            kind,
                            false,
                            Array.Empty<JoinColumnPair>(),
                            Math.Max(1, node.StartLine)));
                    }
                }
            }

            base.ExplicitVisit(node);
        }

        private static List<ModelTableReference> FindFirstScopeTables(
            Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? tr,
            Dictionary<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference, List<ModelTableReference>> byAst)
        {
            return tr switch
            {
                not null when byAst.TryGetValue(tr, out var m) => m,
                QualifiedJoin q => FindFirstScopeTables(q.FirstTableReference, byAst),
                UnqualifiedJoin u => FindFirstScopeTables(u.FirstTableReference, byAst),
                JoinParenthesisTableReference p => FindFirstScopeTables(p.Join, byAst),
                _ => []
            };
        }
    }

    private sealed class EqualityColumnCollector(
        List<(string LeftAlias, string LeftCol, string RightAlias, string RightCol, int Line)> eqs) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(BooleanComparisonExpression node)
        {
            if (node.ComparisonType == BooleanComparisonType.Equals &&
                node.FirstExpression is ColumnReferenceExpression leftCol &&
                node.SecondExpression is ColumnReferenceExpression rightCol &&
                leftCol.MultiPartIdentifier?.Identifiers is { Count: >= 2 } lIds &&
                rightCol.MultiPartIdentifier?.Identifiers is { Count: >= 2 } rIds)
            {
                var lAlias = lIds[^2].Value;
                var lCol = lIds[^1].Value;
                var rAlias = rIds[^2].Value;
                var rCol = rIds[^1].Value;
                if (!string.IsNullOrWhiteSpace(lAlias) && !string.IsNullOrWhiteSpace(lCol) &&
                    !string.IsNullOrWhiteSpace(rAlias) && !string.IsNullOrWhiteSpace(rCol) &&
                    !string.Equals(lAlias, rAlias, StringComparison.OrdinalIgnoreCase))
                {
                    eqs.Add((lAlias, lCol, rAlias, rCol, Math.Max(1, node.StartLine)));
                }
            }

            base.ExplicitVisit(node);
        }
    }

    private static void CollectDirectFromAliases(
        FromClause? fromClause,
        Dictionary<string, NamedTableReference> map)
    {
        if (fromClause?.TableReferences is null)
        {
            return;
        }

        foreach (var tr in fromClause.TableReferences)
        {
            CollectDirectTableRefAliases(tr, map);
        }
    }

    private static void CollectDirectTableRefAliases(
        Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? tr,
        Dictionary<string, NamedTableReference> map)
    {
        switch (tr)
        {
            case NamedTableReference named:
                if (named.Alias?.Value is string alias && !string.IsNullOrWhiteSpace(alias))
                {
                    map.TryAdd(alias, named);
                }
                if (named.SchemaObject.BaseIdentifier?.Value is string baseName &&
                    (named.SchemaObject.SchemaIdentifier is not null ||
                     named.SchemaObject.DatabaseIdentifier is not null ||
                     named.SchemaObject.ServerIdentifier is not null))
                {
                    map.TryAdd(baseName, named);
                }
                break;

            case QualifiedJoin qj:
                CollectDirectTableRefAliases(qj.FirstTableReference, map);
                CollectDirectTableRefAliases(qj.SecondTableReference, map);
                break;

            case UnqualifiedJoin uj:
                CollectDirectTableRefAliases(uj.FirstTableReference, map);
                CollectDirectTableRefAliases(uj.SecondTableReference, map);
                break;

            case JoinParenthesisTableReference jp:
                CollectDirectTableRefAliases(jp.Join, map);
                break;
        }
    }

    private static NamedTableReference ResolveAliasTarget(
        NamedTableReference target,
        Dictionary<string, NamedTableReference> aliasMap)
    {
        var schemaObj = target.SchemaObject;
        if (schemaObj.ServerIdentifier is null &&
            schemaObj.DatabaseIdentifier is null &&
            schemaObj.SchemaIdentifier is null &&
            schemaObj.BaseIdentifier is not null &&
            aliasMap.TryGetValue(schemaObj.BaseIdentifier.Value, out var resolved))
        {
            return resolved;
        }

        return target;
    }

    private static ModelTableReference CreateReference(
        NamedTableReference node,
        TableOperation operation,
        HashSet<string> cteNames,
        bool inTriggerContext,
        bool isFilterOnly = false)
    {
        return CreateFromSchemaObject(
            node.SchemaObject,
            node.Alias?.Value,
            operation,
            cteNames,
            inTriggerContext,
            isFilterOnly);
    }

    private static ModelTableReference CreateFromSchemaObject(
        SchemaObjectName schemaObj,
        string? alias,
        TableOperation operation,
        HashSet<string> cteNames,
        bool inTriggerContext,
        bool isFilterOnly = false)
    {
        var server = schemaObj.ServerIdentifier?.Value;
        var database = schemaObj.DatabaseIdentifier?.Value;
        var schema = schemaObj.SchemaIdentifier?.Value;
        var tableName = schemaObj.BaseIdentifier?.Value ?? string.Empty;
        var fullName = TSqlFragmentHelpers.FormatSchemaObjectName(schemaObj);

        var isQualified = server is not null || database is not null || schema is not null;
        var isTemp = tableName.StartsWith('#');
        var isCte = !isQualified && cteNames.Contains(tableName);
        var isVirtualTrigger = inTriggerContext && !isQualified &&
                               (string.Equals(tableName, "INSERTED", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(tableName, "DELETED", StringComparison.OrdinalIgnoreCase));

        return new ModelTableReference(
            server,
            database,
            schema,
            tableName,
            fullName,
            alias,
            operation,
            isTemp,
            isCte,
            isVirtualTrigger,
            isFilterOnly);
    }

    private static void AddUnique(
        List<ModelTableReference> list,
        Dictionary<string, int> seenKeyIndexes,
        ModelTableReference item)
    {
        var key = $"{item.Operation}:{item.FullName}";
        if (!seenKeyIndexes.TryGetValue(key, out var existingIdx))
        {
            seenKeyIndexes[key] = list.Count;
            list.Add(item);
        }
        else if (list[existingIdx].IsFilterOnly && !item.IsFilterOnly)
        {
            // Upgrade to genuine data-source read if any occurrence is not filter-only
            list[existingIdx] = item;
        }
    }

    private static void CollectInsertFilterOnlyRefs(
        InsertStatement ins,
        HashSet<NamedTableReference> filterOnlyRefs)
    {
        if (ins.InsertSpecification?.InsertSource is not SelectInsertSource selectSource)
        {
            return;
        }

        WalkQuerySpecs(selectSource.Select, spec =>
        {
            var isNullQualifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (spec.WhereClause is not null)
            {
                var whereVisitor = new WhereFilterCollector(filterOnlyRefs, isNullQualifiers);
                spec.WhereClause.Accept(whereVisitor);
            }

            if (spec.FromClause?.TableReferences is not null && isNullQualifiers.Count > 0)
            {
                foreach (var tr in spec.FromClause.TableReferences)
                {
                    CollectLeftJoinAntiJoinRefs(tr, isNullQualifiers, filterOnlyRefs);
                }
            }
        });
    }

    private static void WalkQuerySpecs(QueryExpression? queryExpr, Action<QuerySpecification> onSpec)
    {
        switch (queryExpr)
        {
            case QuerySpecification qs:
                onSpec(qs);
                break;
            case BinaryQueryExpression bq:
                WalkQuerySpecs(bq.FirstQueryExpression, onSpec);
                WalkQuerySpecs(bq.SecondQueryExpression, onSpec);
                break;
            case QueryParenthesisExpression qp:
                WalkQuerySpecs(qp.QueryExpression, onSpec);
                break;
        }
    }

    private static void CollectLeftJoinAntiJoinRefs(
        Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? tr,
        HashSet<string> isNullQualifiers,
        HashSet<NamedTableReference> filterOnlyRefs)
    {
        switch (tr)
        {
            case QualifiedJoin qj:
                CollectLeftJoinAntiJoinRefs(qj.FirstTableReference, isNullQualifiers, filterOnlyRefs);
                if (qj.QualifiedJoinType == QualifiedJoinType.LeftOuter &&
                    qj.SecondTableReference is NamedTableReference rightRef)
                {
                    var key = rightRef.Alias?.Value ?? rightRef.SchemaObject.BaseIdentifier?.Value;
                    if (!string.IsNullOrWhiteSpace(key) && isNullQualifiers.Contains(key))
                    {
                        filterOnlyRefs.Add(rightRef);
                    }
                }
                else
                {
                    CollectLeftJoinAntiJoinRefs(qj.SecondTableReference, isNullQualifiers, filterOnlyRefs);
                }
                break;

            case UnqualifiedJoin uj:
                CollectLeftJoinAntiJoinRefs(uj.FirstTableReference, isNullQualifiers, filterOnlyRefs);
                CollectLeftJoinAntiJoinRefs(uj.SecondTableReference, isNullQualifiers, filterOnlyRefs);
                break;

            case JoinParenthesisTableReference jp:
                CollectLeftJoinAntiJoinRefs(jp.Join, isNullQualifiers, filterOnlyRefs);
                break;
        }
    }

    private sealed class WhereFilterCollector(
        HashSet<NamedTableReference> filterOnlyRefs,
        HashSet<string> isNullQualifiers) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(NamedTableReference node)
        {
            filterOnlyRefs.Add(node);
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(BooleanIsNullExpression node)
        {
            if (!node.IsNot &&
                node.Expression is ColumnReferenceExpression colRef &&
                colRef.MultiPartIdentifier?.Identifiers is { Count: >= 2 } ids)
            {
                var qual = ids[^2].Value;
                if (!string.IsNullOrWhiteSpace(qual))
                {
                    isNullQualifiers.Add(qual);
                }
            }
            base.ExplicitVisit(node);
        }
    }

    private static void CollectCteNames(TSqlFragment fragment, HashSet<string> cteNames)
    {
        WithCtesAndXmlNamespaces? withClause = fragment switch
        {
            StatementWithCtesAndXmlNamespaces s => s.WithCtesAndXmlNamespaces,
            _ => null
        };

        if (withClause?.CommonTableExpressions is null)
        {
            return;
        }

        foreach (var cte in withClause.CommonTableExpressions)
        {
            if (cte.ExpressionName?.Value is not null)
            {
                cteNames.Add(cte.ExpressionName.Value);
            }
        }
    }

    private sealed class ReferenceCollector(
        List<NamedTableReference> namedTables,
        List<string> joins,
        string sql,
        Action<WhereClause> onWhereFound) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(NamedTableReference node)
        {
            namedTables.Add(node);
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(QualifiedJoin node)
        {
            var joinType = node.QualifiedJoinType switch
            {
                QualifiedJoinType.Inner => "INNER JOIN",
                QualifiedJoinType.LeftOuter => "LEFT JOIN",
                QualifiedJoinType.RightOuter => "RIGHT JOIN",
                QualifiedJoinType.FullOuter => "FULL JOIN",
                _ => "JOIN"
            };

            if (node.SecondTableReference is NamedTableReference right)
            {
                var targetName = TSqlFragmentHelpers.FormatSchemaObjectName(right.SchemaObject);
                var alias = right.Alias?.Value is { } a ? $" {a}" : string.Empty;
                joins.Add($"{joinType} {targetName}{alias}");
            }
            else
            {
                var preview = TSqlFragmentHelpers.CollapseAndTruncate(TSqlFragmentHelpers.GetSnippet(node.SecondTableReference, sql), 80);
                joins.Add($"{joinType} {preview}");
            }

            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(UnqualifiedJoin node)
        {
            var joinType = node.UnqualifiedJoinType switch
            {
                UnqualifiedJoinType.CrossJoin => "CROSS JOIN",
                UnqualifiedJoinType.CrossApply => "CROSS APPLY",
                UnqualifiedJoinType.OuterApply => "OUTER APPLY",
                _ => "JOIN"
            };

            if (node.SecondTableReference is NamedTableReference right)
            {
                joins.Add($"{joinType} {TSqlFragmentHelpers.FormatSchemaObjectName(right.SchemaObject)}");
            }

            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(WhereClause node)
        {
            onWhereFound(node);
            base.ExplicitVisit(node);
        }
    }
}
