import ELK, { type ElkExtendedEdge, type ElkNode } from 'elkjs/lib/elk-api.js';
import elkWorkerUrl from 'elkjs/lib/elk-worker.min.js?url';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import type { FlowLayoutMode } from '../store/useDiagramStore';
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
      layoutDirection?: 'DOWN' | 'RIGHT';
    }
  | {
      itemType: 'group';
      flowGroup: FlowGroup;
      isCollapsed: boolean;
      summary: CollapsedGroupSummary | null;
      isDimmed: boolean;
      isFocused: boolean;
      layoutDirection?: 'DOWN' | 'RIGHT';
    };

interface LayoutBox {
  id: string;
  x: number;
  y: number;
  width: number;
  height: number;
  parentId?: string;
  children?: LayoutBox[];
}

interface PlacedItem {
  id: string;
  isGroup: boolean;
  startLine: number;
  flowNode?: FlowNode;
  flowGroup?: FlowGroup;
  width: number;
  height: number;
}

interface PositionedBlockItem {
  item: PlacedItem;
  relX: number;
  relY: number;
}

interface RowBlock {
  width: number;
  height: number;
  items: PositionedBlockItem[];
}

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

function isStepNodeEligibleForSnake(node: FlowNode): boolean {
  return (
    node.kind !== 'start' &&
    node.kind !== 'end' &&
    node.kind !== 'triggerEntry' &&
    node.kind !== 'ifCondition' &&
    node.kind !== 'whileCondition'
  );
}

function computeCompactLayout(
  graph: FilteredGraph,
  collapsedSet: Set<string>,
  linksByNodeId: Map<string, CrossObjectLink[]>
): {
  rootBoxes: LayoutBox[];
  snakeEdgeHandles: Map<string, { sourceHandle: string; targetHandle: string }>;
} {
  const snakeEdgeHandles = new Map<string, { sourceHandle: string; targetHandle: string }>();
  const groupById = new Map(graph.groups.map((g) => [g.id, g]));

  // Map every descendant ID to its direct representative inside a given container
  const repInContainer = (nodeOrGroupId: string, containerParentId: string | null): string | null => {
    let cur: string | null = nodeOrGroupId;
    while (cur) {
      const grp = groupById.get(cur);
      const nextParent = grp ? (grp.parentGroupId ?? null) : null;
      if (nextParent === containerParentId) {
        return cur;
      }
      cur = nextParent;
    }
    return null;
  };

  const resolveEdgeRep = (id: string, containerParentId: string | null): string | null => {
    const fn = graph.nodes.find((n) => n.id === id);
    if (fn) {
      const p = fn.parentGroupId ?? null;
      if (p === containerParentId) return fn.id;
      return p ? repInContainer(p, containerParentId) : null;
    }
    if (groupById.has(id)) {
      return repInContainer(id, containerParentId);
    }
    return null;
  };

  const layoutCache = new Map<string, { width: number; height: number; children: LayoutBox[] }>();

  const buildContainer = (parentId: string | null): { width: number; height: number; children: LayoutBox[] } => {
    if (parentId !== null) {
      const cached = layoutCache.get(parentId);
      if (cached) return cached;
    }

    const directNodes = graph.nodes.filter((n) => (n.parentGroupId ?? null) === parentId);
    const directGroups = graph.groups.filter((g) => (g.parentGroupId ?? null) === parentId);

    const items: PlacedItem[] = [];
    for (const n of directNodes) {
      const hasLinks = (linksByNodeId.get(n.id)?.length ?? 0) > 0;
      const sz = estimateNodeSize(n, hasLinks);
      items.push({
        id: n.id,
        isGroup: false,
        startLine: n.span.startLine,
        flowNode: n,
        width: sz.width,
        height: sz.height,
      });
    }

    const groupChildrenMap = new Map<string, LayoutBox[]>();
    for (const g of directGroups) {
      if (collapsedSet.has(g.id)) {
        items.push({
          id: g.id,
          isGroup: true,
          startLine: g.span.startLine,
          flowGroup: g,
          width: 310,
          height: 96,
        });
        groupChildrenMap.set(g.id, []);
      } else {
        const sub = buildContainer(g.id);
        items.push({
          id: g.id,
          isGroup: true,
          startLine: g.span.startLine,
          flowGroup: g,
          width: sub.width,
          height: sub.height,
        });
        groupChildrenMap.set(g.id, sub.children);
      }
    }

    // Build topological order among direct items in this container
    const itemById = new Map(items.map((it) => [it.id, it]));
    const inDeg = new Map<string, number>();
    const outAdj = new Map<string, Set<string>>();
    for (const it of items) {
      inDeg.set(it.id, 0);
      outAdj.set(it.id, new Set());
    }

    const directSeqEdges = new Map<string, FlowEdge[]>();
    const directOutAll = new Map<string, FlowEdge[]>();
    const directInAll = new Map<string, FlowEdge[]>();

    for (const e of graph.edges) {
      if (e.kind === 'loopBack') continue;
      const u = resolveEdgeRep(e.source, parentId);
      const v = resolveEdgeRep(e.target, parentId);
      if (!u || !v || u === v || !itemById.has(u) || !itemById.has(v)) continue;

      if (!outAdj.get(u)!.has(v)) {
        outAdj.get(u)!.add(v);
        inDeg.set(v, (inDeg.get(v) ?? 0) + 1);
      }
      if (e.kind === 'sequential') {
        const list = directSeqEdges.get(`${u}->${v}`) ?? [];
        list.push(e);
        directSeqEdges.set(`${u}->${v}`, list);
      }
      if (!directOutAll.has(u)) directOutAll.set(u, []);
      directOutAll.get(u)!.push(e);
      if (!directInAll.has(v)) directInAll.set(v, []);
      directInAll.get(v)!.push(e);
    }

    // Kahn's topological sort breaking ties by SQL source line
    const ready: PlacedItem[] = items.filter((it) => (inDeg.get(it.id) ?? 0) === 0);
    ready.sort((a, b) => a.startLine - b.startLine);
    const ordered: PlacedItem[] = [];
    const seen = new Set<string>();

    while (ready.length > 0) {
      const cur = ready.shift()!;
      ordered.push(cur);
      seen.add(cur.id);
      for (const nxt of outAdj.get(cur.id) ?? []) {
        const d = (inDeg.get(nxt) ?? 0) - 1;
        inDeg.set(nxt, d);
        if (d === 0) {
          ready.push(itemById.get(nxt)!);
          ready.sort((a, b) => a.startLine - b.startLine);
        }
      }
    }
    if (ordered.length < items.length) {
      const remaining = items.filter((it) => !seen.has(it.id)).sort((a, b) => a.startLine - b.startLine);
      ordered.push(...remaining);
    }

    // Group into row blocks: branch pairs side-by-side, sequential runs in Serpentine Snake Grid
    const blocks: RowBlock[] = [];
    const gapX = 52;
    const gapY = 44;

    let i = 0;
    while (i < ordered.length) {
      const cur = ordered[i];
      const next = i + 1 < ordered.length ? ordered[i + 1] : undefined;

      // Side-by-side IF True + IF False, or TRY + CATCH pairs
      if (
        cur.isGroup &&
        next?.isGroup &&
        ((cur.flowGroup?.kind === 'ifTrue' && next.flowGroup?.kind === 'ifFalse') ||
          (cur.flowGroup?.kind === 'tryBlock' && next.flowGroup?.kind === 'catchBlock'))
      ) {
        const branchGap = 48;
        const w = cur.width + branchGap + next.width;
        const h = Math.max(cur.height, next.height);
        blocks.push({
          width: w,
          height: h,
          items: [
            { item: cur, relX: 0, relY: 0 },
            { item: next, relX: cur.width + branchGap, relY: 0 },
          ],
        });
        i += 2;
        continue;
      }

      // Detect maximal sequential linear run of leaf step nodes
      if (!cur.isGroup && cur.flowNode && isStepNodeEligibleForSnake(cur.flowNode)) {
        const run: PlacedItem[] = [cur];
        let j = i + 1;
        while (j < ordered.length) {
          const prev = run[run.length - 1];
          const cand = ordered[j];
          if (cand.isGroup || !cand.flowNode || !isStepNodeEligibleForSnake(cand.flowNode)) break;
          const seqList = directSeqEdges.get(`${prev.id}->${cand.id}`);
          if (!seqList || seqList.length === 0) break;
          const prevOut = (directOutAll.get(prev.id) ?? []).filter((e) => e.kind !== 'loopBack');
          const candIn = (directInAll.get(cand.id) ?? []).filter((e) => e.kind !== 'loopBack');
          if (prevOut.some((e) => resolveEdgeRep(e.target, parentId) !== cand.id)) break;
          if (candIn.some((e) => resolveEdgeRep(e.source, parentId) !== prev.id)) break;
          run.push(cand);
          j++;
        }

        if (run.length >= 3) {
          const k = run.length;
          const cols = k >= 12 ? 4 : k >= 6 ? 3 : 2;
          const cellW = Math.max(...run.map((r) => r.width));
          const rows = Math.ceil(k / cols);
          const rowHeights: number[] = Array.from({ length: rows }, () => 0);
          for (let idx = 0; idx < k; idx++) {
            const r = Math.floor(idx / cols);
            rowHeights[r] = Math.max(rowHeights[r], run[idx].height);
          }

          const rowY: number[] = [];
          let accY = 0;
          for (let r = 0; r < rows; r++) {
            rowY.push(accY);
            accY += rowHeights[r] + gapY;
          }

          const gridItems: PositionedBlockItem[] = [];
          for (let idx = 0; idx < k; idx++) {
            const r = Math.floor(idx / cols);
            const posInRow = idx % cols;
            const isOddRow = r % 2 === 1;
            const c = isOddRow ? cols - 1 - posInRow : posInRow;
            const nodeItem = run[idx];
            const cellX = c * (cellW + gapX) + (cellW - nodeItem.width) / 2;
            const cellY = rowY[r] + (rowHeights[r] - nodeItem.height) / 2;
            gridItems.push({ item: nodeItem, relX: cellX, relY: cellY });

            if (idx < k - 1) {
              const nextItem = run[idx + 1];
              const edgeList = directSeqEdges.get(`${nodeItem.id}->${nextItem.id}`) ?? [];
              const isRowTurn = posInRow === cols - 1;
              for (const edge of edgeList) {
                if (isRowTurn) {
                  snakeEdgeHandles.set(edge.id, {
                    sourceHandle: 'bottom-src',
                    targetHandle: 'top-tgt',
                  });
                } else if (isOddRow) {
                  snakeEdgeHandles.set(edge.id, {
                    sourceHandle: 'left-src',
                    targetHandle: 'right-tgt',
                  });
                } else {
                  snakeEdgeHandles.set(edge.id, {
                    sourceHandle: 'right-src',
                    targetHandle: 'left-tgt',
                  });
                }
              }
            }
          }

          const totalGridW = cols * cellW + (cols - 1) * gapX;
          const totalGridH = accY - gapY;
          blocks.push({ width: totalGridW, height: totalGridH, items: gridItems });
          i += k;
          continue;
        }
      }

      blocks.push({
        width: cur.width,
        height: cur.height,
        items: [{ item: cur, relX: 0, relY: 0 }],
      });
      i += 1;
    }

    const padTop = parentId ? 56 : 12;
    const padX = parentId ? 28 : 12;
    const padBottom = parentId ? 28 : 12;
    const maxBlockW = blocks.reduce((m, b) => Math.max(m, b.width), 240);

    let curY = padTop;
    const outBoxes: LayoutBox[] = [];
    for (const blk of blocks) {
      const startX = padX + (maxBlockW - blk.width) / 2;
      for (const bi of blk.items) {
        outBoxes.push({
          id: bi.item.id,
          x: startX + bi.relX,
          y: curY + bi.relY,
          width: bi.item.width,
          height: bi.item.height,
          parentId: parentId ?? undefined,
          children: bi.item.isGroup ? groupChildrenMap.get(bi.item.id) : undefined,
        });
      }
      curY += blk.height + gapY;
    }

    const totalW = Math.max(310, maxBlockW + padX * 2);
    const totalH = Math.max(96, (blocks.length > 0 ? curY - gapY : padTop) + padBottom);
    const result = { width: totalW, height: totalH, children: outBoxes };
    if (parentId !== null) {
      layoutCache.set(parentId, result);
    }
    return result;
  };

  const rootRes = buildContainer(null);
  return { rootBoxes: rootRes.children, snakeEdgeHandles };
}

export async function layoutFilteredGraph(
  graph: FilteredGraph,
  collapsedGroupIds: string[],
  nodeMatchesFocus: (node: FlowNode) => { isFocused: boolean; isDimmed: boolean },
  groupMatchesFocus: (group: FlowGroup) => { isFocused: boolean; isDimmed: boolean },
  linksByNodeId: Map<string, CrossObjectLink[]> = new Map(),
  layoutMode: FlowLayoutMode = 'vertical'
): Promise<{ nodes: Node<DiagramNodeData>[]; edges: Edge[] }> {
  if (graph.nodes.length === 0 && graph.groups.length === 0) {
    return { nodes: [], edges: [] };
  }

  const collapsedSet = new Set(collapsedGroupIds);
  const isHorizontal = layoutMode === 'horizontal';
  const layoutDirection: 'DOWN' | 'RIGHT' = isHorizontal ? 'RIGHT' : 'DOWN';

  const validIds = new Set<string>([
    ...graph.groups.map((g) => g.id),
    ...graph.nodes.map((n) => n.id),
  ]);

  let rootBoxes: LayoutBox[] = [];
  let snakeEdgeHandles = new Map<string, { sourceHandle: string; targetHandle: string }>();

  if (layoutMode === 'compact') {
    const compact = computeCompactLayout(graph, collapsedSet, linksByNodeId);
    rootBoxes = compact.rootBoxes;
    snakeEdgeHandles = compact.snakeEdgeHandles;
  } else {
    const elkNodeMap = new Map<string, ElkNode>();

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
            'elk.direction': layoutDirection,
            'elk.layered.spacing.nodeNodeBetweenLayers': isHorizontal ? '60' : '42',
            'elk.spacing.nodeNode': isHorizontal ? '36' : '28',
          },
        });
      }
    }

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

    // Omit loopBack edges from ELK's layering pass so WHILE conditions stay at the top of loop groups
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
        'elk.direction': layoutDirection,
        'elk.hierarchyHandling': 'INCLUDE_CHILDREN',
        'elk.edgeRouting': 'ORTHOGONAL',
        'elk.layered.spacing.nodeNodeBetweenLayers': isHorizontal ? '64' : '46',
        'elk.spacing.nodeNode': isHorizontal ? '36' : '32',
      },
      children: rootChildren,
      edges: elkEdges,
    };

    const laidOut = await elk.layout(rootGraph);
    const toBox = (item: ElkNode, parentId?: string): LayoutBox => ({
      id: item.id,
      x: item.x ?? 0,
      y: item.y ?? 0,
      width: item.width ?? 296,
      height: item.height ?? 80,
      parentId,
      children: item.children?.map((c) => toBox(c, item.id)),
    });
    rootBoxes = (laidOut.children ?? []).map((c) => toBox(c, undefined));
  }

  const flowNodeLookup = new Map(graph.nodes.map((n) => [n.id, n]));
  const flowGroupLookup = new Map(graph.groups.map((g) => [g.id, g]));

  // Flatten parent-before-children as required by React Flow v12+ and track absolute boxes for bypass routing
  const rfNodes: Node<DiagramNodeData>[] = [];
  const absBoxMap = new Map<string, { x: number; y: number; w: number; h: number; parentId?: string }>();

  const visitBox = (box: LayoutBox, parentId?: string, offsetX = 0, offsetY = 0) => {
    const absX = offsetX + box.x;
    const absY = offsetY + box.y;
    absBoxMap.set(box.id, { x: absX, y: absY, w: box.width, h: box.height, parentId });

    const grp = flowGroupLookup.get(box.id);
    if (grp) {
      const isCollapsed = collapsedSet.has(grp.id);
      const focusState = groupMatchesFocus(grp);
      rfNodes.push({
        id: grp.id,
        type: 'groupContainer',
        position: { x: box.x, y: box.y },
        parentId,
        extent: parentId ? 'parent' : undefined,
        style: {
          width: box.width,
          height: box.height,
        },
        data: {
          itemType: 'group',
          flowGroup: grp,
          isCollapsed,
          summary: graph.collapsedSummaries[grp.id] ?? null,
          isDimmed: focusState.isDimmed,
          isFocused: focusState.isFocused,
          layoutDirection,
        },
      });
    } else {
      const fn = flowNodeLookup.get(box.id);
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
          position: { x: box.x, y: box.y },
          parentId,
          extent: parentId ? 'parent' : undefined,
          style: {
            width: box.width,
            height: box.height,
          },
          data: {
            itemType: 'node',
            flowNode: fn,
            links: linksByNodeId.get(fn.id) ?? [],
            isDimmed: focusState.isDimmed,
            isFocused: focusState.isFocused,
            layoutDirection,
          },
        });
      }
    }

    if (box.children) {
      for (const child of box.children) {
        visitBox(child, box.id, absX, absY);
      }
    }
  };

  for (const box of rootBoxes) {
    visitBox(box, undefined, 0, 0);
  }

  // Ancestor lookup so bypass obstacle checks ignore enclosing containers of source/target
  const getAncestors = (id: string): Set<string> => {
    const ancestors = new Set<string>([id]);
    let cur = absBoxMap.get(id)?.parentId;
    while (cur) {
      ancestors.add(cur);
      cur = absBoxMap.get(cur)?.parentId;
    }
    return ancestors;
  };

  const allBoxes = Array.from(absBoxMap.entries());
  const rightChannels: Array<{ min: number; max: number }> = [];
  const leftChannels: Array<{ min: number; max: number }> = [];
  const bottomChannels: Array<{ min: number; max: number }> = [];
  const topChannels: Array<{ min: number; max: number }> = [];

  const allocLane = (lanes: Array<{ min: number; max: number }>, min: number, max: number): number => {
    let idx = 0;
    for (const prev of lanes) {
      if (Math.max(prev.min, min) <= Math.min(prev.max, max)) {
        idx++;
      }
    }
    lanes.push({ min, max });
    return idx;
  };

  const isBypassEdge = (e: FlowEdge): boolean => {
    if (snakeEdgeHandles.has(e.id)) return false;
    const src = absBoxMap.get(e.source);
    const tgt = absBoxMap.get(e.target);
    if (!src || !tgt) return false;

    const tgtNode = flowNodeLookup.get(e.target);
    const tgtGroup = tgtNode?.parentGroupId ? flowGroupLookup.get(tgtNode.parentGroupId) : flowGroupLookup.get(e.target);

    // Explicitly treat False -> End / outside-IF, Return, Break, and Catch jumps as bypasses
    if (
      e.kind === 'falseBranch' &&
      (tgtNode?.kind === 'end' || (tgtGroup?.kind !== 'ifFalse' && tgtNode?.parentGroupId !== flowNodeLookup.get(e.source)?.parentGroupId))
    ) {
      return true;
    }
    if (e.kind === 'returnExit' || e.kind === 'breakExit' || e.kind === 'catchBranch') {
      return true;
    }

    const ignored = new Set<string>([...getAncestors(e.source), ...getAncestors(e.target)]);

    if (!isHorizontal) {
      const topY = Math.min(src.y + src.h, tgt.y);
      const botY = Math.max(src.y + src.h, tgt.y);
      const srcCx = src.x + src.w / 2;
      const tgtCx = tgt.x + tgt.w / 2;
      const minX = Math.min(srcCx, tgtCx) - 120;
      const maxX = Math.max(srcCx, tgtCx) + 120;
      if (tgt.y < src.y - 4) return true;
      for (const [id, b] of allBoxes) {
        if (ignored.has(id) || flowGroupLookup.has(id)) continue;
        if (b.y + b.h > topY + 6 && b.y < botY - 6 && b.x + b.w > minX && b.x < maxX) {
          return true;
        }
      }
    } else {
      const leftX = Math.min(src.x + src.w, tgt.x);
      const rightX = Math.max(src.x + src.w, tgt.x);
      const srcCy = src.y + src.h / 2;
      const tgtCy = tgt.y + tgt.h / 2;
      const minY = Math.min(srcCy, tgtCy) - 60;
      const maxY = Math.max(srcCy, tgtCy) + 60;
      if (tgt.x < src.x - 4) return true;
      for (const [id, b] of allBoxes) {
        if (ignored.has(id) || flowGroupLookup.has(id)) continue;
        if (b.x + b.w > leftX + 6 && b.x < rightX - 6 && b.y + b.h > minY && b.y < maxY) {
          return true;
        }
      }
    }
    return false;
  };

  const rfEdges: Edge[] = graph.edges
    .filter((e) => validIds.has(e.source) && validIds.has(e.target))
    .map((e: FlowEdge) => {
      const styleMeta = getEdgeStyle(e.kind);
      const baseStyle = {
        stroke: styleMeta.stroke,
        strokeWidth: e.kind === 'sequential' ? 1.75 : 2,
        strokeDasharray: styleMeta.strokeDasharray,
      };
      const labelStyle = {
        fill: styleMeta.labelColor,
        fontSize: 11,
        fontWeight: 600,
      };
      const labelBgStyle = {
        fill: styleMeta.labelBg,
        fillOpacity: 0.9,
      };
      const markerEnd = {
        type: MarkerType.ArrowClosed,
        color: styleMeta.stroke,
        width: 16,
        height: 16,
      };

      const snakeHandles = snakeEdgeHandles.get(e.id);
      if (snakeHandles) {
        return {
          id: e.id,
          source: e.source,
          target: e.target,
          sourceHandle: snakeHandles.sourceHandle,
          targetHandle: snakeHandles.targetHandle,
          type: 'smoothstep',
          label: e.label ?? undefined,
          style: baseStyle,
          labelStyle,
          labelBgStyle,
          labelBgPadding: [6, 3] as [number, number],
          labelBgBorderRadius: 4,
          markerEnd,
          zIndex: 10,
        };
      }

      const srcBox = absBoxMap.get(e.source);
      const tgtBox = absBoxMap.get(e.target);

      if (e.kind === 'loopBack' && srcBox && tgtBox) {
        if (!isHorizontal) {
          const minY = Math.min(srcBox.y, tgtBox.y) - 10;
          const maxY = Math.max(srcBox.y + srcBox.h, tgtBox.y + tgtBox.h) + 10;
          let minLeft = Math.min(srcBox.x, tgtBox.x);
          for (const [, b] of allBoxes) {
            if (b.y + b.h >= minY && b.y <= maxY) {
              minLeft = Math.min(minLeft, b.x);
            }
          }
          const lane = allocLane(leftChannels, minY, maxY);
          const channelX = minLeft - 52 - lane * 28;
          const startPt = { x: srcBox.x, y: srcBox.y + srcBox.h / 2 };
          const endPt = { x: tgtBox.x, y: tgtBox.y + tgtBox.h / 2 };
          return {
            id: e.id,
            source: e.source,
            target: e.target,
            sourceHandle: 'left-src',
            targetHandle: 'left-tgt',
            type: 'elkRouted',
            animated: true,
            label: e.label ?? undefined,
            data: {
              elkPoints: [startPt, { x: channelX, y: startPt.y }, { x: channelX, y: endPt.y }, endPt],
              labelPosition: { x: channelX, y: (startPt.y + endPt.y) / 2 },
              labelBgColor: styleMeta.labelBg,
            },
            style: baseStyle,
            labelStyle,
            markerEnd,
            zIndex: 25,
          };
        }

        const minX = Math.min(srcBox.x, tgtBox.x) - 10;
        const maxX = Math.max(srcBox.x + srcBox.w, tgtBox.x + tgtBox.w) + 10;
        let minTop = Math.min(srcBox.y, tgtBox.y);
        for (const [, b] of allBoxes) {
          if (b.x + b.w >= minX && b.x <= maxX) {
            minTop = Math.min(minTop, b.y);
          }
        }
        const lane = allocLane(topChannels, minX, maxX);
        const channelY = minTop - 52 - lane * 28;
        const startPt = { x: srcBox.x + srcBox.w / 2, y: srcBox.y };
        const endPt = { x: tgtBox.x + tgtBox.w / 2, y: tgtBox.y };
        return {
          id: e.id,
          source: e.source,
          target: e.target,
          sourceHandle: 'top-src',
          targetHandle: 'top-tgt',
          type: 'elkRouted',
          animated: true,
          label: e.label ?? undefined,
          data: {
            elkPoints: [startPt, { x: startPt.x, y: channelY }, { x: endPt.x, y: channelY }, endPt],
            labelPosition: { x: (startPt.x + endPt.x) / 2, y: channelY },
            labelBgColor: styleMeta.labelBg,
          },
          style: baseStyle,
          labelStyle,
          markerEnd,
          zIndex: 25,
        };
      }

      if (srcBox && tgtBox && isBypassEdge(e)) {
        if (!isHorizontal) {
          const minY = Math.min(srcBox.y, tgtBox.y) - 10;
          const maxY = Math.max(srcBox.y + srcBox.h, tgtBox.y + tgtBox.h) + 10;
          let maxRight = Math.max(srcBox.x + srcBox.w, tgtBox.x + tgtBox.w);
          for (const [, b] of allBoxes) {
            if (b.y + b.h >= minY && b.y <= maxY) {
              maxRight = Math.max(maxRight, b.x + b.w);
            }
          }
          const lane = allocLane(rightChannels, minY, maxY);
          const channelX = maxRight + 56 + lane * 30;
          const startPt = { x: srcBox.x + srcBox.w, y: srcBox.y + srcBox.h / 2 };
          const endPt = { x: tgtBox.x + tgtBox.w, y: tgtBox.y + tgtBox.h / 2 };
          return {
            id: e.id,
            source: e.source,
            target: e.target,
            sourceHandle: 'right-src',
            targetHandle: 'right-tgt',
            type: 'elkRouted',
            label: e.label ?? undefined,
            data: {
              elkPoints: [startPt, { x: channelX, y: startPt.y }, { x: channelX, y: endPt.y }, endPt],
              labelPosition: {
                x: startPt.x + Math.min(84, Math.max(40, (channelX - startPt.x) * 0.45)),
                y: startPt.y,
              },
              labelBgColor: styleMeta.labelBg,
            },
            style: baseStyle,
            labelStyle,
            markerEnd,
            zIndex: 25,
          };
        }

        const minX = Math.min(srcBox.x, tgtBox.x) - 10;
        const maxX = Math.max(srcBox.x + srcBox.w, tgtBox.x + tgtBox.w) + 10;
        let maxBottom = Math.max(srcBox.y + srcBox.h, tgtBox.y + tgtBox.h);
        for (const [, b] of allBoxes) {
          if (b.x + b.w >= minX && b.x <= maxX) {
            maxBottom = Math.max(maxBottom, b.y + b.h);
          }
        }
        const lane = allocLane(bottomChannels, minX, maxX);
        const channelY = maxBottom + 56 + lane * 30;
        const startPt = { x: srcBox.x + srcBox.w / 2, y: srcBox.y + srcBox.h };
        const endPt = { x: tgtBox.x + tgtBox.w / 2, y: tgtBox.y + tgtBox.h };
        return {
          id: e.id,
          source: e.source,
          target: e.target,
          sourceHandle: 'bottom-src',
          targetHandle: 'bottom-tgt',
          type: 'elkRouted',
          label: e.label ?? undefined,
          data: {
            elkPoints: [startPt, { x: startPt.x, y: channelY }, { x: endPt.x, y: channelY }, endPt],
            labelPosition: {
              x: startPt.x,
              y: startPt.y + Math.min(54, Math.max(26, (channelY - startPt.y) * 0.45)),
            },
            labelBgColor: styleMeta.labelBg,
          },
          style: baseStyle,
          labelStyle,
          markerEnd,
          zIndex: 25,
        };
      }

      return {
        id: e.id,
        source: e.source,
        target: e.target,
        sourceHandle: isHorizontal ? 'right-src' : 'bottom-src',
        targetHandle: isHorizontal ? 'left-tgt' : 'top-tgt',
        type: 'smoothstep',
        animated: false,
        label: e.label ?? undefined,
        style: baseStyle,
        labelStyle,
        labelBgStyle,
        labelBgPadding: [6, 3] as [number, number],
        labelBgBorderRadius: 4,
        markerEnd,
        zIndex: 10,
      };
    });

  return { nodes: rfNodes, edges: rfEdges };
}
