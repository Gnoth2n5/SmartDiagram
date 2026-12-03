import ELK, { type ElkExtendedEdge, type ElkNode } from 'elkjs/lib/elk-api.js';
import elkWorkerUrl from 'elkjs/lib/elk-worker.min.js?url';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import type {
  CrossObjectLink,
  FlowEdge,
  FlowEdgeKind,
  FlowGroup,
  FlowNode,
} from '../types/flowGraph';
import type { CollapsedGroupSummary, FilteredGraph } from './filterGraph';

const elk = new ELK({ workerUrl: elkWorkerUrl });

export type DiagramNodeData =
  | {
      itemType: 'node';
      flowNode: FlowNode;
      links: CrossObjectLink[];
      isDimmed: boolean;
      isFocused: boolean;
    }
  | {
      itemType: 'group';
      flowGroup: FlowGroup;
      isCollapsed: boolean;
      summary: CollapsedGroupSummary | null;
      isDimmed: boolean;
      isFocused: boolean;
    };

function estimateNodeSize(node: FlowNode, hasLinks: boolean): { width: number; height: number } {
  switch (node.kind) {
    case 'start':
    case 'end':
      return { width: 220, height: 50 };
    case 'triggerEntry':
      return { width: 300, height: 74 };
    case 'ifCondition':
    case 'whileCondition':
      return { width: 280, height: 74 };
    default:
      return { width: 296, height: hasLinks ? 110 : 80 };
  }
}

function getEdgeStyle(kind: FlowEdgeKind): {
  stroke: string;
  strokeDasharray?: string;
  labelColor: string;
  labelBg: string;
} {
  switch (kind) {
    case 'trueBranch':
      return { stroke: '#10b981', labelColor: '#6ee7b7', labelBg: '#064e3b' };
    case 'falseBranch':
      return { stroke: '#f43f5e', labelColor: '#fda4af', labelBg: '#4c0519' };
    case 'loopBack':
      return {
        stroke: '#f59e0b',
        strokeDasharray: '6 3',
        labelColor: '#fcd34d',
        labelBg: '#451a03',
      };
    case 'breakExit':
      return {
        stroke: '#fb923c',
        strokeDasharray: '4 4',
        labelColor: '#fdba74',
        labelBg: '#431407',
      };
    case 'catchBranch':
      return {
        stroke: '#ef4444',
        strokeDasharray: '5 4',
        labelColor: '#fca5a5',
        labelBg: '#450a0a',
      };
    case 'returnExit':
      return {
        stroke: '#a855f7',
        strokeDasharray: '5 3',
        labelColor: '#d8b4fe',
        labelBg: '#3b0764',
      };
    case 'execCall':
      return {
        stroke: '#8b5cf6',
        strokeDasharray: '5 3',
        labelColor: '#c4b5fd',
        labelBg: '#2e1065',
      };
    case 'triggerFire':
      return {
        stroke: '#d946ef',
        strokeDasharray: '4 3',
        labelColor: '#f5d0fe',
        labelBg: '#4a044e',
      };
    default:
      return { stroke: '#64748b', labelColor: '#cbd5e1', labelBg: '#1e293b' };
  }
}

export async function layoutFilteredGraph(
  graph: FilteredGraph,
  collapsedGroupIds: string[],
  nodeMatchesFocus: (node: FlowNode) => { isFocused: boolean; isDimmed: boolean },
  groupMatchesFocus: (group: FlowGroup) => { isFocused: boolean; isDimmed: boolean },
  linksByNodeId: Map<string, CrossObjectLink[]> = new Map()
): Promise<{ nodes: Node<DiagramNodeData>[]; edges: Edge[] }> {
  if (graph.nodes.length === 0 && graph.groups.length === 0) {
    return { nodes: [], edges: [] };
  }

  const collapsedSet = new Set(collapsedGroupIds);
  const elkNodeMap = new Map<string, ElkNode>();

  // Create ELK containers for groups (omit undefined keys cleanly)
  for (const grp of graph.groups) {
    const isCollapsed = collapsedSet.has(grp.id);
    if (isCollapsed) {
      elkNodeMap.set(grp.id, {
        id: grp.id,
        width: 310,
        height: 96,
      });
    } else {
      elkNodeMap.set(grp.id, {
        id: grp.id,
        children: [],
        layoutOptions: {
          'elk.padding': '[top=56,left=24,bottom=24,right=24]',
          'elk.algorithm': 'layered',
          'elk.direction': 'DOWN',
          'elk.layered.spacing.nodeNodeBetweenLayers': '40',
          'elk.spacing.nodeNode': '28',
        },
      });
    }
  }

  // Create ELK leaf nodes
  for (const node of graph.nodes) {
    const hasLinks = (linksByNodeId.get(node.id)?.length ?? 0) > 0;
    const size = estimateNodeSize(node, hasLinks);
    elkNodeMap.set(node.id, {
      id: node.id,
      width: size.width,
      height: size.height,
    });
  }

  const rootChildren: ElkNode[] = [];

  for (const grp of graph.groups) {
    const elkGrp = elkNodeMap.get(grp.id)!;
    if (grp.parentGroupId && elkNodeMap.has(grp.parentGroupId)) {
      elkNodeMap.get(grp.parentGroupId)!.children?.push(elkGrp);
    } else {
      rootChildren.push(elkGrp);
    }
  }

  for (const node of graph.nodes) {
    const elkLeaf = elkNodeMap.get(node.id)!;
    if (node.parentGroupId && elkNodeMap.has(node.parentGroupId)) {
      elkNodeMap.get(node.parentGroupId)!.children?.push(elkLeaf);
    } else {
      rootChildren.push(elkLeaf);
    }
  }

  const validIds = new Set(elkNodeMap.keys());
  // Omit loopBack edges from ELK's layering pass so WHILE conditions remain at the top of loop groups;
  // loopBack edges are still rendered in React Flow below.
  const elkEdges: ElkExtendedEdge[] = graph.edges
    .filter((e) => e.kind !== 'loopBack' && validIds.has(e.source) && validIds.has(e.target))
    .map((e) => ({
      id: e.id,
      sources: [e.source],
      targets: [e.target],
    }));

  const rootGraph: ElkNode = {
    id: 'root',
    layoutOptions: {
      'elk.algorithm': 'layered',
      'elk.direction': 'DOWN',
      'elk.hierarchyHandling': 'INCLUDE_CHILDREN',
      'elk.edgeRouting': 'ORTHOGONAL',
      'elk.layered.spacing.nodeNodeBetweenLayers': '46',
      'elk.spacing.nodeNode': '32',
    },
    children: rootChildren,
    edges: elkEdges,
  };

  const laidOut = await elk.layout(rootGraph);

  const flowNodeLookup = new Map(graph.nodes.map((n) => [n.id, n]));
  const flowGroupLookup = new Map(graph.groups.map((g) => [g.id, g]));

  // Flatten strictly parent-before-children as required by React Flow v12 sub-flows
  const rfNodes: Node<DiagramNodeData>[] = [];

  const visitElk = (elkItem: ElkNode, parentId?: string) => {
    const grp = flowGroupLookup.get(elkItem.id);
    if (grp) {
      const isCollapsed = collapsedSet.has(grp.id);
      const focusState = groupMatchesFocus(grp);
      rfNodes.push({
        id: grp.id,
        type: 'groupContainer',
        position: { x: elkItem.x ?? 0, y: elkItem.y ?? 0 },
        parentId,
        extent: parentId ? 'parent' : undefined,
        style: {
          width: elkItem.width ?? 310,
          height: elkItem.height ?? 96,
        },
        data: {
          itemType: 'group',
          flowGroup: grp,
          isCollapsed,
          summary: graph.collapsedSummaries[grp.id] ?? null,
          isDimmed: focusState.isDimmed,
          isFocused: focusState.isFocused,
        },
      });
    } else {
      const fn = flowNodeLookup.get(elkItem.id);
      if (fn) {
        const focusState = nodeMatchesFocus(fn);
        const nodeType =
          fn.kind === 'start' || fn.kind === 'end' || fn.kind === 'triggerEntry'
            ? 'terminal'
            : fn.kind === 'ifCondition' || fn.kind === 'whileCondition'
              ? 'decision'
              : 'statement';

        rfNodes.push({
          id: fn.id,
          type: nodeType,
          position: { x: elkItem.x ?? 0, y: elkItem.y ?? 0 },
          parentId,
          extent: parentId ? 'parent' : undefined,
          style: {
            width: elkItem.width ?? 296,
            height: elkItem.height ?? 80,
          },
          data: {
            itemType: 'node',
            flowNode: fn,
            links: linksByNodeId.get(fn.id) ?? [],
            isDimmed: focusState.isDimmed,
            isFocused: focusState.isFocused,
          },
        });
      }
    }

    if (elkItem.children) {
      for (const child of elkItem.children) {
        visitElk(child, elkItem.id === 'root' ? undefined : elkItem.id);
      }
    }
  };

  if (laidOut.children) {
    for (const child of laidOut.children) {
      visitElk(child, undefined);
    }
  }

  const rfEdges: Edge[] = graph.edges
    .filter((e) => validIds.has(e.source) && validIds.has(e.target))
    .map((e: FlowEdge) => {
      const styleMeta = getEdgeStyle(e.kind);
      return {
        id: e.id,
        source: e.source,
        target: e.target,
        type: 'smoothstep',
        animated: e.kind === 'loopBack',
        label: e.label ?? undefined,
        style: {
          stroke: styleMeta.stroke,
          strokeWidth: e.kind === 'sequential' ? 1.75 : 2,
          strokeDasharray: styleMeta.strokeDasharray,
        },
        labelStyle: {
          fill: styleMeta.labelColor,
          fontSize: 11,
          fontWeight: 600,
        },
        labelBgStyle: {
          fill: styleMeta.labelBg,
          fillOpacity: 0.9,
        },
        labelBgPadding: [6, 3] as [number, number],
        labelBgBorderRadius: 4,
        markerEnd: {
          type: MarkerType.ArrowClosed,
          color: styleMeta.stroke,
          width: 16,
          height: 16,
        },
        zIndex: 10,
      };
    });

  return { nodes: rfNodes, edges: rfEdges };
}
