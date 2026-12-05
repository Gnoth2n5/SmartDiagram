import type { ElkExtendedEdge, ElkNode } from 'elkjs/lib/elk-api.js';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import { elk } from './elkInstance';
import {
  allocateClearLabelPosition,
  extractEdgeSegments,
  type LabelRect,
  type NodeBox,
} from './edgeLabelLayout';
import type { ElkPoint } from '../components/edges/ElkRoutedEdge';
import type {
  DataLineageGraph,
  LineageCluster,
  LineageEdge,
  LineageTableNode,
  TableOperation,
} from '../types/flowGraph';

const LINEAGE_TABLE_WIDTH = 268;
const LINEAGE_TABLE_HEIGHT = 72;

export type LineageNodeData =
  | {
      itemType: 'lineageCluster';
      cluster: LineageCluster;
    }
  | {
      itemType: 'lineageTable';
      table: LineageTableNode;
      isFocused: boolean;
      isDimmed: boolean;
    };

const OP_EDGE_STYLES: Record<TableOperation, { stroke: string; label: string }> = {
  insert: { stroke: '#10b981', label: 'INS' },
  update: { stroke: '#0ea5e9', label: 'UPD' },
  delete: { stroke: '#f43f5e', label: 'DEL' },
  merge: { stroke: '#14b8a6', label: 'MRG' },
  read: { stroke: '#64748b', label: 'READ' },
};

function opEdgeStyle(op: TableOperation): { stroke: string; label: string } {
  return OP_EDGE_STYLES[op] ?? OP_EDGE_STYLES.read;
}

export async function layoutLineageGraph(
  lineage: DataLineageGraph,
  selectedTableId: string | null,
  showIndirectLineage = true
): Promise<{ nodes: Node<LineageNodeData>[]; edges: Edge[] }> {
  if (lineage.tables.length === 0) {
    return { nodes: [], edges: [] };
  }

  const visibleEdges = showIndirectLineage
    ? lineage.edges
    : lineage.edges.filter((e) => !e.edgeKind || e.edgeKind === 'direct');
  const hasIndirect = visibleEdges.some((e) => e.edgeKind && e.edgeKind !== 'direct');
  const hasBidirectional = visibleEdges.some((e) =>
    visibleEdges.some((o) => o.sourceTableId === e.targetTableId && o.targetTableId === e.sourceTableId)
  );
  const isDense = lineage.tables.length >= 12 || visibleEdges.length >= 15;

  // Compute connected neighborhood when a table is selected
  const connectedIds = new Set<string>();
  if (selectedTableId) {
    connectedIds.add(selectedTableId);
    for (const e of visibleEdges) {
      if (e.sourceTableId === selectedTableId || e.targetTableId === selectedTableId) {
        connectedIds.add(e.sourceTableId);
        connectedIds.add(e.targetTableId);
      }
    }
  }

  const clusterMap = new Map<string, ElkNode>();
  const clusterLookup = new Map(lineage.clusters.map((c) => [c.id, c]));
  const tableLookup = new Map(lineage.tables.map((t) => [t.id, t]));

  const baseElkOptions: Record<string, string> = {
    'elk.algorithm': 'layered',
    'elk.direction': 'RIGHT',
    'elk.edgeRouting': 'ORTHOGONAL',
    'elk.layered.nodePlacement.strategy': 'NETWORK_SIMPLEX',
    'elk.layered.spacing.edgeNodeBetweenLayers': isDense ? '38' : '28',
    'elk.layered.spacing.edgeEdgeBetweenLayers': isDense ? '22' : '16',
    'elk.spacing.edgeNode': isDense ? '32' : '22',
    'elk.spacing.edgeEdge': isDense ? '20' : '14',
    'elk.layered.mergeEdges': 'false',
  };

  for (const cl of lineage.clusters) {
    clusterMap.set(cl.id, {
      id: cl.id,
      children: [],
      layoutOptions: {
        ...baseElkOptions,
        'elk.padding': hasBidirectional
          ? isDense
            ? '[top=54,left=36,bottom=72,right=36]'
            : '[top=48,left=26,bottom=64,right=26]'
          : isDense
            ? '[top=54,left=36,bottom=36,right=36]'
            : '[top=48,left=24,bottom=26,right=24]',
        'elk.layered.spacing.nodeNodeBetweenLayers': isDense ? '220' : hasIndirect ? '175' : '150',
        'elk.spacing.nodeNode': isDense ? '56' : '38',
      },
    });
  }

  for (const tbl of lineage.tables) {
    const parent = clusterMap.get(tbl.clusterId);
    const leaf: ElkNode = {
      id: tbl.id,
      width: LINEAGE_TABLE_WIDTH,
      height: LINEAGE_TABLE_HEIGHT,
    };
    if (parent) {
      parent.children!.push(leaf);
    }
  }

  const validTableIds = new Set(lineage.tables.map((t) => t.id));
  const elkEdges: ElkExtendedEdge[] = visibleEdges
    .filter((e) => validTableIds.has(e.sourceTableId) && validTableIds.has(e.targetTableId))
    .map((e) => ({
      id: e.id,
      sources: [e.sourceTableId],
      targets: [e.targetTableId],
    }));

  const rootGraph: ElkNode = {
    id: 'lineage-root',
    layoutOptions: {
      ...baseElkOptions,
      'elk.hierarchyHandling': 'INCLUDE_CHILDREN',
      'elk.layered.spacing.nodeNodeBetweenLayers': isDense ? '220' : hasIndirect ? '170' : '150',
      'elk.spacing.nodeNode': isDense ? '56' : '44',
    },
    children: Array.from(clusterMap.values()).filter((c) => (c.children?.length ?? 0) > 0),
    edges: elkEdges,
  };

  const laidOut = await elk.layout(rootGraph);

  const rfNodes: Node<LineageNodeData>[] = [];
  const absPosMap = new Map<string, { x: number; y: number }>();
  const nodeBoxMap = new Map<string, NodeBox>();
  const nodeBoxes: NodeBox[] = [];
  absPosMap.set('lineage-root', { x: 0, y: 0 });

  const visit = (item: ElkNode, parentId?: string, offsetX = 0, offsetY = 0) => {
    const absX = offsetX + (item.x ?? 0);
    const absY = offsetY + (item.y ?? 0);
    absPosMap.set(item.id, { x: absX, y: absY });
    const cl = clusterLookup.get(item.id);
    if (cl) {
      rfNodes.push({
        id: cl.id,
        type: 'lineageCluster',
        position: { x: item.x ?? 0, y: item.y ?? 0 },
        zIndex: 0,
        style: {
          width: item.width ?? 280,
          height: item.height ?? 140,
        },
        data: {
          itemType: 'lineageCluster',
          cluster: cl,
        },
      });
    } else {
      const tbl = tableLookup.get(item.id);
      if (tbl) {
        const hasSelection = selectedTableId !== null;
        const isFocused = hasSelection && connectedIds.has(tbl.id);
        const isDimmed = hasSelection && !connectedIds.has(tbl.id);
        const w = item.width ?? LINEAGE_TABLE_WIDTH;
        const h = item.height ?? LINEAGE_TABLE_HEIGHT;
        const box: NodeBox = { x: absX, y: absY, w, h };
        nodeBoxMap.set(tbl.id, box);
        nodeBoxes.push(box);
        rfNodes.push({
          id: tbl.id,
          type: 'lineageTable',
          position: { x: item.x ?? 0, y: item.y ?? 0 },
          parentId,
          extent: parentId ? 'parent' : undefined,
          selected: tbl.id === selectedTableId,
          zIndex: 20,
          style: {
            width: w,
            height: h,
          },
          data: {
            itemType: 'lineageTable',
            table: tbl,
            isFocused,
            isDimmed,
          },
        });
      }
    }

    if (item.children) {
      for (const ch of item.children) {
        visit(ch, item.id === 'lineage-root' ? undefined : item.id, absX, absY);
      }
    }
  };

  if (laidOut.children) {
    for (const ch of laidOut.children) {
      visit(ch, undefined, 0, 0);
    }
  }

  const elkPointsMap = new Map<string, ElkPoint[]>();
  const collectElkEdges = (node: ElkNode) => {
    if (node.edges) {
      for (const le of node.edges as Array<ElkExtendedEdge & { container?: string }>) {
        const sec = le.sections?.[0];
        if (!sec) continue;
        const containerId = le.container ?? node.id;
        const offset = absPosMap.get(containerId) ?? { x: 0, y: 0 };
        const pts: ElkPoint[] = [
          { x: sec.startPoint.x + offset.x, y: sec.startPoint.y + offset.y },
          ...(sec.bendPoints ?? []).map((bp) => ({ x: bp.x + offset.x, y: bp.y + offset.y })),
          { x: sec.endPoint.x + offset.x, y: sec.endPoint.y + offset.y },
        ];
        elkPointsMap.set(le.id, pts);
      }
    }
    if (node.children) {
      for (const ch of node.children) {
        collectElkEdges(ch);
      }
    }
  };
  collectElkEdges(laidOut);

  const allSegments = extractEdgeSegments(elkPointsMap);
  const placedLabels: LabelRect[] = [];

  const rfEdges: Edge[] = visibleEdges
    .filter((e) => validTableIds.has(e.sourceTableId) && validTableIds.has(e.targetTableId))
    .map((e: LineageEdge) => {
      const targetIsView = Boolean(tableLookup.get(e.targetTableId)?.isView);
      const st =
        targetIsView && e.operation === 'read'
          ? { stroke: '#06b6d4', label: 'VIEW' }
          : opEdgeStyle(e.operation);
      const edgeKind = e.edgeKind ?? 'direct';
      const isVariableData = edgeKind === 'variableData';
      const isConditionGuard = edgeKind === 'conditionGuard';
      const varsHint =
        e.viaVariables && e.viaVariables.length > 0
          ? `${e.viaVariables.slice(0, 2).join(', ')}${e.viaVariables.length > 2 ? '…' : ''}`
          : '';
      const stroke = isVariableData ? '#a855f7' : isConditionGuard ? '#f59e0b' : st.stroke;
      const strokeDasharray = isVariableData ? '6 3' : isConditionGuard ? '4 4' : undefined;
      const labelPrefix = isVariableData
        ? `${varsHint ? `VIA ${varsHint}` : 'VAR'} → ${st.label}`
        : isConditionGuard
          ? `${varsHint ? `IF ${varsHint}` : 'IF'} → ${st.label}`
          : st.label;

      const isRelated =
        !selectedTableId ||
        e.sourceTableId === selectedTableId ||
        e.targetTableId === selectedTableId;
      const lineHint =
        e.lineNumbers.length > 0
          ? ` (${e.lineNumbers.slice(0, 2).map((l) => `L${l}`).join(',')}${e.lineNumbers.length > 2 ? '…' : ''})`
          : '';
      const fullLabel = `${labelPrefix}${lineHint}`;

      const srcBox = nodeBoxMap.get(e.sourceTableId);
      const tgtBox = nodeBoxMap.get(e.targetTableId);
      const hasReciprocalBackward =
        Boolean(srcBox && tgtBox && srcBox.x > tgtBox.x) &&
        visibleEdges.some((o) => o.sourceTableId === e.targetTableId && o.targetTableId === e.sourceTableId);
      const corridorBlocked =
        hasReciprocalBackward && srcBox && tgtBox
          ? Array.from(nodeBoxMap.entries()).some(([id, b]) => {
              if (id === e.sourceTableId || id === e.targetTableId) return false;
              const minX = tgtBox.x + tgtBox.w * 0.25;
              const maxX = srcBox.x + srcBox.w * 0.75;
              const minY = Math.min(srcBox.y, tgtBox.y);
              const maxY = Math.max(srcBox.y + srcBox.h, tgtBox.y + tgtBox.h) + 56;
              return b.x + b.w > minX && b.x < maxX && b.y + b.h > minY && b.y < maxY;
            })
          : false;
      const isBackwardReverse = hasReciprocalBackward && !corridorBlocked;
      const pts = elkPointsMap.get(e.id) ?? [];

      return {
        id: e.id,
        source: e.sourceTableId,
        target: e.targetTableId,
        ...(isBackwardReverse
          ? {
              sourceHandle: 'bottom-src',
              targetHandle: 'bottom-tgt',
              pathOptions: { offset: 28, borderRadius: 12 },
              type: 'smoothstep',
              data: { lineageEdge: e },
            }
          : {
              type: 'elkRouted',
              data: {
                lineageEdge: e,
                elkPoints: pts,
                labelPosition: allocateClearLabelPosition(
                  e.id,
                  pts,
                  fullLabel,
                  nodeBoxes,
                  allSegments,
                  placedLabels
                ),
              },
            }),
        animated: isRelated && selectedTableId !== null,
        label: fullLabel,
        style: {
          stroke,
          strokeWidth: isRelated ? 2 : 1.2,
          opacity: isRelated ? 1 : 0.18,
          ...(strokeDasharray ? { strokeDasharray } : {}),
        },
        labelStyle: {
          fill: '#e2e8f0',
          fontSize: 10,
          fontWeight: 600,
          opacity: isRelated ? 1 : 0.25,
        },
        labelBgStyle: {
          fill: '#0f172a',
          fillOpacity: isRelated ? 0.92 : 0.4,
        },
        labelBgPadding: [5, 2] as [number, number],
        labelBgBorderRadius: 4,
        markerEnd: {
          type: MarkerType.ArrowClosed,
          color: stroke,
          width: 15,
          height: 15,
        },
        zIndex: 1,
      };
    });

  return { nodes: rfNodes, edges: rfEdges };
}
