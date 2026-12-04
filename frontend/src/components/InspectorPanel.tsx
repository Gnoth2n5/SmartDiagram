import { useState } from 'react';
import {
  AlertTriangle,
  ArrowUpRight,
  Check,
  Copy,
  Database,
  Eye,
  Link2,
  MessageSquareText,
  Search,
  Server,
  X,
} from 'lucide-react';
import { useDiagramStore } from '../store/useDiagramStore';

export function InspectorPanel() {
  const {
    document,
    workspaceResult,
    selectedNodeId,
    selectedGroupId,
    selectedLineageTableId,
    selectedLineageEdge,
    selectedJoinTableId,
    selectedJoinEdge,
    selectedJoinProjection,
    selectNode,
    selectLineageTable,
    selectJoinTable,
    selectJoinEdge,
    selectJoinProjection,
    requestJumpToLine,
    setFocusedEntity,
    inspectNodeJoins,
  } = useDiagramStore();
  const [copied, setCopied] = useState(false);
  const [projFilter, setProjFilter] = useState('');

  if (!document) return null;

  const lineage = document.lineage ?? workspaceResult?.globalLineage ?? null;

  if (selectedLineageTableId && lineage) {
    const tbl = lineage.tables.find((t) => t.id === selectedLineageTableId);
    if (tbl) {
      const clusterKey = (item: { server?: string | null; database?: string | null }) => {
        const srv = item.server?.trim();
        if (srv) return `s:${srv.toLowerCase()}`;
        const db = item.database?.trim();
        if (db) return `d:${db.toLowerCase()}`;
        return 'local';
      };
      const targetClusterKey = clusterKey(tbl);
      const matchesLineageTable = (
        ref: { tableName: string; server?: string | null; database?: string | null; isCte?: boolean } | null | undefined
      ) =>
        Boolean(ref) &&
        !ref!.isCte &&
        ref!.tableName.toLowerCase() === tbl.tableName.toLowerCase() &&
        clusterKey(ref!) === targetClusterKey;

      const touchingNodes = document.nodes.filter(
        (n) =>
          n.kind !== 'commentedBlock' &&
          (matchesLineageTable(n.targetTable) || n.tables.some((t) => matchesLineageTable(t)))
      );
      return (
        <aside
          data-testid="inspector-panel"
          className="w-[360px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
        >
          <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
            <div className="min-w-0">
              <div className="text-[10px] font-bold uppercase tracking-wider text-indigo-400">
                {tbl.isView ? 'Lineage View' : 'Lineage Table'}
              </div>
              <div className="text-sm font-semibold text-slate-100 truncate" title={tbl.fullName}>
                {tbl.tableName}
              </div>
            </div>
            <button
              type="button"
              onClick={() => selectLineageTable(null)}
              className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
          <div className="p-3.5 space-y-3 overflow-y-auto text-xs flex-1">
            <div className="p-2.5 rounded-lg bg-slate-950 border border-slate-800 space-y-1">
              <div className="text-[11px] text-slate-400">Full Name</div>
              <div className="font-mono text-slate-100 break-all">{tbl.fullName}</div>
              <div className="flex flex-wrap gap-1 pt-1">
                {tbl.isView && (
                  <span className="px-1.5 py-0.5 rounded border bg-cyan-500/20 text-cyan-300 border-cyan-500/40 text-[10px] uppercase font-bold">
                    VIEW
                  </span>
                )}
                {tbl.operations.map((op) => (
                  <span key={op} className="px-1.5 py-0.5 rounded bg-slate-800 text-cyan-300 text-[10px] uppercase font-bold">
                    {op}
                  </span>
                ))}
                {tbl.selfOperations && tbl.selfOperations.length > 0 && (
                  <span
                    data-testid="inspector-self-op-badge"
                    className="px-1.5 py-0.5 rounded border bg-amber-500/20 text-amber-300 border-amber-500/40 text-[10px] font-bold"
                  >
                    ↻ Self-{tbl.selfOperations.map((o) => o.toUpperCase()).join('/')}
                  </span>
                )}
              </div>
            </div>

            <div className="space-y-1.5">
              <div className="text-[11px] font-semibold text-slate-400">
                SQL Steps Touching Table ({touchingNodes.length})
              </div>
              <div className="space-y-1">
                {touchingNodes.map((n) => {
                  const isDml =
                    n.kind === 'insert' ||
                    n.kind === 'update' ||
                    n.kind === 'delete' ||
                    n.kind === 'merge';
                  const isSelfStep =
                    isDml &&
                    matchesLineageTable(n.targetTable) &&
                    n.tables.some((t) => t.operation === 'read' && !t.isFilterOnly && matchesLineageTable(t));
                  return (
                    <button
                      key={n.id}
                      type="button"
                      onClick={() => requestJumpToLine(n.span.startLine, n.span.endLine)}
                      className={[
                        'w-full text-left px-2.5 py-1.5 rounded bg-slate-950 border flex items-center justify-between gap-2 cursor-pointer',
                        isSelfStep
                          ? 'border-amber-500/40 hover:border-amber-400/70'
                          : 'border-slate-800 hover:border-cyan-500/40',
                      ].join(' ')}
                    >
                      <span className="truncate text-slate-200">
                        <strong className="uppercase text-[10px] text-cyan-400 mr-1.5">{n.kind}</strong>
                        {n.label}
                      </span>
                      <span className="flex items-center gap-1.5 shrink-0">
                        {isSelfStep && (
                          <span
                            data-testid="step-self-badge"
                            className="px-1.5 py-0.2 rounded border bg-amber-500/20 text-amber-300 border-amber-500/40 text-[9px] font-bold"
                          >
                            ↻ SELF
                          </span>
                        )}
                        <span className="font-mono text-[10px] text-slate-400">L{n.span.startLine}</span>
                      </span>
                    </button>
                  );
                })}
              </div>
            </div>
          </div>
        </aside>
      );
    }
  }

  if (selectedLineageEdge && lineage) {
    const src = lineage.tables.find((t) => t.id === selectedLineageEdge.sourceTableId);
    const dst = lineage.tables.find((t) => t.id === selectedLineageEdge.targetTableId);
    const edgeKind = selectedLineageEdge.edgeKind ?? 'direct';
    const headerTitle =
      edgeKind === 'variableData'
        ? `Variable Data Flow (${selectedLineageEdge.operation})`
        : edgeKind === 'conditionGuard'
          ? `Condition Guard (${selectedLineageEdge.operation})`
          : `Data Flow (${selectedLineageEdge.operation})`;
    const headerClass =
      edgeKind === 'variableData'
        ? 'text-[10px] font-bold uppercase tracking-wider text-purple-400'
        : edgeKind === 'conditionGuard'
          ? 'text-[10px] font-bold uppercase tracking-wider text-amber-400'
          : 'text-[10px] font-bold uppercase tracking-wider text-emerald-400';
    const relatedNodes = selectedLineageEdge.sourceNodeIds
      .map((id) => document.nodes.find((n) => n.id === id))
      .filter((n): n is NonNullable<typeof n> => Boolean(n));

    return (
      <aside
        data-testid="inspector-panel"
        className="w-[360px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
      >
        <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className={headerClass}>{headerTitle}</div>
            <div className="text-sm font-semibold text-slate-100 truncate">
              {src?.tableName} → {dst?.tableName}
            </div>
          </div>
          <button
            type="button"
            onClick={() => selectLineageTable(null)}
            className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>
        <div className="p-3.5 space-y-3 overflow-y-auto text-xs flex-1">
          {selectedLineageEdge.viaVariables && selectedLineageEdge.viaVariables.length > 0 && (
            <div className="space-y-1.5">
              <div className="text-[11px] font-semibold text-slate-400">Via Variables</div>
              <div className="flex flex-wrap gap-1.5">
                {selectedLineageEdge.viaVariables.map((v) => (
                  <span
                    key={v}
                    data-testid="inspector-via-var"
                    className={[
                      'px-2 py-0.5 rounded font-mono text-[11px] border',
                      edgeKind === 'conditionGuard'
                        ? 'bg-amber-500/15 text-amber-300 border-amber-500/35'
                        : 'bg-purple-500/15 text-purple-300 border-purple-500/35',
                    ].join(' ')}
                  >
                    {v}
                  </span>
                ))}
              </div>
            </div>
          )}

          <div className="space-y-1.5">
            <div className="text-[11px] font-semibold text-slate-400">
              Occurrences ({selectedLineageEdge.lineNumbers.length})
            </div>
            <div className="flex flex-wrap gap-1.5">
              {selectedLineageEdge.lineNumbers.map((line) => (
                <button
                  key={line}
                  type="button"
                  onClick={() => requestJumpToLine(line, line)}
                  className="px-2 py-1 rounded bg-cyan-500/15 hover:bg-cyan-500/25 text-cyan-300 border border-cyan-500/30 font-mono cursor-pointer"
                >
                  L{line}
                </button>
              ))}
            </div>
          </div>

          {relatedNodes.length > 0 && (
            <div className="space-y-1.5">
              <div className="text-[11px] font-semibold text-slate-400">
                Related SQL Steps ({relatedNodes.length})
              </div>
              <div className="space-y-1">
                {relatedNodes.map((n) => (
                  <button
                    key={n.id}
                    type="button"
                    onClick={() => requestJumpToLine(n.span.startLine, n.span.endLine)}
                    className="w-full text-left px-2.5 py-1.5 rounded bg-slate-950 border border-slate-800 hover:border-cyan-500/40 flex items-center justify-between gap-2 cursor-pointer"
                  >
                    <span className="truncate text-slate-200">
                      <strong className="uppercase text-[10px] text-cyan-400 mr-1.5">{n.kind}</strong>
                      {n.label}
                    </span>
                    <span className="font-mono text-[10px] text-slate-400 shrink-0">
                      L{n.span.startLine}
                    </span>
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>
      </aside>
    );
  }

  const joinGraph = document.joinGraph ?? null;

  if (selectedJoinProjection && joinGraph) {
    const q = projFilter.trim().toLowerCase();
    const filteredCols = q
      ? selectedJoinProjection.columns.filter(
          (c) =>
            c.outputName.toLowerCase().includes(q) ||
            c.expression.toLowerCase().includes(q) ||
            (c.sourceTable ?? '').toLowerCase().includes(q) ||
            (c.sourceColumn ?? '').toLowerCase().includes(q)
        )
      : selectedJoinProjection.columns;

    return (
      <aside
        data-testid="inspector-panel"
        className="w-[360px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
      >
        <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className="flex items-center gap-1.5 text-[10px] font-bold uppercase tracking-wider text-cyan-400">
              <Eye className="w-3 h-3" />
              <span>
                {selectedJoinProjection.operationKind === 'insert'
                  ? `INSERT TARGET COLUMNS (${selectedJoinProjection.columns.length})`
                  : selectedJoinProjection.operationKind === 'update'
                    ? `UPDATE SET ASSIGNMENTS (${selectedJoinProjection.columns.length})`
                    : selectedJoinProjection.operationKind === 'delete'
                      ? 'DELETE TARGET'
                      : selectedJoinProjection.operationKind === 'merge'
                        ? 'MERGE TARGET'
                        : `VIEW SELECT OUTPUT (${selectedJoinProjection.columns.length})`}
              </span>
            </div>
            <div className="text-sm font-semibold text-slate-100 truncate">
              {selectedJoinProjection.viewName}
            </div>
          </div>
          <button
            type="button"
            onClick={() => selectJoinProjection(null)}
            className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <div className="p-3.5 space-y-2.5 overflow-y-auto text-xs flex-1">
          {selectedJoinProjection.columns.length > 6 && (
            <div className="relative">
              <Search className="w-3.5 h-3.5 text-slate-500 absolute left-2.5 top-1/2 -translate-y-1/2 pointer-events-none" />
              <input
                type="text"
                value={projFilter}
                onChange={(e) => setProjFilter(e.target.value)}
                placeholder="Filter columns or source tables..."
                className="w-full pl-8 pr-2.5 py-1.5 rounded bg-slate-950 border border-slate-800 text-xs text-slate-200 placeholder-slate-500 focus:outline-none focus:border-cyan-500/60"
              />
            </div>
          )}

          <div className="space-y-1">
            {filteredCols.map((col, idx) => (
              <button
                key={`${col.outputName}-${idx}`}
                type="button"
                data-testid="projection-col-row"
                onClick={() => requestJumpToLine(col.line, col.line)}
                className="w-full text-left px-2.5 py-1.5 rounded bg-slate-950 border border-slate-800 hover:border-cyan-500/50 space-y-0.5 cursor-pointer"
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="font-mono font-semibold text-slate-100 truncate flex items-center gap-1">
                    <span className="text-slate-500 mr-0.5 text-[10px]">#{idx + 1}</span>
                    {col.outputName}
                    {col.isComputed && (
                      <span
                        title="Computed expression"
                        className="px-1 py-0.2 rounded bg-amber-500/15 text-amber-300 border border-amber-500/30 text-[9px] font-bold"
                      >
                        ƒ
                      </span>
                    )}
                  </span>
                  <div className="flex items-center gap-1.5 shrink-0">
                    {col.sourceTable && (
                      <span className="px-1.5 py-0.2 rounded bg-cyan-500/15 text-cyan-300 border border-cyan-500/30 font-mono text-[10px] max-w-[140px] truncate">
                        {col.sourceColumn ? `${col.sourceTable}.${col.sourceColumn}` : col.sourceTable}
                      </span>
                    )}
                    <span className="font-mono text-[10px] text-slate-400">L{col.line}</span>
                  </div>
                </div>
                {col.expression &&
                  col.expression.toLowerCase() !== col.outputName.toLowerCase() &&
                  col.expression.toLowerCase() !==
                    `${col.sourceTable ?? ''}.${col.sourceColumn ?? ''}`.toLowerCase() && (
                    <div className="text-[10px] font-mono text-slate-400 truncate" title={col.expression}>
                      {col.expression}
                    </div>
                  )}
              </button>
            ))}
          </div>
        </div>
      </aside>
    );
  }

  if (selectedJoinEdge && joinGraph) {
    const src = joinGraph.tables.find((t) => t.id === selectedJoinEdge.sourceTableId);
    const dst = joinGraph.tables.find((t) => t.id === selectedJoinEdge.targetTableId);
    const joinLabel =
      selectedJoinEdge.joinKind === 'left' && selectedJoinEdge.isOracleOuterPlus
        ? 'LEFT JOIN (+)'
        : `${selectedJoinEdge.joinKind.toUpperCase()} JOIN`;
    const srcAlias = src?.aliases[0] ?? src?.tableName ?? '';
    const dstAlias = dst?.aliases[0] ?? dst?.tableName ?? '';

    return (
      <aside
        data-testid="inspector-panel"
        className="w-[360px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
      >
        <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className="text-[10px] font-bold uppercase tracking-wider text-amber-400">
              {joinLabel}
            </div>
            <div className="text-sm font-semibold text-slate-100 truncate">
              {src?.tableName} → {dst?.tableName}
            </div>
          </div>
          <button
            type="button"
            onClick={() => selectJoinTable(null)}
            className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>
        <div className="p-3.5 space-y-3 overflow-y-auto text-xs flex-1">
          <div className="p-2.5 rounded-lg bg-slate-950 border border-slate-800 space-y-1 font-mono text-[11px]">
            <div className="text-slate-300">
              {src?.fullName} {srcAlias && <span className="text-amber-300">({srcAlias})</span>}
            </div>
            <div className="text-slate-500">↳ {joinLabel}</div>
            <div className="text-slate-300">
              {dst?.fullName} {dstAlias && <span className="text-amber-300">({dstAlias})</span>}
            </div>
          </div>

          <div className="space-y-1.5">
            <div className="text-[11px] font-semibold text-slate-400">
              Join Key Conditions ({selectedJoinEdge.columnPairs.length})
            </div>
            {selectedJoinEdge.columnPairs.length === 0 ? (
              <div className="text-slate-500 italic">No explicit equality key columns detected.</div>
            ) : (
              <div className="space-y-1">
                {selectedJoinEdge.columnPairs.map((pair, idx) => (
                  <button
                    key={`${pair.leftColumn}-${pair.rightColumn}-${idx}`}
                    type="button"
                    onClick={() => requestJumpToLine(pair.line, pair.line)}
                    className="w-full text-left px-2.5 py-1.5 rounded bg-slate-950 border border-slate-800 hover:border-amber-500/50 flex items-center justify-between gap-2 font-mono cursor-pointer"
                  >
                    <span className="truncate text-slate-200">
                      {srcAlias ? `${srcAlias}.` : ''}{pair.leftColumn} = {dstAlias ? `${dstAlias}.` : ''}{pair.rightColumn}
                    </span>
                    <span className="text-[10px] text-amber-300 shrink-0">L{pair.line}</span>
                  </button>
                ))}
              </div>
            )}
          </div>
        </div>
      </aside>
    );
  }

  if (selectedJoinTableId && joinGraph) {
    const tbl = joinGraph.tables.find((t) => t.id === selectedJoinTableId);
    if (tbl) {
      const relatedEdges = joinGraph.edges.filter(
        (e) => e.sourceTableId === tbl.id || e.targetTableId === tbl.id
      );
      return (
        <aside
          data-testid="inspector-panel"
          className="w-[360px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
        >
          <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
            <div className="min-w-0">
              <div className="flex items-center gap-1.5">
                <div className="text-[10px] font-bold uppercase tracking-wider text-amber-400">
                  Joined Table
                </div>
                {tbl.dmlOperations?.map((op) => (
                  <span
                    key={op}
                    className="px-1.5 py-0.2 rounded bg-sky-500/20 text-sky-200 border border-sky-400/40 text-[9px] font-bold uppercase"
                  >
                    {op} TARGET
                  </span>
                ))}
                {tbl.isFilterOnly && (
                  <span className="px-1.5 py-0.2 rounded bg-purple-500/20 text-purple-200 border border-purple-400/40 text-[9px] font-bold">
                    FILTER SUBQUERY
                  </span>
                )}
              </div>
              <div className="text-sm font-semibold text-slate-100 truncate" title={tbl.fullName}>
                {tbl.tableName}
              </div>
            </div>
            <button
              type="button"
              onClick={() => selectJoinTable(null)}
              className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
          <div className="p-3.5 space-y-3 overflow-y-auto text-xs flex-1">
            <div className="p-2.5 rounded-lg bg-slate-950 border border-slate-800 space-y-1">
              <div className="text-[11px] text-slate-400">Full Name</div>
              <div className="font-mono text-slate-100 break-all">{tbl.fullName}</div>
              {tbl.aliases.length > 0 && (
                <div className="flex flex-wrap gap-1 pt-1">
                  {tbl.aliases.map((a) => (
                    <span
                      key={a}
                      className="px-1.5 py-0.5 rounded bg-amber-500/15 text-amber-300 border border-amber-500/30 font-mono text-[10px]"
                    >
                      alias: {a}
                    </span>
                  ))}
                </div>
              )}
            </div>

            {(tbl.selectedColumnMappings?.length || tbl.selectedColumns?.length) ? (
              <div className="space-y-1.5">
                <div className="text-[11px] font-semibold text-slate-400">
                  Selected Columns ({tbl.selectedColumnMappings?.length ?? tbl.selectedColumns?.length ?? 0})
                </div>
                <div className="flex flex-wrap gap-1">
                  {(tbl.selectedColumnMappings && tbl.selectedColumnMappings.length > 0
                    ? tbl.selectedColumnMappings
                    : (tbl.selectedColumns ?? []).map((col) => ({
                        sourceColumn: col,
                        outputName: null as string | null,
                        isComputed: false,
                      }))
                  ).map((m, idx) => {
                    const renamed =
                      m.outputName &&
                      m.outputName.toLowerCase() !== m.sourceColumn.toLowerCase();
                    return (
                      <span
                        key={`${m.sourceColumn}-${m.outputName ?? ''}-${idx}`}
                        className="px-1.5 py-0.5 rounded bg-cyan-500/15 text-cyan-300 border border-cyan-500/30 font-mono text-[10px]"
                      >
                        {renamed ? `${m.sourceColumn} → ${m.outputName}` : m.sourceColumn}
                        {m.isComputed ? ' ƒ' : ''}
                      </span>
                    );
                  })}
                </div>
              </div>
            ) : null}

            <div className="space-y-1.5">
              <div className="text-[11px] font-semibold text-slate-400">
                Join Connections ({relatedEdges.length})
              </div>
              <div className="space-y-1">
                {relatedEdges.map((edge) => {
                  const otherId = edge.sourceTableId === tbl.id ? edge.targetTableId : edge.sourceTableId;
                  const other = joinGraph.tables.find((t) => t.id === otherId);
                  const cols = edge.columnPairs.map((p) => `${p.leftColumn}=${p.rightColumn}`).join(', ');
                  const kindText =
                    edge.joinKind === 'left' && edge.isOracleOuterPlus
                      ? 'LEFT (+)'
                      : edge.joinKind.toUpperCase();
                  return (
                    <button
                      key={edge.id}
                      type="button"
                      onClick={() => selectJoinEdge(edge)}
                      className="w-full text-left px-2.5 py-1.5 rounded bg-slate-950 border border-slate-800 hover:border-amber-500/50 space-y-0.5 cursor-pointer"
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="font-semibold text-slate-200 truncate">
                          {edge.sourceTableId === tbl.id ? '→' : '←'} {other?.tableName}
                        </span>
                        <span className="text-[10px] font-bold text-amber-300 shrink-0">{kindText}</span>
                      </div>
                      {cols && <div className="text-[10px] font-mono text-slate-400 truncate">{cols}</div>}
                    </button>
                  );
                })}
              </div>
            </div>
          </div>
        </aside>
      );
    }
  }

  const selectedNode = selectedNodeId
    ? document.nodes.find((n) => n.id === selectedNodeId)
    : undefined;
  const selectedGroup = selectedGroupId
    ? document.groups.find((g) => g.id === selectedGroupId)
    : undefined;

  if (!selectedNode && !selectedGroup) return null;

  const copySql = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // Clipboard API may be unavailable in non-HTTPS contexts
    }
  };

  if (selectedGroup) {
    const childNodes = document.nodes.filter((n) => n.parentGroupId === selectedGroup.id);
    return (
      <aside
        data-testid="inspector-panel"
        className="w-[340px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
      >
        <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className="text-[10px] font-bold uppercase tracking-wider text-cyan-400">
              {selectedGroup.kind}
            </div>
            <div className="text-sm font-semibold text-slate-100 truncate">{selectedGroup.title}</div>
          </div>
          <button
            type="button"
            onClick={() => selectNode(null, false)}
            className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <div className="p-3.5 space-y-3 overflow-y-auto text-xs">
          <div className="flex items-center justify-between">
            <span className="font-mono text-slate-400">
              Lines {selectedGroup.span.startLine}–{selectedGroup.span.endLine}
            </span>
            <button
              type="button"
              onClick={() => requestJumpToLine(selectedGroup.span.startLine, selectedGroup.span.endLine)}
              className="flex items-center gap-1 px-2 py-1 rounded bg-cyan-500/15 hover:bg-cyan-500/25 text-cyan-300 border border-cyan-500/30 cursor-pointer"
            >
              <ArrowUpRight className="w-3.5 h-3.5" />
              Jump to SQL
            </button>
          </div>
          <div className="p-2.5 rounded-lg bg-slate-950 border border-slate-800 text-slate-300">
            Contains <strong className="text-white">{childNodes.length}</strong> direct step(s).
          </div>
        </div>
      </aside>
    );
  }

  if (!selectedNode) return null;

  return (
    <aside
      data-testid="inspector-panel"
      className="w-[360px] shrink-0 h-full bg-slate-900 border-l border-slate-800 flex flex-col overflow-hidden"
    >
      <div className="px-3.5 py-2.5 border-b border-slate-800 flex items-center justify-between gap-2">
        <div className="min-w-0">
          <div className="text-[10px] font-bold uppercase tracking-wider text-cyan-400">
            {selectedNode.kind}
          </div>
          <div className="text-sm font-semibold text-slate-100 truncate" title={selectedNode.label}>
            {selectedNode.label}
          </div>
        </div>
        <button
          type="button"
          onClick={() => selectNode(null, false)}
          className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
        >
          <X className="w-4 h-4" />
        </button>
      </div>

      <div className="p-3.5 space-y-3.5 overflow-y-auto text-xs flex-1">
        <div className="flex items-center justify-between gap-2">
          <span className="font-mono text-slate-400">
            Lines {selectedNode.span.startLine}–{selectedNode.span.endLine}
          </span>
          <div className="flex items-center gap-1.5">
            {joinGraph &&
              (joinGraph.branches?.some(
                (b) => b.nodeId === selectedNode.id || b.id === `stmt_${selectedNode.id}`
              ) ||
                (!joinGraph.branches &&
                  joinGraph.edges.length > 0 &&
                  (selectedNode.details?.joins?.length ?? 0) > 0)) && (
                <button
                  type="button"
                  data-testid="btn-inspect-node-joins"
                  onClick={() => inspectNodeJoins(selectedNode.id)}
                  className="flex items-center gap-1 px-2 py-1 rounded bg-amber-500/15 hover:bg-amber-500/25 text-amber-300 border border-amber-500/35 cursor-pointer"
                >
                  <Link2 className="w-3.5 h-3.5" />
                  View Joins
                </button>
              )}
            <button
              type="button"
              onClick={() => requestJumpToLine(selectedNode.span.startLine, selectedNode.span.endLine)}
              className="flex items-center gap-1 px-2 py-1 rounded bg-cyan-500/15 hover:bg-cyan-500/25 text-cyan-300 border border-cyan-500/30 cursor-pointer"
            >
              <ArrowUpRight className="w-3.5 h-3.5" />
              Jump to SQL
            </button>
          </div>
        </div>

        {selectedNode.leadingComment && (
          <div className="p-2.5 rounded-lg bg-slate-950/80 border border-slate-800 space-y-1">
            <div className="flex items-center gap-1.5 text-[11px] font-semibold text-slate-400">
              <MessageSquareText className="w-3.5 h-3.5 text-cyan-400" />
              Comment
            </div>
            <div className="text-slate-200 leading-relaxed">{selectedNode.leadingComment}</div>
          </div>
        )}

        {selectedNode.details?.isDynamicSql && (
          <div className="p-2.5 rounded-lg bg-amber-950/60 border border-amber-500/50 text-amber-200 flex items-start gap-2">
            <AlertTriangle className="w-4 h-4 text-amber-400 shrink-0 mt-0.5" />
            <div>
              <strong>Dynamic SQL detected:</strong> Execution target is built dynamically at runtime and cannot be statically expanded.
            </div>
          </div>
        )}

        {selectedNode.targetTable && (
          <div className="p-2.5 rounded-lg bg-slate-950 border border-slate-800 space-y-1.5">
            <div className="flex items-center justify-between">
              <span className="text-[11px] font-semibold text-slate-400 flex items-center gap-1.5">
                <Database className="w-3.5 h-3.5 text-emerald-400" />
                Target Table
              </span>
              <span className="px-1.5 py-0.5 rounded text-[10px] font-bold uppercase bg-emerald-500/20 text-emerald-300">
                {selectedNode.targetTable.operation}
              </span>
            </div>
            <div className="font-mono text-slate-100 break-all">{selectedNode.targetTable.fullName}</div>
            {(selectedNode.targetTable.server || selectedNode.targetTable.database) && (
              <div className="flex flex-wrap gap-1.5 pt-1">
                {selectedNode.targetTable.server && (
                  <button
                    type="button"
                    onClick={() =>
                      setFocusedEntity({ type: 'server', value: selectedNode.targetTable!.server! })
                    }
                    className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-indigo-500/20 hover:bg-indigo-500/30 text-indigo-300 border border-indigo-500/30 text-[10px] cursor-pointer"
                  >
                    <Server className="w-3 h-3" />
                    {selectedNode.targetTable.server}
                  </button>
                )}
                {selectedNode.targetTable.database && (
                  <span className="px-1.5 py-0.5 rounded bg-slate-800 text-slate-300 text-[10px]">
                    DB: {selectedNode.targetTable.database}
                  </span>
                )}
              </div>
            )}
          </div>
        )}

        {selectedNode.tables.length > 0 && (
          <div className="space-y-1.5">
            <div className="text-[11px] font-semibold text-slate-400">
              Referenced Tables ({selectedNode.tables.length})
            </div>
            <div className="space-y-1">
              {selectedNode.tables.map((t, i) => (
                <div
                  key={`${t.operation}-${t.fullName}-${i}`}
                  onClick={() => setFocusedEntity({ type: 'table', value: t.tableName })}
                  className="px-2.5 py-1.5 rounded bg-slate-950 border border-slate-800 hover:border-cyan-500/40 flex items-center justify-between gap-2 cursor-pointer"
                >
                  <div className="min-w-0">
                    <div className="font-mono text-slate-200 truncate" title={t.fullName}>
                      {t.fullName}
                    </div>
                    <div className="flex items-center gap-1 mt-0.5">
                      {t.isVirtualTriggerTable && (
                        <span className="px-1 py-0.2 rounded bg-fuchsia-500/20 text-fuchsia-300 text-[9px] font-bold">
                          VIRTUAL
                        </span>
                      )}
                      {t.isTempTable && (
                        <span className="px-1 py-0.2 rounded bg-amber-500/20 text-amber-300 text-[9px] font-bold">
                          #TEMP
                        </span>
                      )}
                      {t.isCte && (
                        <span className="px-1 py-0.2 rounded bg-cyan-500/20 text-cyan-300 text-[9px] font-bold">
                          CTE
                        </span>
                      )}
                      {t.alias && <span className="text-[10px] text-slate-500">as {t.alias}</span>}
                    </div>
                  </div>
                  <span className="px-1.5 py-0.5 rounded bg-slate-800 text-slate-300 text-[10px] uppercase shrink-0">
                    {t.operation}
                  </span>
                </div>
              ))}
            </div>
          </div>
        )}

        {selectedNode.details && selectedNode.details.joins.length > 0 && (
          <div className="space-y-1">
            <div className="text-[11px] font-semibold text-slate-400">Joins</div>
            <div className="space-y-1">
              {selectedNode.details.joins.map((j, idx) => (
                <div
                  key={idx}
                  className="px-2 py-1 rounded bg-slate-950 border border-slate-800 font-mono text-[11px] text-slate-300 break-words"
                >
                  {j}
                </div>
              ))}
            </div>
          </div>
        )}

        {selectedNode.details?.whereSummary && (
          <div className="space-y-1">
            <div className="text-[11px] font-semibold text-slate-400">WHERE Condition</div>
            <div className="p-2 rounded bg-slate-950 border border-slate-800 font-mono text-[11px] text-amber-200/90 break-words">
              {selectedNode.details.whereSummary}
            </div>
          </div>
        )}

        <div className="space-y-1.5">
          <div className="flex items-center justify-between">
            <span className="text-[11px] font-semibold text-slate-400">SQL Snippet</span>
            <button
              type="button"
              onClick={() => void copySql(selectedNode.sqlSnippet)}
              className="flex items-center gap-1 px-2 py-0.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 text-[11px] cursor-pointer"
            >
              {copied ? <Check className="w-3 h-3 text-emerald-400" /> : <Copy className="w-3 h-3" />}
              {copied ? 'Copied' : 'Copy'}
            </button>
          </div>
          <pre className="p-2.5 rounded-lg bg-slate-950 border border-slate-800 font-mono text-[11px] text-slate-200 overflow-x-auto max-h-60 whitespace-pre-wrap break-words">
            {selectedNode.sqlSnippet}
          </pre>
        </div>
      </div>
    </aside>
  );
}
