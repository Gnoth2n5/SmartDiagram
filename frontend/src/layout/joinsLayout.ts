import ELK, { type ElkExtendedEdge, type ElkNode } from 'elkjs/lib/elk-api.js';
import elkWorkerUrl from 'elkjs/lib/elk-worker.min.js?url';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import type {
  JoinEdgeKind,
  JoinGraph,
  JoinGraphEdge,
  JoinTableNode,
  SelectedColumnInfo,
  ViewProjectionSummary,
} from '../types/flowGraph';
import type { ElkPoint } from '../components/edges/ElkRoutedEdge';

const elk = new ELK({ workerUrl: elkWorkerUrl });

export const VIEW_OUTPUT_NODE_ID = '__view_output__';

export interface JoinTableNodeData extends Record<string, unknown> {
  itemType: 'joinTable';
  table: JoinTableNode;
  isFocused: boolean;
  isDimmed: boolean;
  activeDmlOp?: 'insert' | 'update' | 'delete' | 'merge' | null;
}

export interface JoinViewOutputNodeData extends Record<string, unknown> {
  itemType: 'joinViewOutput';
  projection: ViewProjectionSummary;
  highlightedCol: string | null;
  isDimmed: boolean;
  onOpenInspector?: (proj: ViewProjectionSummary) => void;
  onSelectColumn?: (proj: ViewProjectionSummary, col: SelectedColumnInfo) => void;
}

export type JoinNodeData = JoinTableNodeData | JoinViewOutputNodeData;

export interface LayoutJoinOptions {
  showFilterSubqueries: boolean;
  selectedBranchId: string | null;
  highlightedProjectionCol: string | null;
  onOpenProjectionInspector?: (proj: ViewProjectionSummary) => void;
  onSelectProjectionColumn?: (proj: ViewProjectionSummary, col: SelectedColumnInfo) => void;
}

function joinEdgeStyle(
  kind: JoinEdgeKind,
  isPlus: boolean,
  isFilterSubquery?: boolean
): { stroke: string; label: string; dashed: boolean } {
  if (isFilterSubquery) {
    return { stroke: '#c084fc', label: 'NOT EXISTS', dashed: true };
  }
  switch (kind) {
    case 'left':
      return { stroke: '#f59e0b', label: isPlus ? 'LEFT (+)' : 'LEFT', dashed: true };
    case 'right':
      return { stroke: '#f59e0b', label: isPlus ? 'RIGHT (+)' : 'RIGHT', dashed: true };
    case 'full':
      return { stroke: '#a855f7', label: 'FULL', dashed: true };
    case 'cross':
      return { stroke: '#94a3b8', label: 'CROSS', dashed: true };
    default:
      return { stroke: '#38bdf8', label: 'INNER', dashed: false };
  }
}

function formatEdgeLabel(edge: JoinGraphEdge): string {
  const st = joinEdgeStyle(edge.joinKind, edge.isOracleOuterPlus, edge.isFilterSubquery);
  if (edge.columnPairs.length === 0) {
    return st.label;
  }

  const keys = edge.columnPairs.slice(0, 2).map((p) =>
    p.leftColumn.toLowerCase() === p.rightColumn.toLowerCase()
      ? p.leftColumn
      : `${p.leftColumn}=${p.rightColumn}`
  );
  const extra = edge.columnPairs.length > 2 ? ` (+${edge.columnPairs.length - 2})` : '';
  return `${st.label} · ${keys.join(', ')}${extra}`;
}

export async function layoutJoinGraph(
  joinGraph: JoinGraph,
  selectedTableId: string | null,
  selectedEdgeId: string | null,
  options: LayoutJoinOptions
): Promise<{ nodes: Node<JoinNodeData>[]; edges: Edge[] }> {
  let visibleEdges = options.showFilterSubqueries
    ? joinGraph.edges
    : joinGraph.edges.filter((e) => !e.isFilterSubquery);

  if (options.selectedBranchId) {
    visibleEdges = visibleEdges.filter((e) => e.branchIds?.includes(options.selectedBranchId!));
  }

  const activeEdgeTableIds = new Set<string>();
  for (const e of visibleEdges) {
    activeEdgeTableIds.add(e.sourceTableId);
    activeEdgeTableIds.add(e.targetTableId);
  }

  const visibleTables = joinGraph.tables.filter((t) => {
    if (!options.showFilterSubqueries && t.isFilterOnly) return false;
    if (options.selectedBranchId) {
      return Boolean(t.branchIds?.includes(options.selectedBranchId!)) || activeEdgeTableIds.has(t.id);
    }
    return true;
  });

  if (visibleTables.length === 0) {
    return { nodes: [], edges: [] };
  }

  let primaryProjection: ViewProjectionSummary | null = null;
  if (options.selectedBranchId) {
    primaryProjection =
      joinGraph.projections?.find((p) => p.branchId === options.selectedBranchId) ??
      joinGraph.projections?.find((p) => !p.branchId) ??
      null;
  } else if (joinGraph.projections && joinGraph.projections.length > 0) {
    const first = joinGraph.projections[0];
    if (
      joinGraph.projections.length === 1 ||
      !first.operationKind ||
      first.operationKind === 'view' ||
      first.operationKind === 'select'
    ) {
      primaryProjection = first;
    }
  }

  const showOutputCard =
    primaryProjection !== null &&
    (primaryProjection.operationKind !== 'delete' || primaryProjection.columns.length > 0);

  // Map contributing source tables -> output / target columns
  const colsBySourceTable = new Map<string, SelectedColumnInfo[]>();
  if (showOutputCard && primaryProjection) {
    for (const c of primaryProjection.columns) {
      if (!c.sourceTable) continue;
      const key = c.sourceTable.toLowerCase();
      const arr = colsBySourceTable.get(key) ?? [];
      arr.push(c);
      colsBySourceTable.set(key, arr);
    }
  }

  const connectedIds = new Set<string>();
  if (selectedTableId) {
    connectedIds.add(selectedTableId);
    for (const e of visibleEdges) {
      if (e.sourceTableId === selectedTableId || e.targetTableId === selectedTableId) {
        connectedIds.add(e.sourceTableId);
        connectedIds.add(e.targetTableId);
      }
    }
    const selTbl = visibleTables.find((t) => t.id === selectedTableId);
    if (
      selTbl &&
      showOutputCard &&
      primaryProjection &&
      !selTbl.isFilterOnly &&
      (colsBySourceTable.has(selTbl.tableName.toLowerCase()) ||
        (selTbl.selectedColumns?.length ?? 0) > 0 ||
        primaryProjection.operationKind === 'insert')
    ) {
      connectedIds.add(VIEW_OUTPUT_NODE_ID);
    }
  } else if (selectedEdgeId) {
    const edge = visibleEdges.find((e) => e.id === selectedEdgeId);
    if (edge) {
      connectedIds.add(edge.sourceTableId);
      connectedIds.add(edge.targetTableId);
    }
  }

  const tableLookup = new Map(visibleTables.map((t) => [t.id, t]));
  const nodeDims = new Map<string, { width: number; height: number }>();

  const elkNodes: ElkNode[] = visibleTables.map((tbl) => {
    const visibleKeys = Math.min(tbl.joinColumns.length, 5);
    const selCount =
      tbl.selectedColumnMappings?.length ?? tbl.selectedColumns?.length ?? 0;
    const visibleSel = Math.min(selCount, 5);
    const selHeight = visibleSel > 0 ? 10 + visibleSel * 16 + (selCount > 5 ? 14 : 0) : 0;
    const height = Math.max(
      68,
      46 + Math.max(1, visibleKeys) * 19 + (tbl.joinColumns.length > 5 ? 16 : 0) + selHeight
    );
    const width = 265;
    nodeDims.set(tbl.id, { width, height });
    return { id: tbl.id, width, height };
  });

  const projectionLinks: Array<{ table: JoinTableNode; cols: SelectedColumnInfo[] }> = [];
  if (showOutputCard && primaryProjection) {
    for (const tbl of visibleTables) {
      if (tbl.isFilterOnly) continue;
      const matchedCols = colsBySourceTable.get(tbl.tableName.toLowerCase()) ?? [];
      if (matchedCols.length > 0 || (tbl.selectedColumns?.length ?? 0) > 0) {
        projectionLinks.push({ table: tbl, cols: matchedCols });
      }
    }

    // For INSERT INTO target SELECT * / computed expressions without table prefixes, connect all non-filter tables
    if (projectionLinks.length === 0 && primaryProjection.operationKind === 'insert') {
      for (const tbl of visibleTables) {
        if (!tbl.isFilterOnly) {
          projectionLinks.push({ table: tbl, cols: [] });
        }
      }
    }

    const visibleProjRows = Math.max(1, Math.min(primaryProjection.columns.length, 12));
    const projFooterHeight = primaryProjection.columns.length > 12 ? 26 : 8;
    const projWidth = 315;
    const projHeight = 42 + visibleProjRows * 21 + projFooterHeight;
    nodeDims.set(VIEW_OUTPUT_NODE_ID, { width: projWidth, height: projHeight });
    elkNodes.push({ id: VIEW_OUTPUT_NODE_ID, width: projWidth, height: projHeight });
  }

  const validIds = new Set(visibleTables.map((t) => t.id));
  const elkEdges: ElkExtendedEdge[] = visibleEdges
    .filter((e) => validIds.has(e.sourceTableId) && validIds.has(e.targetTableId))
    .map((e) => ({
      id: e.id,
      sources: [e.sourceTableId],
      targets: [e.targetTableId],
    }));

  for (const link of projectionLinks) {
    elkEdges.push({
      id: `__proj_${link.table.id}`,
      sources: [link.table.id],
      targets: [VIEW_OUTPUT_NODE_ID],
    });
  }

  const rootGraph: ElkNode = {
    id: 'joins-root',
    layoutOptions: {
      'elk.algorithm': 'layered',
      'elk.direction': 'RIGHT',
      'elk.edgeRouting': 'ORTHOGONAL',
      'elk.layered.spacing.nodeNodeBetweenLayers': '195',
      'elk.layered.spacing.edgeNodeBetweenLayers': '38',
      'elk.layered.spacing.edgeEdgeBetweenLayers': '22',
      'elk.spacing.nodeNode': '48',
      'elk.spacing.edgeNode': '30',
      'elk.spacing.edgeEdge': '20',
      'elk.layered.mergeEdges': 'false',
    },
    children: elkNodes,
    edges: elkEdges,
  };

  const laidOut = await elk.layout(rootGraph);
  const hasSelection = selectedTableId !== null || selectedEdgeId !== null;

  const elkPointsMap = new Map<string, ElkPoint[]>();
  for (const le of laidOut.edges ?? []) {
    const sec = le.sections?.[0];
    if (!sec) continue;
    elkPointsMap.set(le.id, [sec.startPoint, ...(sec.bendPoints ?? []), sec.endPoint]);
  }

  const nodeXMap = new Map<string, number>();
  const rfNodes: Node<JoinNodeData>[] = (laidOut.children ?? [])
    .map((item): Node<JoinNodeData> | null => {
      nodeXMap.set(item.id, item.x ?? 0);

      if (item.id === VIEW_OUTPUT_NODE_ID && showOutputCard && primaryProjection) {
        const dims = nodeDims.get(item.id) ?? { width: 315, height: 220 };
        const isDimmed = hasSelection && !connectedIds.has(VIEW_OUTPUT_NODE_ID);
        return {
          id: VIEW_OUTPUT_NODE_ID,
          type: 'joinViewOutput',
          position: { x: item.x ?? 0, y: item.y ?? 0 },
          zIndex: 20,
          style: {
            width: item.width ?? dims.width,
            height: item.height ?? dims.height,
          },
          data: {
            itemType: 'joinViewOutput',
            projection: primaryProjection,
            highlightedCol: options.highlightedProjectionCol,
            isDimmed,
            onOpenInspector: options.onOpenProjectionInspector,
            onSelectColumn: options.onSelectProjectionColumn,
          },
        };
      }

      const tbl = tableLookup.get(item.id);
      if (!tbl) return null;
      const dims = nodeDims.get(item.id) ?? { width: 265, height: 84 };
      const isFocused = hasSelection && connectedIds.has(tbl.id);
      const isDimmed = hasSelection && !connectedIds.has(tbl.id);

      let activeDmlOp: JoinTableNodeData['activeDmlOp'] = null;
      const projOp = primaryProjection?.operationKind;
      if (
        primaryProjection?.targetTableName &&
        primaryProjection.targetTableName.toLowerCase() === tbl.tableName.toLowerCase() &&
        (projOp === 'insert' || projOp === 'update' || projOp === 'delete' || projOp === 'merge')
      ) {
        activeDmlOp = projOp;
      } else if (!options.selectedBranchId && tbl.dmlOperations && tbl.dmlOperations.length > 0) {
        const order = ['delete', 'update', 'merge', 'insert'] as const;
        activeDmlOp = order.find((op) => tbl.dmlOperations!.includes(op)) ?? null;
      }

      return {
        id: tbl.id,
        type: 'joinTable',
        position: { x: item.x ?? 0, y: item.y ?? 0 },
        selected: tbl.id === selectedTableId,
        zIndex: 20,
        style: {
          width: item.width ?? dims.width,
          height: item.height ?? dims.height,
        },
        data: {
          itemType: 'joinTable',
          table: tbl,
          isFocused,
          isDimmed,
          activeDmlOp,
        },
      };
    })
    .filter((n): n is Node<JoinNodeData> => n !== null);

  const rfEdges: Edge[] = visibleEdges
    .filter((e) => validIds.has(e.sourceTableId) && validIds.has(e.targetTableId))
    .map((e) => {
      const st = joinEdgeStyle(e.joinKind, e.isOracleOuterPlus, e.isFilterSubquery);
      const isBackwardReverse =
        visibleEdges.some(
          (o) => o.sourceTableId === e.targetTableId && o.targetTableId === e.sourceTableId
        ) && (nodeXMap.get(e.sourceTableId) ?? 0) > (nodeXMap.get(e.targetTableId) ?? 0);
      const isRelated =
        !hasSelection ||
        e.id === selectedEdgeId ||
        (selectedTableId !== null && (e.sourceTableId === selectedTableId || e.targetTableId === selectedTableId));

      return {
        id: e.id,
        source: e.sourceTableId,
        target: e.targetTableId,
        ...(isBackwardReverse
          ? {
              sourceHandle: 'bottom-src',
              targetHandle: 'bottom-tgt',
            }
          : {}),
        type: 'elkRouted',
        animated: isRelated && hasSelection,
        label: formatEdgeLabel(e),
        data: {
          joinEdge: e,
          elkPoints: elkPointsMap.get(e.id),
        },
        style: {
          stroke: st.stroke,
          strokeWidth: e.id === selectedEdgeId ? 2.8 : isRelated ? 2 : 1.2,
          strokeDasharray: st.dashed ? '6 4' : undefined,
          opacity: isRelated ? 1 : 0.16,
        },
        labelStyle: {
          opacity: isRelated ? 1 : 0.22,
        },
        markerEnd: {
          type: MarkerType.ArrowClosed,
          color: st.stroke,
          width: 15,
          height: 15,
        },
        zIndex: 1,
      };
    });

  if (showOutputCard && primaryProjection) {
    const linkColor =
      primaryProjection.operationKind === 'insert'
        ? '#10b981'
        : primaryProjection.operationKind === 'update'
          ? '#38bdf8'
          : primaryProjection.operationKind === 'merge'
            ? '#14b8a6'
            : '#22d3ee';

    for (const link of projectionLinks) {
      const edgeId = `__proj_${link.table.id}`;
      const isRelated =
        !hasSelection ||
        (selectedTableId !== null && link.table.id === selectedTableId);
      const colLabel =
        link.cols.length === 1
          ? link.cols[0].outputName
          : link.cols.length > 1
            ? `${link.cols.length} cols`
            : primaryProjection.operationKind === 'insert'
              ? 'INSERT'
              : `${link.table.selectedColumns?.length ?? 0} cols`;

      rfEdges.push({
        id: edgeId,
        source: link.table.id,
        target: VIEW_OUTPUT_NODE_ID,
        type: 'elkRouted',
        animated: isRelated && hasSelection,
        label: colLabel,
        data: {
          isProjection: true,
          elkPoints: elkPointsMap.get(edgeId),
        },
        style: {
          stroke: linkColor,
          strokeWidth: isRelated ? 1.8 : 1.1,
          strokeDasharray: '4 3',
          opacity: isRelated ? 0.9 : 0.14,
        },
        labelStyle: {
          opacity: isRelated ? 0.92 : 0.2,
        },
        markerEnd: {
          type: MarkerType.ArrowClosed,
          color: linkColor,
          width: 13,
          height: 13,
        },
        zIndex: 1,
      });
    }
  }

  return { nodes: rfNodes, edges: rfEdges };
}
