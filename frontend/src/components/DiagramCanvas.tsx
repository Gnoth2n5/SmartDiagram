import { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowDown, ArrowRight, Eye, LayoutGrid } from 'lucide-react';
import {
  Background,
  BackgroundVariant,
  Controls,
  MiniMap,
  Panel,
  ReactFlow,
  type Edge,
  type Node,
  useReactFlow,
} from '@xyflow/react';
import { filterAndContractGraph } from '../layout/filterGraph';
import { expandCrossObjectLinks } from '../layout/expandLinks';
import { layoutFilteredGraph, type DiagramNodeData } from '../layout/elkLayout';
import { layoutLineageGraph, type LineageNodeData } from '../layout/lineageLayout';
import { layoutJoinGraph, type JoinNodeData } from '../layout/joinsLayout';
import { useDiagramStore } from '../store/useDiagramStore';
import type {
  CrossObjectLink,
  FlowGroup,
  FlowNode,
  JoinGraphEdge,
  LineageEdge,
} from '../types/flowGraph';
import { StatementNode } from './nodes/StatementNode';
import { DecisionNode } from './nodes/DecisionNode';
import { GroupContainerNode } from './nodes/GroupContainerNode';
import { TerminalNode } from './nodes/TerminalNode';
import { LineageClusterNode } from './nodes/LineageClusterNode';
import { LineageTableNode } from './nodes/LineageTableNode';
import { JoinTableNode } from './nodes/JoinTableNode';
import { JoinViewOutputNode } from './nodes/JoinViewOutputNode';
import { ElkRoutedEdge } from './edges/ElkRoutedEdge';

const nodeTypes = {
  statement: StatementNode,
  decision: DecisionNode,
  groupContainer: GroupContainerNode,
  terminal: TerminalNode,
  lineageCluster: LineageClusterNode,
  lineageTable: LineageTableNode,
  joinTable: JoinTableNode,
  joinViewOutput: JoinViewOutputNode,
};

const edgeTypes = {
  elkRouted: ElkRoutedEdge,
};

type AnyNodeData = DiagramNodeData | LineageNodeData | JoinNodeData;

export function DiagramCanvas({ fitTrigger }: { fitTrigger: number }) {
  const {
    document,
    activeTabId,
    workspaceResult,
    viewMode,
    flowLayoutMode,
    expandedLinkIds,
    breadcrumbStack,
    filters,
    showIndirectLineage,
    showFilterJoinSubqueries,
    selectedJoinBranchId,
    highlightedProjectionCol,
    collapsedGroupIds,
    focusedEntity,
    selectedNodeId,
    selectedGroupId,
    selectedLineageTableId,
    selectedJoinTableId,
    selectedJoinEdge,
    selectedJoinProjection,
    fitViewSeq,
    error,
    selectNode,
    selectGroup,
    selectLineageTable,
    selectLineageEdge,
    selectJoinTable,
    selectJoinEdge,
    selectJoinProjection,
    navigateBreadcrumb,
    setFlowLayoutMode,
    toggleIndirectLineage,
    toggleFilterJoinSubqueries,
    setSelectedJoinBranchId,
    setHighlightedProjectionCol,
    requestJumpToLine,
  } = useDiagramStore();

  const { fitView } = useReactFlow();
  const [rfNodes, setRfNodes] = useState<Node<AnyNodeData>[]>([]);
  const [rfEdges, setRfEdges] = useState<Edge[]>([]);
  const [layoutSeq, setLayoutSeq] = useState(0);
  const lastFittedKeyRef = useRef<string>('');
  const lastLayoutSeqRef = useRef(0);
  const lastFitTriggerRef = useRef(fitTrigger);
  const lastFitSeqRef = useRef(fitViewSeq);
  const prevExpandedRef = useRef<string[]>([]);
  const pendingFocusIdRef = useRef<string | null>(null);

  const activeLineage = useMemo(() => {
    if (!document) return workspaceResult?.globalLineage ?? null;
    return document.lineage ?? workspaceResult?.globalLineage ?? null;
  }, [document, workspaceResult]);

  const indirectEdgeCount = useMemo(
    () => activeLineage?.edges.filter((e) => e.edgeKind && e.edgeKind !== 'direct').length ?? 0,
    [activeLineage]
  );

  const linksByNodeId = useMemo(() => {
    const map = new Map<string, CrossObjectLink[]>();
    if (!workspaceResult) return map;
    for (const lnk of workspaceResult.links) {
      if (lnk.sourceFileId !== activeTabId) continue;
      const arr = map.get(lnk.sourceNodeId) ?? [];
      arr.push(lnk);
      map.set(lnk.sourceNodeId, arr);
    }
    return map;
  }, [workspaceResult, activeTabId]);

  const filtered = useMemo(() => {
    if (!document || viewMode !== 'execution') return null;
    const expandedDoc = expandCrossObjectLinks(document, activeTabId, workspaceResult, expandedLinkIds);
    return filterAndContractGraph(expandedDoc, filters, collapsedGroupIds);
  }, [document, activeTabId, workspaceResult, expandedLinkIds, viewMode, filters, collapsedGroupIds]);

  useEffect(() => {
    let cancelled = false;

    if (viewMode === 'lineage') {
      if (!activeLineage) {
        setRfNodes([]);
        setRfEdges([]);
        return;
      }

      void layoutLineageGraph(activeLineage, selectedLineageTableId, showIndirectLineage)
        .then(({ nodes, edges }) => {
          if (cancelled) return;
          setRfNodes(nodes as Node<AnyNodeData>[]);
          setRfEdges(edges);
          const fitKey = `lineage:${document?.objects[0]?.id ?? 'ws'}:${activeLineage.tables.length}`;
          if (lastFittedKeyRef.current !== fitKey) {
            lastFittedKeyRef.current = fitKey;
            setLayoutSeq((s) => s + 1);
          }
        })
        .catch((err) => {
          console.error('Lineage ELK layout failed:', err);
        });

      return () => {
        cancelled = true;
      };
    }

    if (viewMode === 'joins') {
      const joinGraph = document?.joinGraph;
      if (!joinGraph || joinGraph.tables.length === 0 || joinGraph.edges.length === 0) {
        setRfNodes([]);
        setRfEdges([]);
        return;
      }

      void layoutJoinGraph(joinGraph, selectedJoinTableId, selectedJoinEdge?.id ?? null, {
        showFilterSubqueries: showFilterJoinSubqueries,
        selectedBranchId: selectedJoinBranchId,
        highlightedProjectionCol,
        onOpenProjectionInspector: (proj) => selectJoinProjection(proj),
        onSelectProjectionColumn: (proj, col) => {
          if (col.sourceTable) {
            const match = joinGraph.tables.find(
              (t) => t.tableName.toLowerCase() === col.sourceTable!.toLowerCase()
            );
            if (match) {
              selectJoinTable(match.id);
              setHighlightedProjectionCol(col.outputName);
              requestJumpToLine(col.line, col.line);
              return;
            }
          }
          selectJoinProjection(proj);
          setHighlightedProjectionCol(col.outputName);
          requestJumpToLine(col.line, col.line);
        },
      })
        .then(({ nodes, edges }) => {
          if (cancelled) return;
          setRfNodes(nodes as Node<AnyNodeData>[]);
          setRfEdges(edges);
          const fitKey = `joins:${document?.objects[0]?.id ?? 'doc'}:${joinGraph.tables.length}:${joinGraph.edges.length}:${showFilterJoinSubqueries ? 'f1' : 'f0'}:${selectedJoinBranchId ?? 'all'}`;
          if (lastFittedKeyRef.current !== fitKey) {
            lastFittedKeyRef.current = fitKey;
            setLayoutSeq((s) => s + 1);
          }
        })
        .catch((err) => {
          console.error('Joins ELK layout failed:', err);
        });

      return () => {
        cancelled = true;
      };
    }

    if (!filtered) {
      setRfNodes([]);
      setRfEdges([]);
      return;
    }

    const nodeMatchesFocus = (node: FlowNode) => {
      if (!focusedEntity) return { isFocused: false, isDimmed: false };
      const matched =
        focusedEntity.type === 'table'
          ? node.tables.some((t) => t.tableName.toLowerCase() === focusedEntity.value.toLowerCase())
          : node.tables.some(
              (t) => (t.server ?? t.database ?? '').toLowerCase() === focusedEntity.value.toLowerCase()
            );
      return { isFocused: matched, isDimmed: !matched };
    };

    const groupMatchesFocus = (grp: FlowGroup) => {
      if (!focusedEntity || !document) return { isFocused: false, isDimmed: false };
      const childIds = new Set<string>([grp.id]);
      let changed = true;
      while (changed) {
        changed = false;
        for (const g of document.groups) {
          if (g.parentGroupId && childIds.has(g.parentGroupId) && !childIds.has(g.id)) {
            childIds.add(g.id);
            changed = true;
          }
        }
      }
      const hasMatch = document.nodes.some(
        (n) => n.parentGroupId && childIds.has(n.parentGroupId) && nodeMatchesFocus(n).isFocused
      );
      return { isFocused: hasMatch, isDimmed: !hasMatch };
    };

    void layoutFilteredGraph(
      filtered,
      collapsedGroupIds,
      nodeMatchesFocus,
      groupMatchesFocus,
      linksByNodeId,
      flowLayoutMode
    )
      .then(({ nodes, edges }) => {
        if (cancelled) return;
        setRfNodes(nodes as Node<AnyNodeData>[]);
        setRfEdges(edges);
        const fitKey = `exec:${document?.objects[0]?.id ?? 'doc'}:${document?.metrics.nodeCount ?? 0}:${expandedLinkIds.join(',')}:layout:${flowLayoutMode}`;
        if (lastFittedKeyRef.current !== fitKey) {
          lastFittedKeyRef.current = fitKey;
          setLayoutSeq((s) => s + 1);
        }
      })
      .catch((err) => {
        console.error('ELK layout failed:', err);
      });

    return () => {
      cancelled = true;
    };
  }, [
    viewMode,
    flowLayoutMode,
    activeLineage,
    selectedLineageTableId,
    showIndirectLineage,
    selectedJoinTableId,
    selectedJoinEdge,
    showFilterJoinSubqueries,
    selectedJoinBranchId,
    highlightedProjectionCol,
    filtered,
    collapsedGroupIds,
    focusedEntity,
    document,
    linksByNodeId,
    expandedLinkIds,
  ]);

  const displayNodes = useMemo(() => {
    if (viewMode !== 'execution') return rfNodes;
    return rfNodes.map((n) => {
      const isSelected = n.id === selectedNodeId || n.id === selectedGroupId;
      return n.selected === isSelected ? n : { ...n, selected: isSelected };
    });
  }, [rfNodes, viewMode, selectedNodeId, selectedGroupId]);

  useEffect(() => {
    const addedLink = expandedLinkIds.find((id) => !prevExpandedRef.current.includes(id));
    prevExpandedRef.current = expandedLinkIds;
    if (addedLink) {
      pendingFocusIdRef.current = `exp_${addedLink}__root`;
    }
  }, [expandedLinkIds]);

  useEffect(() => {
    if (rfNodes.length === 0) return;

    if (pendingFocusIdRef.current && viewMode === 'execution') {
      const targetId = pendingFocusIdRef.current;
      if (rfNodes.some((n) => n.id === targetId)) {
        pendingFocusIdRef.current = null;
        lastLayoutSeqRef.current = layoutSeq;
        lastFitTriggerRef.current = fitTrigger;
        lastFitSeqRef.current = fitViewSeq;
        const raf = requestAnimationFrame(() => {
          void fitView({ nodes: [{ id: targetId }], padding: 0.35, duration: 200 });
        });
        return () => cancelAnimationFrame(raf);
      }
      return;
    }

    const layoutChanged = lastLayoutSeqRef.current !== layoutSeq;
    const triggerChanged =
      lastFitTriggerRef.current !== fitTrigger || lastFitSeqRef.current !== fitViewSeq;
    lastLayoutSeqRef.current = layoutSeq;
    lastFitTriggerRef.current = fitTrigger;
    lastFitSeqRef.current = fitViewSeq;
    if (!layoutChanged && !triggerChanged) return;

    const raf = requestAnimationFrame(() => {
      void fitView({ padding: 0.2, duration: 150 });
    });
    return () => cancelAnimationFrame(raf);
  }, [layoutSeq, fitTrigger, fitViewSeq, fitView, rfNodes, viewMode]);

  return (
    <div className="h-full w-full flex flex-col relative bg-slate-950">
      {breadcrumbStack.length > 0 && (
        <div
          data-testid="breadcrumb-bar"
          className="h-8 shrink-0 px-3 bg-slate-900/95 border-b border-slate-800 flex items-center gap-1.5 text-xs overflow-x-auto"
        >
          {breadcrumbStack.map((item, idx) => {
            const isLast = idx === breadcrumbStack.length - 1;
            return (
              <div key={`${item.fileId}-${idx}`} className="flex items-center gap-1.5 shrink-0">
                {idx > 0 && <span className="text-slate-600">›</span>}
                <button
                  type="button"
                  disabled={isLast}
                  onClick={() => navigateBreadcrumb(idx)}
                  className={[
                    'px-1.5 py-0.5 rounded font-mono',
                    isLast
                      ? 'text-cyan-300 font-semibold bg-cyan-500/10 cursor-default'
                      : 'text-slate-300 hover:text-white hover:bg-slate-800 cursor-pointer',
                  ].join(' ')}
                >
                  {item.objectName}
                </button>
              </div>
            );
          })}
        </div>
      )}
      <div className="flex-1 min-h-0 relative">
      <ReactFlow
        nodes={displayNodes}
        edges={rfEdges}
        nodeTypes={nodeTypes}
        edgeTypes={edgeTypes}
        onNodeClick={(_, node) => {
          const data = node.data as AnyNodeData;
          if (data.itemType === 'lineageTable') {
            selectLineageTable(node.id);
          } else if (data.itemType === 'lineageCluster') {
            selectLineageTable(null);
          } else if (data.itemType === 'joinTable') {
            selectJoinTable(node.id);
          } else if (data.itemType === 'joinViewOutput') {
            selectJoinProjection(data.projection);
          } else if (data.itemType === 'group') {
            selectGroup(node.id, true);
          } else {
            selectNode(node.id, true);
          }
        }}
        onEdgeClick={(_, edge) => {
          const edgeData = edge.data as { lineageEdge?: LineageEdge; joinEdge?: JoinGraphEdge } | undefined;
          if (edgeData?.lineageEdge) {
            selectLineageEdge(edgeData.lineageEdge);
          } else if (edgeData?.joinEdge) {
            selectJoinEdge(edgeData.joinEdge);
          }
        }}
        onPaneClick={() => {
          selectNode(null, false);
          selectLineageTable(null);
          selectJoinTable(null);
        }}
        minZoom={0.04}
        maxZoom={2}
        proOptions={{ hideAttribution: true }}
      >
        <Background variant={BackgroundVariant.Dots} gap={20} size={1} color="#1e293b" />
        <Controls position="bottom-left" />
        <MiniMap
          position="bottom-right"
          pannable
          zoomable
          nodeColor={(node) => {
            const d = node.data as AnyNodeData | undefined;
            if (!d) return '#334155';
            if (d.itemType === 'lineageCluster') return '#1e1b4b';
            if (d.itemType === 'lineageTable') return '#0ea5e9';
            if (d.itemType === 'joinTable') return d.table.isFilterOnly ? '#c084fc' : '#f59e0b';
            if (d.itemType === 'joinViewOutput') return '#22d3ee';
            if (d.itemType === 'group') return '#1e293b';
            switch (d.flowNode.kind) {
              case 'insert':
                return '#10b981';
              case 'update':
                return '#0ea5e9';
              case 'delete':
                return '#f43f5e';
              case 'exec':
                return '#8b5cf6';
              case 'ifCondition':
              case 'whileCondition':
                return '#f59e0b';
              default:
                return '#64748b';
            }
          }}
        />
        <Panel position="top-right">
          {viewMode === 'execution' ? (
            <div className="px-2.5 py-1 rounded-md bg-slate-900/90 border border-slate-800 text-[11px] text-slate-300 flex items-center gap-3 shadow">
              <span className="flex items-center gap-1">
                <span className="w-2 h-2 rounded-full bg-emerald-400" /> INSERT
              </span>
              <span className="flex items-center gap-1">
                <span className="w-2 h-2 rounded-full bg-sky-400" /> UPDATE
              </span>
              <span className="flex items-center gap-1">
                <span className="w-2 h-2 rounded-full bg-rose-400" /> DELETE
              </span>
              <span className="flex items-center gap-1">
                <span className="w-2 h-2 rounded-full bg-amber-400" /> IF/WHILE
              </span>
              <span className="flex items-center gap-1">
                <span className="w-2 h-2 rounded-full bg-violet-400" /> EXEC
              </span>
              <span className="w-px h-3.5 bg-slate-700" />
              <div
                className="flex items-center rounded bg-slate-950 border border-slate-700 p-0.5 gap-0.5 text-[10px]"
                role="group"
                aria-label="Execution Flow layout mode"
              >
                <button
                  type="button"
                  data-testid="flow-layout-vertical"
                  aria-pressed={flowLayoutMode === 'vertical'}
                  onClick={() => setFlowLayoutMode('vertical')}
                  title="Vertical Top-to-Bottom layout"
                  className={[
                    'flex items-center gap-1 px-1.5 py-0.5 rounded cursor-pointer transition-colors',
                    flowLayoutMode === 'vertical'
                      ? 'bg-cyan-500/25 text-cyan-200 font-semibold'
                      : 'text-slate-400 hover:text-slate-200',
                  ].join(' ')}
                >
                  <ArrowDown className="w-3 h-3" />
                  Vertical
                </button>
                <button
                  type="button"
                  data-testid="flow-layout-compact"
                  aria-pressed={flowLayoutMode === 'compact'}
                  onClick={() => setFlowLayoutMode('compact')}
                  title="Compact Multi-Column Snake Grid layout"
                  className={[
                    'flex items-center gap-1 px-1.5 py-0.5 rounded cursor-pointer transition-colors',
                    flowLayoutMode === 'compact'
                      ? 'bg-cyan-500/25 text-cyan-200 font-semibold'
                      : 'text-slate-400 hover:text-slate-200',
                  ].join(' ')}
                >
                  <LayoutGrid className="w-3 h-3" />
                  Compact
                </button>
                <button
                  type="button"
                  data-testid="flow-layout-horizontal"
                  aria-pressed={flowLayoutMode === 'horizontal'}
                  onClick={() => setFlowLayoutMode('horizontal')}
                  title="Horizontal Left-to-Right layout"
                  className={[
                    'flex items-center gap-1 px-1.5 py-0.5 rounded cursor-pointer transition-colors',
                    flowLayoutMode === 'horizontal'
                      ? 'bg-cyan-500/25 text-cyan-200 font-semibold'
                      : 'text-slate-400 hover:text-slate-200',
                  ].join(' ')}
                >
                  <ArrowRight className="w-3 h-3" />
                  Horizontal
                </button>
              </div>
            </div>
          ) : viewMode === 'lineage' ? (
            <div className="px-2.5 py-1 rounded-md bg-slate-900/90 border border-slate-800 text-[11px] text-slate-300 flex items-center gap-3 shadow">
              <span className="font-semibold text-indigo-300">Data Lineage</span>
              <span className="text-slate-400">R Read</span>
              <span className="text-emerald-300">I Insert</span>
              <span className="text-sky-300">U Update</span>
              <span className="text-rose-300">D Delete</span>
              {indirectEdgeCount > 0 && (
                <button
                  type="button"
                  data-testid="toggle-indirect-lineage"
                  aria-pressed={showIndirectLineage}
                  onClick={toggleIndirectLineage}
                  title="Toggle variable & condition-guard indirect edges"
                  className={[
                    'px-2 py-0.5 rounded border text-[10px] font-semibold cursor-pointer transition-colors',
                    showIndirectLineage
                      ? 'bg-amber-500/20 text-amber-200 border-amber-500/50 hover:bg-amber-500/30'
                      : 'bg-slate-950 text-slate-500 border-slate-700 hover:text-slate-300',
                  ].join(' ')}
                >
                  ┄┄ Indirect ({indirectEdgeCount})
                </button>
              )}
            </div>
          ) : (
            <div className="px-2.5 py-1 rounded-md bg-slate-900/90 border border-slate-800 text-[11px] text-slate-300 flex flex-wrap items-center gap-2.5 shadow">
              <span className="font-semibold text-amber-300">Join Graph</span>
              <span className="text-sky-300">─── INNER</span>
              <span className="text-amber-300">┄┄ LEFT (+)</span>
              {(() => {
                const jg = document?.joinGraph;
                if (!jg) return null;
                const filterEdgeCount = jg.edges.filter((e) => e.isFilterSubquery).length;
                const branches = jg.branches ?? [];
                const hasDmlBranches = branches.some(
                  (b) => b.statementKind && b.statementKind !== 'view'
                );
                const proj = selectedJoinBranchId
                  ? jg.projections?.find((p) => p.branchId === selectedJoinBranchId) ??
                    jg.projections?.find((p) => !p.branchId) ??
                    null
                  : jg.projections &&
                      jg.projections.length > 0 &&
                      (jg.projections.length === 1 ||
                        !jg.projections[0].operationKind ||
                        jg.projections[0].operationKind === 'view' ||
                        jg.projections[0].operationKind === 'select')
                    ? jg.projections[0]
                    : null;
                const activeProj =
                  proj &&
                  selectedJoinProjection?.viewName === proj.viewName &&
                  selectedJoinProjection?.startLine === proj.startLine;
                const projOp = proj?.operationKind;
                const projBtnLabel = proj
                  ? projOp === 'insert'
                    ? `INSERT: ${proj.targetTableName ?? proj.viewName} (${proj.columns.length} cols)`
                    : projOp === 'update'
                      ? `UPDATE SET: ${proj.targetTableName ?? proj.viewName} (${proj.columns.length} cols)`
                      : projOp === 'delete'
                        ? `DELETE: ${proj.targetTableName ?? proj.viewName}`
                        : projOp === 'merge'
                          ? `MERGE: ${proj.targetTableName ?? proj.viewName}`
                          : `SELECT: ${proj.viewName} (${proj.columns.length} cols)`
                  : '';
                return (
                  <>
                    {branches.length > 1 && (
                      <select
                        data-testid="join-branch-select"
                        value={selectedJoinBranchId ?? ''}
                        onChange={(e) => setSelectedJoinBranchId(e.target.value || null)}
                        className={[
                          'bg-slate-950 border border-slate-700 rounded px-1.5 py-0.5 text-[10px] text-slate-200 focus:outline-none focus:border-amber-400',
                          hasDmlBranches ? 'max-w-[260px]' : 'max-w-[175px]',
                        ].join(' ')}
                      >
                        <option value="">
                          {hasDmlBranches
                            ? `All Statements (${branches.length})`
                            : `All Branches (${branches.length})`}
                        </option>
                        {branches.map((b) => (
                          <option key={b.id} value={b.id}>
                            {b.label} ({b.tableCount} tbl)
                          </option>
                        ))}
                      </select>
                    )}
                    {filterEdgeCount > 0 && (
                      <button
                        type="button"
                        data-testid="toggle-filter-joins"
                        aria-pressed={showFilterJoinSubqueries}
                        onClick={toggleFilterJoinSubqueries}
                        title="Toggle tables referenced only in WHERE EXISTS / NOT EXISTS"
                        className={[
                          'px-2 py-0.5 rounded border text-[10px] font-semibold cursor-pointer transition-colors',
                          showFilterJoinSubqueries
                            ? 'bg-purple-500/25 text-purple-200 border-purple-400/60 hover:bg-purple-500/35'
                            : 'bg-slate-950 text-slate-400 border-slate-700 hover:text-purple-200',
                        ].join(' ')}
                      >
                        NOT EXISTS ({filterEdgeCount})
                      </button>
                    )}
                    {proj && (projOp !== 'delete' || proj.columns.length > 0) && (
                      <button
                        type="button"
                        data-testid="btn-view-projection"
                        onClick={() => selectJoinProjection(activeProj ? null : proj)}
                        title={`Inspect columns for ${proj.viewName}`}
                        className={[
                          'flex items-center gap-1 px-2 py-0.5 rounded border text-[10px] font-semibold cursor-pointer transition-colors',
                          activeProj
                            ? 'bg-cyan-500/25 text-cyan-200 border-cyan-400'
                            : 'bg-cyan-500/15 text-cyan-300 border-cyan-500/40 hover:bg-cyan-500/25',
                        ].join(' ')}
                      >
                        <Eye className="w-3 h-3" />
                        <span>{projBtnLabel}</span>
                      </button>
                    )}
                  </>
                );
              })()}
            </div>
          )}
        </Panel>
      </ReactFlow>

      {error && (
        <div className="absolute top-12 left-4 right-4 z-20 px-3 py-2 rounded-lg bg-rose-950/90 border border-rose-500/60 text-xs text-rose-200">
          {error}
        </div>
      )}

      {!error && document && rfNodes.length === 0 && (
        <div className="absolute inset-0 flex items-center justify-center pointer-events-none">
          <div className="px-4 py-3 rounded-xl bg-slate-900/90 border border-slate-800 text-sm text-slate-400">
            {viewMode === 'lineage'
              ? 'No table data flow detected in this script.'
              : viewMode === 'joins'
                ? 'No table JOIN relationships detected in this script.'
                : 'Paste or write SQL on the left to visualize the execution flow.'}
          </div>
        </div>
      )}
      </div>
    </div>
  );
}
