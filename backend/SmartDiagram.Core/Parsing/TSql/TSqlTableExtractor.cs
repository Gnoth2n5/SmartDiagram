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
        string? WhereSummary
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

        return new ExtractionResult(
            targetTable,
            resultTables,
            joins.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList(),
            whereSummary
        );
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
