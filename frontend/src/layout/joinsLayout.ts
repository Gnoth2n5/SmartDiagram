import ELK, { type ElkExtendedEdge, type ElkNode } from 'elkjs/lib/elk-api.js';
import elkWorkerUrl from 'elkjs/lib/elk-worker.min.js?url';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import type { JoinEdgeKind, JoinGraph, JoinGraphEdge, JoinTableNode } from '../types/flowGraph';

const elk = new ELK({ workerUrl: elkWorkerUrl });

export interface JoinNodeData extends Record<string, unknown> {
  itemType: 'joinTable';
  table: JoinTableNode;
  isFocused: boolean;
  isDimmed: boolean;
}

function joinEdgeStyle(kind: JoinEdgeKind, isPlus: boolean): { stroke: string; label: string; dashed: boolean } {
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
  const st = joinEdgeStyle(edge.joinKind, edge.isOracleOuterPlus);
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
  selectedEdgeId: string | null
): Promise<{ nodes: Node<JoinNodeData>[]; edges: Edge[] }> {
  if (joinGraph.tables.length === 0 || joinGraph.edges.length === 0) {
    return { nodes: [], edges: [] };
  }

  const connectedIds = new Set<string>();
  if (selectedTableId) {
    connectedIds.add(selectedTableId);
    for (const e of joinGraph.edges) {
      if (e.sourceTableId === selectedTableId || e.targetTableId === selectedTableId) {
        connectedIds.add(e.sourceTableId);
        connectedIds.add(e.targetTableId);
      }
    }
  } else if (selectedEdgeId) {
    const edge = joinGraph.edges.find((e) => e.id === selectedEdgeId);
    if (edge) {
      connectedIds.add(edge.sourceTableId);
      connectedIds.add(edge.targetTableId);
    }
  }

  const tableLookup = new Map(joinGraph.tables.map((t) => [t.id, t]));
  const nodeDims = new Map<string, { width: number; height: number }>();

  const elkNodes: ElkNode[] = joinGraph.tables.map((tbl) => {
    const visibleKeys = Math.min(tbl.joinColumns.length, 5);
    const selCols = tbl.selectedColumns ?? [];
    const visibleSel = Math.min(selCols.length, 4);
    const selHeight = visibleSel > 0 ? 8 + visibleSel * 16 + (selCols.length > 4 ? 14 : 0) : 0;
    const height = Math.max(
      66,
      46 + Math.max(1, visibleKeys) * 19 + (tbl.joinColumns.length > 5 ? 16 : 0) + selHeight
    );
    const width = 250;
    nodeDims.set(tbl.id, { width, height });
    return { id: tbl.id, width, height };
  });

  const validIds = new Set(joinGraph.tables.map((t) => t.id));
  const elkEdges: ElkExtendedEdge[] = joinGraph.edges
    .filter((e) => validIds.has(e.sourceTableId) && validIds.has(e.targetTableId))
    .map((e) => ({
      id: e.id,
      sources: [e.sourceTableId],
      targets: [e.targetTableId],
    }));

  const rootGraph: ElkNode = {
    id: 'joins-root',
    layoutOptions: {
      'elk.algorithm': 'layered',
      'elk.direction': 'RIGHT',
      'elk.edgeRouting': 'ORTHOGONAL',
      'elk.layered.spacing.nodeNodeBetweenLayers': '160',
      'elk.spacing.nodeNode': '42',
    },
    children: elkNodes,
    edges: elkEdges,
  };

  const laidOut = await elk.layout(rootGraph);
  const hasSelection = selectedTableId !== null || selectedEdgeId !== null;

  const nodeXMap = new Map<string, number>();
  const rfNodes: Node<JoinNodeData>[] = (laidOut.children ?? [])
    .map((item): Node<JoinNodeData> | null => {
      const tbl = tableLookup.get(item.id);
      if (!tbl) return null;
      nodeXMap.set(tbl.id, item.x ?? 0);
      const dims = nodeDims.get(item.id) ?? { width: 250, height: 84 };
      const isFocused = hasSelection && connectedIds.has(tbl.id);
      const isDimmed = hasSelection && !connectedIds.has(tbl.id);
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
        },
      };
    })
    .filter((n): n is Node<JoinNodeData> => n !== null);

  const rfEdges: Edge[] = joinGraph.edges
    .filter((e) => validIds.has(e.sourceTableId) && validIds.has(e.targetTableId))
    .map((e) => {
      const st = joinEdgeStyle(e.joinKind, e.isOracleOuterPlus);
      const isBackwardReverse =
        joinGraph.edges.some(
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
              pathOptions: { offset: 26, borderRadius: 12 },
            }
          : {}),
        type: 'smoothstep',
        animated: isRelated && hasSelection,
        label: formatEdgeLabel(e),
        data: { joinEdge: e },
        style: {
          stroke: st.stroke,
          strokeWidth: e.id === selectedEdgeId ? 2.8 : isRelated ? 2 : 1.2,
          strokeDasharray: st.dashed ? '6 4' : undefined,
          opacity: isRelated ? 1 : 0.18,
        },
        labelStyle: {
          fill: '#e2e8f0',
          fontSize: 10,
          fontWeight: 600,
          opacity: isRelated ? 1 : 0.25,
        },
        labelBgStyle: {
          fill: '#0f172a',
          fillOpacity: isRelated ? 0.94 : 0.4,
        },
        labelBgPadding: [6, 3] as [number, number],
        labelBgBorderRadius: 4,
        markerEnd: {
          type: MarkerType.ArrowClosed,
          color: st.stroke,
          width: 15,
          height: 15,
        },
        zIndex: 1,
      };
    });

  return { nodes: rfNodes, edges: rfEdges };
}
