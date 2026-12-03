import ELK, { type ElkExtendedEdge, type ElkNode } from 'elkjs/lib/elk-api.js';
import elkWorkerUrl from 'elkjs/lib/elk-worker.min.js?url';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import type {
  DataLineageGraph,
  LineageCluster,
  LineageEdge,
  LineageTableNode,
  TableOperation,
} from '../types/flowGraph';

const elk = new ELK({ workerUrl: elkWorkerUrl });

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

function opEdgeStyle(op: TableOperation): { stroke: string; label: string } {
  switch (op) {
    case 'insert':
      return { stroke: '#10b981', label: 'INS' };
    case 'update':
      return { stroke: '#0ea5e9', label: 'UPD' };
    case 'delete':
      return { stroke: '#f43f5e', label: 'DEL' };
    case 'merge':
      return { stroke: '#14b8a6', label: 'MRG' };
    default:
      return { stroke: '#64748b', label: 'READ' };
  }
}

export async function layoutLineageGraph(
  lineage: DataLineageGraph,
  selectedTableId: string | null
): Promise<{ nodes: Node<LineageNodeData>[]; edges: Edge[] }> {
  if (lineage.tables.length === 0) {
    return { nodes: [], edges: [] };
  }

  // Compute connected neighborhood when a table is selected
  const connectedIds = new Set<string>();
  if (selectedTableId) {
    connectedIds.add(selectedTableId);
    for (const e of lineage.edges) {
      if (e.sourceTableId === selectedTableId || e.targetTableId === selectedTableId) {
        connectedIds.add(e.sourceTableId);
        connectedIds.add(e.targetTableId);
      }
    }
  }

  const clusterMap = new Map<string, ElkNode>();
  const clusterLookup = new Map(lineage.clusters.map((c) => [c.id, c]));
  const tableLookup = new Map(lineage.tables.map((t) => [t.id, t]));

  for (const cl of lineage.clusters) {
    clusterMap.set(cl.id, {
      id: cl.id,
      children: [],
      layoutOptions: {
        'elk.padding': '[top=46,left=20,bottom=20,right=20]',
        'elk.algorithm': 'layered',
        'elk.direction': 'RIGHT',
        'elk.layered.spacing.nodeNodeBetweenLayers': '125',
        'elk.spacing.nodeNode': '28',
      },
    });
  }

  for (const tbl of lineage.tables) {
    const parent = clusterMap.get(tbl.clusterId);
    const leaf: ElkNode = {
      id: tbl.id,
      width: 240,
      height: 68,
    };
    if (parent) {
      parent.children!.push(leaf);
    }
  }

  const validTableIds = new Set(lineage.tables.map((t) => t.id));
  const elkEdges: ElkExtendedEdge[] = lineage.edges
    .filter((e) => validTableIds.has(e.sourceTableId) && validTableIds.has(e.targetTableId))
    .map((e) => ({
      id: e.id,
      sources: [e.sourceTableId],
      targets: [e.targetTableId],
    }));

  const rootGraph: ElkNode = {
    id: 'lineage-root',
    layoutOptions: {
      'elk.algorithm': 'layered',
      'elk.direction': 'RIGHT',
      'elk.hierarchyHandling': 'INCLUDE_CHILDREN',
      'elk.edgeRouting': 'ORTHOGONAL',
      'elk.layered.spacing.nodeNodeBetweenLayers': '130',
      'elk.spacing.nodeNode': '40',
    },
    children: Array.from(clusterMap.values()).filter((c) => (c.children?.length ?? 0) > 0),
    edges: elkEdges,
  };

  const laidOut = await elk.layout(rootGraph);

  const rfNodes: Node<LineageNodeData>[] = [];

  const visit = (item: ElkNode, parentId?: string) => {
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
        rfNodes.push({
          id: tbl.id,
          type: 'lineageTable',
          position: { x: item.x ?? 0, y: item.y ?? 0 },
          parentId,
          extent: parentId ? 'parent' : undefined,
          selected: tbl.id === selectedTableId,
          zIndex: 20,
          style: {
            width: item.width ?? 240,
            height: item.height ?? 68,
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
        visit(ch, item.id === 'lineage-root' ? undefined : item.id);
      }
    }
  };

  if (laidOut.children) {
    for (const ch of laidOut.children) {
      visit(ch, undefined);
    }
  }

  const rfEdges: Edge[] = lineage.edges
    .filter((e) => validTableIds.has(e.sourceTableId) && validTableIds.has(e.targetTableId))
    .map((e: LineageEdge) => {
      const targetIsView = Boolean(tableLookup.get(e.targetTableId)?.isView);
      const st =
        targetIsView && e.operation === 'read'
          ? { stroke: '#06b6d4', label: 'VIEW' }
          : opEdgeStyle(e.operation);
      const isRelated =
        !selectedTableId ||
        e.sourceTableId === selectedTableId ||
        e.targetTableId === selectedTableId;
      const lineHint =
        e.lineNumbers.length > 0
          ? ` (${e.lineNumbers.slice(0, 2).map((l) => `L${l}`).join(',')}${e.lineNumbers.length > 2 ? '…' : ''})`
          : '';
      return {
        id: e.id,
        source: e.sourceTableId,
        target: e.targetTableId,
        type: 'smoothstep',
        animated: isRelated && selectedTableId !== null,
        label: `${st.label}${lineHint}`,
        data: { lineageEdge: e },
        style: {
          stroke: st.stroke,
          strokeWidth: isRelated ? 2 : 1.2,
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
          fillOpacity: isRelated ? 0.92 : 0.4,
        },
        labelBgPadding: [5, 2] as [number, number],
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
