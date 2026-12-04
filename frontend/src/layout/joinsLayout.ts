import type { ElkExtendedEdge, ElkNode, ElkPort } from 'elkjs/lib/elk-api.js';
import { MarkerType, type Edge, type Node } from '@xyflow/react';
import { elk } from './elkInstance';
import type {
  FlowEdge,
  FlowNode,
  JoinBranchSummary,
  JoinEdgeKind,
  JoinGraph,
  JoinGraphEdge,
  JoinTableNode,
  SelectedColumnInfo,
  TableSelectedColumn,
  ViewProjectionSummary,
} from '../types/flowGraph';
import type { ElkPoint } from '../components/edges/ElkRoutedEdge';

export function getSelectedColumnMappings(table: JoinTableNode): TableSelectedColumn[] {
  return table.selectedColumnMappings?.length
    ? table.selectedColumnMappings
    : (table.selectedColumns ?? []).map((col) => ({
        sourceColumn: col,
        outputName: null,
        isComputed: false,
      }));
}

export const VIEW_OUTPUT_NODE_ID = '__view_output__';

// Deterministic geometry shared with JoinTableNode & JoinViewOutputNode so ELK FIXED_POS ports align 1:1 with handles
export const JOIN_CARD_WIDTH = 276;
export const JOIN_HEADER_H = 34;
export const JOIN_BODY_PAD_TOP = 6;
export const JOIN_KEY_ROW_H = 22;
export const JOIN_EXTRA_ROW_H = 16;
export const JOIN_SEL_DIVIDER_H = 9;
export const JOIN_SEL_ROW_H = 20;
export const JOIN_BODY_PAD_BOTTOM = 6;
export const JOIN_MAX_VISIBLE_KEYS = 5;
export const JOIN_MAX_VISIBLE_SEL = 5;

export const PROJ_CARD_WIDTH = 328;
export const PROJ_HEADER_H = 36;
export const PROJ_BODY_PAD_TOP = 6;
export const PROJ_ROW_H = 22;
export const PROJ_BODY_PAD_BOTTOM = 6;
export const PROJ_FOOTER_H = 26;
export const PROJ_MAX_VISIBLE_COLS = 12;

export function joinKeyRowCenterY(rowIdx: number): number {
  return 1 + JOIN_HEADER_H + JOIN_BODY_PAD_TOP + rowIdx * JOIN_KEY_ROW_H + JOIN_KEY_ROW_H / 2;
}

export function projRowCenterY(rowIdx: number): number {
  return 1 + PROJ_HEADER_H + PROJ_BODY_PAD_TOP + rowIdx * PROJ_ROW_H + PROJ_ROW_H / 2;
}

export function computeJoinTableDimensions(tbl: JoinTableNode): {
  width: number;
  height: number;
  selPortY: number;
} {
  const visibleKeysCount = Math.min(tbl.joinColumns.length, JOIN_MAX_VISIBLE_KEYS);
  const keyRowsCount = Math.max(1, visibleKeysCount);
  const extraKeysH = tbl.joinColumns.length > JOIN_MAX_VISIBLE_KEYS ? JOIN_EXTRA_ROW_H : 0;
  const keysH = keyRowsCount * JOIN_KEY_ROW_H + extraKeysH;

  const selCount = tbl.selectedColumnMappings?.length ?? tbl.selectedColumns?.length ?? 0;
  const visibleSelCount = Math.min(selCount, JOIN_MAX_VISIBLE_SEL);
  const extraSelH = selCount > JOIN_MAX_VISIBLE_SEL ? JOIN_EXTRA_ROW_H : 0;
  const selH = visibleSelCount > 0 ? JOIN_SEL_DIVIDER_H + visibleSelCount * JOIN_SEL_ROW_H + extraSelH : 0;

  const height = 2 + JOIN_HEADER_H + JOIN_BODY_PAD_TOP + keysH + selH + JOIN_BODY_PAD_BOTTOM;
  const selPortY =
    visibleSelCount > 0
      ? 1 + JOIN_HEADER_H + JOIN_BODY_PAD_TOP + keysH + JOIN_SEL_DIVIDER_H + (visibleSelCount * JOIN_SEL_ROW_H) / 2
      : height - 16;

  return { width: JOIN_CARD_WIDTH, height, selPortY };
}

export interface JoinTableNodeData extends Record<string, unknown> {
  itemType: 'joinTable';
  table: JoinTableNode;
  isFocused: boolean;
  isDimmed: boolean;
  activeDmlOp?: 'insert' | 'update' | 'delete' | 'merge' | null;
  connectedHandles: string[];
}

export interface JoinViewOutputNodeData extends Record<string, unknown> {
  itemType: 'joinViewOutput';
  projection: ViewProjectionSummary;
  highlightedCol: string | null;
  isDimmed: boolean;
  inputPorts: Array<{ id: string; y: number }>;
  onOpenInspector?: (proj: ViewProjectionSummary) => void;
  onSelectColumn?: (proj: ViewProjectionSummary, col: SelectedColumnInfo) => void;
}

export interface JoinCteGroupNodeData extends Record<string, unknown> {
  itemType: 'joinCteGroup';
  branch: JoinBranchSummary;
  cteName: string;
  colCount: number;
  hasInput: boolean;
  hasOutput: boolean;
  onFocusBranch?: (branchId: string) => void;
}

export type JoinNodeData = JoinTableNodeData | JoinViewOutputNodeData | JoinCteGroupNodeData;

export interface LayoutJoinOptions {
  showFilterSubqueries: boolean;
  selectedBranchId: string | null;
  highlightedProjectionCol: string | null;
  flowNodes?: FlowNode[];
  flowEdges?: FlowEdge[];
  onFocusBranch?: (branchId: string) => void;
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

interface NodeBox {
  x: number;
  y: number;
  w: number;
  h: number;
}

function overlapsBox(
  cx: number,
  cy: number,
  w: number,
  h: number,
  box: NodeBox,
  padX = 10,
  padY = 6
): boolean {
  const x1 = cx - w / 2;
  const x2 = cx + w / 2;
  const y1 = cy - h / 2;
  const y2 = cy + h / 2;
  return x1 < box.x + box.w + padX && x2 > box.x - padX && y1 < box.y + box.h + padY && y2 > box.y - padY;
}

function pickBestHorizontalCandidate(
  pts: ElkPoint[],
  labelW: number,
  nodeBoxes: NodeBox[]
): ElkPoint {
  if (pts.length < 2) return { x: 0, y: 0 };

  let bestScore = Number.NEGATIVE_INFINITY;
  let bestPt: ElkPoint = {
    x: (pts[0].x + pts[pts.length - 1].x) / 2,
    y: (pts[0].y + pts[pts.length - 1].y) / 2,
  };

  for (let i = 0; i < pts.length - 1; i++) {
    const a = pts[i];
    const b = pts[i + 1];
    const dx = b.x - a.x;
    const dy = b.y - a.y;
    const len = Math.hypot(dx, dy);
    if (len < 16) continue;

    const isHorizontal = Math.abs(dy) < 1.5;
    // Evaluate segment midpoint as primary label anchor
    const cx = (a.x + b.x) / 2;
    const cy = (a.y + b.y) / 2;
    const hitsNode = nodeBoxes.some((box) => overlapsBox(cx, cy, labelW, 20, box, 12, 8));

    let score = len;
    if (isHorizontal) score += 250;
    if (len >= 52) score += 120;
    if (hitsNode) score -= 900;

    if (score > bestScore) {
      bestScore = score;
      bestPt = { x: cx, y: cy };
    }
  }

  return bestPt;
}

function computeProjectionHeight(proj: ViewProjectionSummary, portCount = 1): number {
  const visibleProjCols = proj.columns.slice(0, PROJ_MAX_VISIBLE_COLS);
  const visibleProjRows = Math.max(1, visibleProjCols.length);
  const projFooterHeight = proj.columns.length > PROJ_MAX_VISIBLE_COLS ? PROJ_FOOTER_H : 0;
  const minBodyHeightForPorts =
    portCount > visibleProjRows
      ? Math.max(visibleProjRows * PROJ_ROW_H, portCount * 18)
      : visibleProjRows * PROJ_ROW_H;
  return 2 + PROJ_HEADER_H + PROJ_BODY_PAD_TOP + minBodyHeightForPorts + PROJ_BODY_PAD_BOTTOM + projFooterHeight;
}

function allocateClearLabelPosition(
  pts: ElkPoint[],
  label: string,
  nodeBoxes: NodeBox[],
  placedLabels: Array<{ x1: number; y1: number; x2: number; y2: number }>
): ElkPoint | undefined {
  if (!pts || pts.length < 2 || !label) return undefined;
  const estW = Math.min(200, Math.max(48, label.length * 6.4 + 14));
  const estH = 22;
  const base = pickBestHorizontalCandidate(pts, estW, nodeBoxes);

  for (const dy of [0, -24, 24, -48, 48, -72, 72]) {
    const cy = base.y + dy;
    const hitNode = nodeBoxes.some((box) => overlapsBox(base.x, cy, estW, estH, box, 8, 4));
    if (hitNode && dy !== 0) continue;

    const x1 = base.x - estW / 2 - 4;
    const x2 = base.x + estW / 2 + 4;
    const y1 = cy - estH / 2 - 2;
    const y2 = cy + estH / 2 + 2;
    const hitLabel = placedLabels.some((p) => x1 < p.x2 && x2 > p.x1 && y1 < p.y2 && y2 > p.y1);
    if (!hitLabel) {
      placedLabels.push({ x1, y1, x2, y2 });
      return { x: base.x, y: cy };
    }
  }

  placedLabels.push({
    x1: base.x - estW / 2,
    y1: base.y - estH / 2,
    x2: base.x + estW / 2,
    y2: base.y + estH / 2,
  });
  return base;
}

export async function layoutJoinGraph(
  joinGraph: JoinGraph,
  selectedTableId: string | null,
  selectedEdgeId: string | null,
  options: LayoutJoinOptions
): Promise<{ nodes: Node<JoinNodeData>[]; edges: Edge[] }> {
  const branches = joinGraph.branches ?? [];
  const isMultiCteAllView =
    !options.selectedBranchId &&
    branches.length >= 2 &&
    branches.every((b) => b.statementKind === 'cte');

  if (isMultiCteAllView) {
    return layoutGroupedCteJoinGraph(joinGraph, branches, selectedTableId, selectedEdgeId, options);
  }

  return layoutSingleJoinScope(joinGraph, selectedTableId, selectedEdgeId, options, '');
}

async function layoutGroupedCteJoinGraph(
  joinGraph: JoinGraph,
  branches: JoinBranchSummary[],
  selectedTableId: string | null,
  selectedEdgeId: string | null,
  options: LayoutJoinOptions
): Promise<{ nodes: Node<JoinNodeData>[]; edges: Edge[] }> {
  const PAD_X = 26;
  const PAD_TOP = 50;
  const PAD_BOTTOM = 26;

  // Pass 1: lay out each CTE join graph cleanly in its own local scope
  const innerLayouts = await Promise.all(
    branches.map(async (branch) => {
      const scope = await layoutSingleJoinScope(
        joinGraph,
        selectedTableId,
        selectedEdgeId,
        { ...options, selectedBranchId: branch.id },
        `${branch.id}::`
      );

      let minX = Number.POSITIVE_INFINITY;
      let minY = Number.POSITIVE_INFINITY;
      let maxX = Number.NEGATIVE_INFINITY;
      let maxY = Number.NEGATIVE_INFINITY;

      for (const n of scope.nodes) {
        const w = Number(n.style?.width ?? JOIN_CARD_WIDTH);
        const h = Number(n.style?.height ?? 100);
        minX = Math.min(minX, n.position.x);
        minY = Math.min(minY, n.position.y);
        maxX = Math.max(maxX, n.position.x + w);
        maxY = Math.max(maxY, n.position.y + h);
      }

      for (const e of scope.edges) {
        const data = e.data as { elkPoints?: ElkPoint[]; labelPosition?: ElkPoint } | undefined;
        for (const pt of data?.elkPoints ?? []) {
          minX = Math.min(minX, pt.x - 8);
          minY = Math.min(minY, pt.y - 8);
          maxX = Math.max(maxX, pt.x + 8);
          maxY = Math.max(maxY, pt.y + 8);
        }
        if (data?.labelPosition) {
          minX = Math.min(minX, data.labelPosition.x - 56);
          minY = Math.min(minY, data.labelPosition.y - 14);
          maxX = Math.max(maxX, data.labelPosition.x + 56);
          maxY = Math.max(maxY, data.labelPosition.y + 14);
        }
      }

      if (!Number.isFinite(minX)) {
        minX = 0;
        minY = 0;
        maxX = 320;
        maxY = 120;
      }

      const width = Math.max(360, maxX - minX + PAD_X * 2);
      const height = Math.max(160, maxY - minY + PAD_TOP + PAD_BOTTOM);
      const proj = joinGraph.projections?.find((p) => p.branchId === branch.id) ?? null;

      return {
        branch,
        groupId: `group__${branch.id}`,
        cteName: branch.targetTable ?? branch.label,
        colCount: proj?.columns.length ?? 0,
        scope,
        minX,
        minY,
        width,
        height,
      };
    })
  );

  // Discover inter-CTE flow edges (including hop labels across 0-join intermediate CTEs like main_data / pack_info)
  const finalSelectProj = joinGraph.projections?.find((p) => p.branchId === 'final_select') ?? null;
  const infoByNodeId = new Map<string, (typeof innerLayouts)[number]>();
  const infoByGroupId = new Map<string, (typeof innerLayouts)[number]>();
  for (const info of innerLayouts) {
    infoByGroupId.set(info.groupId, info);
    if (info.branch.nodeId) infoByNodeId.set(info.branch.nodeId, info);
  }

  interface OuterCteEdge {
    id: string;
    source: string;
    target: string;
    label: string;
    isFinal: boolean;
  }

  const outerEdges: OuterCteEdge[] = [];
  const seenOuterEdgeKeys = new Set<string>();
  const flowNodes = options.flowNodes ?? [];
  const flowEdges = options.flowEdges ?? [];

  const flowNodeById = new Map(flowNodes.map((n) => [n.id, n]));
  const finalSelectNodeId = finalSelectProj
    ? flowNodes.find(
        (n) =>
          n.kind === 'select' &&
          (n.label === 'Final SELECT' ||
            (!n.label.startsWith('CTE ') && n.span.startLine === finalSelectProj.startLine))
      )?.id ?? null
    : null;

  if (flowNodes.length > 0 && flowEdges.length > 0) {
    const outFlowMap = new Map<string, string[]>();
    for (const fe of flowEdges) {
      const arr = outFlowMap.get(fe.source) ?? [];
      arr.push(fe.target);
      outFlowMap.set(fe.source, arr);
    }

    for (const srcInfo of innerLayouts) {
      const startNodeId = srcInfo.branch.nodeId;
      if (!startNodeId) continue;

      const queue: Array<{ id: string; vias: string[] }> = [];
      const visited = new Set<string>([startNodeId]);
      for (const nxt of outFlowMap.get(startNodeId) ?? []) {
        queue.push({ id: nxt, vias: [] });
      }

      while (queue.length > 0) {
        const cur = queue.shift()!;
        if (visited.has(cur.id)) continue;
        visited.add(cur.id);

        const dstInfo = infoByNodeId.get(cur.id);
        if (dstInfo && dstInfo.groupId !== srcInfo.groupId) {
          const edgeKey = `${srcInfo.groupId}->${dstInfo.groupId}`;
          if (!seenOuterEdgeKeys.has(edgeKey)) {
            seenOuterEdgeKeys.add(edgeKey);
            const label = cur.vias.length > 0 ? `via ${cur.vias.join(' → ')}` : srcInfo.cteName;
            outerEdges.push({
              id: `__cte_outer_${outerEdges.length + 1}`,
              source: srcInfo.groupId,
              target: dstInfo.groupId,
              label,
              isFinal: false,
            });
          }
          continue;
        }

        const fNode = flowNodeById.get(cur.id);
        if (!fNode) continue;

        if (finalSelectProj && (cur.id === finalSelectNodeId || fNode.label === 'Final SELECT')) {
          const edgeKey = `${srcInfo.groupId}->${VIEW_OUTPUT_NODE_ID}`;
          if (!seenOuterEdgeKeys.has(edgeKey)) {
            seenOuterEdgeKeys.add(edgeKey);
            const label = cur.vias.length > 0 ? `via ${cur.vias.join(' → ')}` : srcInfo.cteName;
            outerEdges.push({
              id: `__cte_outer_${outerEdges.length + 1}`,
              source: srcInfo.groupId,
              target: VIEW_OUTPUT_NODE_ID,
              label,
              isFinal: true,
            });
          }
          continue;
        }

        if (fNode.kind === 'select') {
          const viaName = fNode.label.replace(/^CTE\s+/i, '').trim();
          const nextVias = viaName && viaName !== srcInfo.cteName ? [...cur.vias, viaName] : cur.vias;
          for (const nxt of outFlowMap.get(cur.id) ?? []) {
            if (!visited.has(nxt)) queue.push({ id: nxt, vias: nextVias });
          }
        }
      }
    }
  }

  // Track which groups have incoming/outgoing inter-CTE connections for handle styling
  const groupHasInput = new Set<string>();
  const groupHasOutput = new Set<string>();
  for (const oe of outerEdges) {
    groupHasOutput.add(oe.source);
    if (!oe.isFinal) groupHasInput.add(oe.target);
  }

  // Pass 2: outer ELK layout of CTE group boxes + Final SELECT output card
  const outerElkNodes: ElkNode[] = innerLayouts.map((info) => ({
    id: info.groupId,
    width: info.width,
    height: info.height,
    ports: [
      {
        id: `${info.groupId}__cte-in`,
        x: 0,
        y: info.height / 2,
        width: 1,
        height: 1,
        layoutOptions: { 'elk.port.side': 'WEST' },
      },
      {
        id: `${info.groupId}__cte-out`,
        x: info.width,
        y: info.height / 2,
        width: 1,
        height: 1,
        layoutOptions: { 'elk.port.side': 'EAST' },
      },
    ],
    layoutOptions: { 'elk.portConstraints': 'FIXED_POS' },
  }));

  const finalFeedEdges = outerEdges.filter((e) => e.isFinal);
  const finalInputPorts: Array<{ id: string; y: number }> = [];
  const finalTargetHandleByEdgeId = new Map<string, string>();
  let finalCardDims: { width: number; height: number } | null = null;

  if (finalSelectProj) {
    const portCount = Math.max(1, finalFeedEdges.length);
    const height = computeProjectionHeight(finalSelectProj, portCount);
    finalCardDims = { width: PROJ_CARD_WIDTH, height };

    const visibleRows = Math.max(1, Math.min(PROJ_MAX_VISIBLE_COLS, finalSelectProj.columns.length));
    const bodyUsableH = visibleRows * PROJ_ROW_H;
    const ports: ElkPort[] = [];

    if (finalFeedEdges.length === 0) {
      finalInputPorts.push({ id: 'proj-in-0', y: projRowCenterY(0) });
      ports.push({
        id: `${VIEW_OUTPUT_NODE_ID}__proj-in-0`,
        x: 0,
        y: projRowCenterY(0),
        width: 1,
        height: 1,
        layoutOptions: { 'elk.port.side': 'WEST' },
      });
    } else {
      finalFeedEdges.forEach((edge, idx) => {
        const portId = `proj-in-${idx}`;
        const y =
          finalFeedEdges.length === 1
            ? height / 2
            : 1 + PROJ_HEADER_H + PROJ_BODY_PAD_TOP + (bodyUsableH / finalFeedEdges.length) * (idx + 0.5);
        finalInputPorts.push({ id: portId, y });
        finalTargetHandleByEdgeId.set(edge.id, portId);
        ports.push({
          id: `${VIEW_OUTPUT_NODE_ID}__${portId}`,
          x: 0,
          y,
          width: 1,
          height: 1,
          layoutOptions: { 'elk.port.side': 'WEST' },
        });
      });
    }

    outerElkNodes.push({
      id: VIEW_OUTPUT_NODE_ID,
      width: PROJ_CARD_WIDTH,
      height,
      ports,
      layoutOptions: { 'elk.portConstraints': 'FIXED_POS' },
    });
  }

  const outerElkEdges: ElkExtendedEdge[] = outerEdges.map((oe) => ({
    id: oe.id,
    sources: [`${oe.source}__cte-out`],
    targets: [
      oe.isFinal
        ? `${VIEW_OUTPUT_NODE_ID}__${finalTargetHandleByEdgeId.get(oe.id) ?? 'proj-in-0'}`
        : `${oe.target}__cte-in`,
    ],
  }));

  const outerRoot: ElkNode = {
    id: 'joins-cte-outer-root',
    layoutOptions: {
      'elk.algorithm': 'layered',
      'elk.direction': 'RIGHT',
      'elk.edgeRouting': 'ORTHOGONAL',
      'elk.layered.nodePlacement.strategy': 'NETWORK_SIMPLEX',
      'elk.layered.spacing.nodeNodeBetweenLayers': '165',
      'elk.layered.spacing.edgeNodeBetweenLayers': '38',
      'elk.layered.spacing.edgeEdgeBetweenLayers': '24',
      'elk.spacing.nodeNode': '54',
      'elk.spacing.edgeNode': '32',
      'elk.spacing.edgeEdge': '22',
      'elk.layered.mergeEdges': 'false',
    },
    children: outerElkNodes,
    edges: outerElkEdges,
  };

  const laidOutOuter = await elk.layout(outerRoot);
  const outerPosMap = new Map<string, { x: number; y: number }>();
  const outerBoxes: NodeBox[] = [];
  for (const child of laidOutOuter.children ?? []) {
    const x = child.x ?? 0;
    const y = child.y ?? 0;
    outerPosMap.set(child.id, { x, y });
    outerBoxes.push({ x, y, w: child.width ?? 360, h: child.height ?? 160 });
  }

  const outerPointsMap = new Map<string, ElkPoint[]>();
  for (const le of laidOutOuter.edges ?? []) {
    const sec = le.sections?.[0];
    if (sec) {
      outerPointsMap.set(le.id, [sec.startPoint, ...(sec.bendPoints ?? []), sec.endPoint]);
    }
  }

  const finalNodes: Node<JoinNodeData>[] = [];
  const finalEdges: Edge[] = [];

  for (const info of innerLayouts) {
    const pos = outerPosMap.get(info.groupId) ?? { x: 0, y: 0 };
    const dx = -info.minX + PAD_X;
    const dy = -info.minY + PAD_TOP;

    // Parent CTE group container MUST precede its child nodes in React Flow
    finalNodes.push({
      id: info.groupId,
      type: 'joinCteGroup',
      position: { x: pos.x, y: pos.y },
      zIndex: 0,
      style: { width: info.width, height: info.height },
      data: {
        itemType: 'joinCteGroup',
        branch: info.branch,
        cteName: info.cteName,
        colCount: info.colCount,
        hasInput: groupHasInput.has(info.groupId),
        hasOutput: groupHasOutput.has(info.groupId),
        onFocusBranch: options.onFocusBranch,
      },
    });

    for (const cn of info.scope.nodes) {
      finalNodes.push({
        ...cn,
        parentId: info.groupId,
        extent: 'parent',
        position: {
          x: cn.position.x + dx,
          y: cn.position.y + dy,
        },
      });
    }

    const shiftX = pos.x + dx;
    const shiftY = pos.y + dy;
    for (const ce of info.scope.edges) {
      const cData = (ce.data ?? {}) as { elkPoints?: ElkPoint[]; labelPosition?: ElkPoint };
      const shiftedPoints = cData.elkPoints?.map((pt) => ({ x: pt.x + shiftX, y: pt.y + shiftY }));
      const shiftedLabelPos = cData.labelPosition
        ? { x: cData.labelPosition.x + shiftX, y: cData.labelPosition.y + shiftY }
        : undefined;
      finalEdges.push({
        ...ce,
        data: {
          ...ce.data,
          ...(shiftedPoints ? { elkPoints: shiftedPoints } : {}),
          ...(shiftedLabelPos ? { labelPosition: shiftedLabelPos } : {}),
        },
      });
    }
  }

  if (finalSelectProj && finalCardDims) {
    const fPos = outerPosMap.get(VIEW_OUTPUT_NODE_ID) ?? { x: 0, y: 0 };
    finalNodes.push({
      id: VIEW_OUTPUT_NODE_ID,
      type: 'joinViewOutput',
      position: { x: fPos.x, y: fPos.y },
      zIndex: 20,
      style: { width: finalCardDims.width, height: finalCardDims.height },
      data: {
        itemType: 'joinViewOutput',
        projection: finalSelectProj,
        highlightedCol: options.highlightedProjectionCol,
        isDimmed: false,
        inputPorts: finalInputPorts,
        onOpenInspector: options.onOpenProjectionInspector,
        onSelectColumn: options.onSelectProjectionColumn,
      },
    });
  }

  const placedOuterLabels: Array<{ x1: number; y1: number; x2: number; y2: number }> = [];
  for (const oe of outerEdges) {
    const pts = outerPointsMap.get(oe.id) ?? [];
    const targetHandle = oe.isFinal ? (finalTargetHandleByEdgeId.get(oe.id) ?? 'proj-in-0') : 'cte-in';
    const stroke = oe.isFinal ? '#22d3ee' : '#a78bfa';
    finalEdges.push({
      id: oe.id,
      source: oe.source,
      target: oe.target,
      sourceHandle: 'cte-out',
      targetHandle,
      type: 'elkRouted',
      label: oe.label,
      data: {
        elkPoints: pts,
        labelPosition: allocateClearLabelPosition(pts, oe.label, outerBoxes, placedOuterLabels),
      },
      style: {
        stroke,
        strokeWidth: 2.2,
        opacity: 0.92,
      },
      labelStyle: {
        opacity: 0.96,
      },
      markerEnd: {
        type: MarkerType.ArrowClosed,
        color: stroke,
        width: 14,
        height: 14,
      },
      zIndex: 5,
    });
  }

  return { nodes: finalNodes, edges: finalEdges };
}

async function layoutSingleJoinScope(
  joinGraph: JoinGraph,
  selectedTableId: string | null,
  selectedEdgeId: string | null,
  options: LayoutJoinOptions,
  idPrefix: string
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
  const keyIndexLookup = new Map<string, Map<string, number>>();
  const tablePortMap = new Map<string, Map<string, number>>();

  // Precompute table dimensions and exact port coordinates
  for (const tbl of visibleTables) {
    const dims = computeJoinTableDimensions(tbl);
    nodeDims.set(tbl.id, { width: dims.width, height: dims.height });

    const kMap = new Map<string, number>();
    const pMap = new Map<string, number>();
    const visibleKeys = tbl.joinColumns.slice(0, JOIN_MAX_VISIBLE_KEYS);
    if (visibleKeys.length === 0) {
      const y0 = joinKeyRowCenterY(0);
      pMap.set('key-l-0', y0);
      pMap.set('key-r-0', y0);
    } else {
      visibleKeys.forEach((col, idx) => {
        kMap.set(col.toLowerCase(), idx);
        const y = joinKeyRowCenterY(idx);
        pMap.set(`key-l-${idx}`, y);
        pMap.set(`key-r-${idx}`, y);
      });
    }
    pMap.set('sel-r', dims.selPortY);
    keyIndexLookup.set(tbl.id, kMap);
    tablePortMap.set(tbl.id, pMap);
  }

  // Track port usage so edges sharing common keys (e.g. `plant`) distribute cleanly across distinguishing keys
  const handleUsage = new Map<string, number>();
  const bumpUsage = (tableId: string, handleId: string) => {
    const k = `${tableId}::${handleId}`;
    handleUsage.set(k, (handleUsage.get(k) ?? 0) + 1);
  };
  const getUsage = (tableId: string, handleId: string) => handleUsage.get(`${tableId}::${handleId}`) ?? 0;

  const validIds = new Set(visibleTables.map((t) => t.id));
  const joinHandleAssignments = new Map<string, { sourceHandle: string; targetHandle: string }>();
  const connectedHandlesByTable = new Map<string, Set<string>>();
  const markHandleConnected = (tableId: string, handleId: string) => {
    let set = connectedHandlesByTable.get(tableId);
    if (!set) {
      set = new Set();
      connectedHandlesByTable.set(tableId, set);
    }
    set.add(handleId);
  };

  for (const edge of visibleEdges) {
    if (!validIds.has(edge.sourceTableId) || !validIds.has(edge.targetTableId)) continue;
    const srcKeyMap = keyIndexLookup.get(edge.sourceTableId);
    const tgtKeyMap = keyIndexLookup.get(edge.targetTableId);

    let bestSrcHandle = 'key-r-0';
    let bestTgtHandle = 'key-l-0';
    let bestCombinedScore = Number.MAX_SAFE_INTEGER;

    for (const pair of edge.columnPairs) {
      const sIdx = srcKeyMap?.get(pair.leftColumn.toLowerCase());
      const tIdx = tgtKeyMap?.get(pair.rightColumn.toLowerCase());
      const sHandle = sIdx !== undefined ? `key-r-${sIdx}` : 'key-r-0';
      const tHandle = tIdx !== undefined ? `key-l-${tIdx}` : 'key-l-0';
      const score =
        getUsage(edge.sourceTableId, sHandle) +
        getUsage(edge.targetTableId, tHandle) +
        (sIdx === undefined ? 5 : 0) +
        (tIdx === undefined ? 5 : 0);

      if (score < bestCombinedScore) {
        bestCombinedScore = score;
        bestSrcHandle = sHandle;
        bestTgtHandle = tHandle;
      }
    }

    bumpUsage(edge.sourceTableId, bestSrcHandle);
    bumpUsage(edge.targetTableId, bestTgtHandle);
    joinHandleAssignments.set(edge.id, { sourceHandle: bestSrcHandle, targetHandle: bestTgtHandle });
    markHandleConnected(edge.sourceTableId, bestSrcHandle);
    markHandleConnected(edge.targetTableId, bestTgtHandle);
  }

  // Projection links & per-table dedicated target ports on JoinViewOutputNode
  const projectionLinks: Array<{ table: JoinTableNode; cols: SelectedColumnInfo[]; prefRowIdx: number }> = [];
  const viewOutputInputPorts: Array<{ id: string; y: number }> = [];
  const projTargetHandleByTableId = new Map<string, string>();

  if (showOutputCard && primaryProjection) {
    const visibleProjCols = primaryProjection.columns.slice(0, PROJ_MAX_VISIBLE_COLS);
    const firstColIndexByTable = new Map<string, number>();
    visibleProjCols.forEach((col, idx) => {
      if (!col.sourceTable) return;
      const key = col.sourceTable.toLowerCase();
      if (!firstColIndexByTable.has(key)) {
        firstColIndexByTable.set(key, idx);
      }
    });

    for (const tbl of visibleTables) {
      if (tbl.isFilterOnly) continue;
      const matchedCols = colsBySourceTable.get(tbl.tableName.toLowerCase()) ?? [];
      if (matchedCols.length > 0 || (tbl.selectedColumns?.length ?? 0) > 0) {
        const prefRowIdx = firstColIndexByTable.get(tbl.tableName.toLowerCase()) ?? 0;
        projectionLinks.push({ table: tbl, cols: matchedCols, prefRowIdx });
      }
    }

    if (projectionLinks.length === 0 && primaryProjection.operationKind === 'insert') {
      visibleTables.forEach((tbl, idx) => {
        if (!tbl.isFilterOnly) {
          projectionLinks.push({ table: tbl, cols: [], prefRowIdx: idx % Math.max(1, visibleProjCols.length) });
        }
      });
    }

    // Sort so edges align naturally top-to-bottom with their target output rows
    projectionLinks.sort((a, b) => a.prefRowIdx - b.prefRowIdx);

    const visibleProjRows = Math.max(1, visibleProjCols.length);
    const projHeight = computeProjectionHeight(primaryProjection, projectionLinks.length);
    const minBodyHeightForPorts =
      projectionLinks.length > visibleProjRows
        ? Math.max(visibleProjRows * PROJ_ROW_H, projectionLinks.length * 18)
        : visibleProjRows * PROJ_ROW_H;
    nodeDims.set(VIEW_OUTPUT_NODE_ID, { width: PROJ_CARD_WIDTH, height: projHeight });

    if (projectionLinks.length > visibleProjRows && visibleProjRows <= 2) {
      // Distribute evenly when many tables feed a 0-2 column DML card (e.g. INSERT SELECT *)
      const usableH = minBodyHeightForPorts;
      const step = usableH / projectionLinks.length;
      projectionLinks.forEach((link, idx) => {
        const portId = `proj-in-${idx}`;
        const y = 1 + PROJ_HEADER_H + PROJ_BODY_PAD_TOP + step * (idx + 0.5);
        viewOutputInputPorts.push({ id: portId, y });
        projTargetHandleByTableId.set(link.table.id, portId);
        markHandleConnected(link.table.id, 'sel-r');
      });
    } else {
      const usedSlots = new Set<number>();
      projectionLinks.forEach((link, idx) => {
        let chosenSlot = Math.max(0, Math.min(visibleProjRows - 1, link.prefRowIdx));
        if (usedSlots.has(chosenSlot)) {
          for (let d = 1; d < visibleProjRows; d++) {
            if (chosenSlot + d < visibleProjRows && !usedSlots.has(chosenSlot + d)) {
              chosenSlot = chosenSlot + d;
              break;
            }
            if (chosenSlot - d >= 0 && !usedSlots.has(chosenSlot - d)) {
              chosenSlot = chosenSlot - d;
              break;
            }
          }
        }
        usedSlots.add(chosenSlot);
        const portId = `proj-in-${idx}`;
        const y = projRowCenterY(chosenSlot);
        viewOutputInputPorts.push({ id: portId, y });
        projTargetHandleByTableId.set(link.table.id, portId);
        markHandleConnected(link.table.id, 'sel-r');
      });
    }
  }

  // Construct ELK nodes with FIXED_POS ports matching React Flow handles
  const elkNodes: ElkNode[] = visibleTables.map((tbl) => {
    const dims = nodeDims.get(tbl.id)!;
    const pMap = tablePortMap.get(tbl.id)!;
    const ports: ElkPort[] = [];
    for (const [handleId, y] of pMap.entries()) {
      const isLeft = handleId.startsWith('key-l-');
      ports.push({
        id: `${tbl.id}__${handleId}`,
        x: isLeft ? 0 : dims.width,
        y,
        width: 1,
        height: 1,
        layoutOptions: {
          'elk.port.side': isLeft ? 'WEST' : 'EAST',
        },
      });
    }

    return {
      id: tbl.id,
      width: dims.width,
      height: dims.height,
      ports,
      layoutOptions: {
        'elk.portConstraints': 'FIXED_POS',
      },
    };
  });

  if (showOutputCard && primaryProjection) {
    const dims = nodeDims.get(VIEW_OUTPUT_NODE_ID)!;
    const ports: ElkPort[] = viewOutputInputPorts.map((p) => ({
      id: `${VIEW_OUTPUT_NODE_ID}__${p.id}`,
      x: 0,
      y: p.y,
      width: 1,
      height: 1,
      layoutOptions: {
        'elk.port.side': 'WEST',
      },
    }));
    elkNodes.push({
      id: VIEW_OUTPUT_NODE_ID,
      width: dims.width,
      height: dims.height,
      ports,
      layoutOptions: {
        'elk.portConstraints': 'FIXED_POS',
      },
    });
  }

  const elkEdges: ElkExtendedEdge[] = visibleEdges
    .filter((e) => validIds.has(e.sourceTableId) && validIds.has(e.targetTableId))
    .map((e) => {
      const h = joinHandleAssignments.get(e.id) ?? { sourceHandle: 'key-r-0', targetHandle: 'key-l-0' };
      return {
        id: e.id,
        sources: [`${e.sourceTableId}__${h.sourceHandle}`],
        targets: [`${e.targetTableId}__${h.targetHandle}`],
      };
    });

  for (const link of projectionLinks) {
    const tgtHandle = projTargetHandleByTableId.get(link.table.id) ?? 'proj-in-0';
    elkEdges.push({
      id: `__proj_${link.table.id}`,
      sources: [`${link.table.id}__sel-r`],
      targets: [`${VIEW_OUTPUT_NODE_ID}__${tgtHandle}`],
    });
  }

  const rootGraph: ElkNode = {
    id: 'joins-root',
    layoutOptions: {
      'elk.algorithm': 'layered',
      'elk.direction': 'RIGHT',
      'elk.edgeRouting': 'ORTHOGONAL',
      'elk.layered.nodePlacement.strategy': 'NETWORK_SIMPLEX',
      'elk.layered.spacing.nodeNodeBetweenLayers': '220',
      'elk.layered.spacing.edgeNodeBetweenLayers': '40',
      'elk.layered.spacing.edgeEdgeBetweenLayers': '24',
      'elk.spacing.nodeNode': '52',
      'elk.spacing.edgeNode': '32',
      'elk.spacing.edgeEdge': '22',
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
  const nodeBoxes: NodeBox[] = [];
  const nodeBoxLookup = new Map<string, NodeBox>();
  const rfNodes: Node<JoinNodeData>[] = (laidOut.children ?? [])
    .map((item): Node<JoinNodeData> | null => {
      const x = item.x ?? 0;
      const y = item.y ?? 0;
      nodeXMap.set(item.id, x);

      if (item.id === VIEW_OUTPUT_NODE_ID && showOutputCard && primaryProjection) {
        const dims = nodeDims.get(item.id) ?? { width: PROJ_CARD_WIDTH, height: 220 };
        const w = item.width ?? dims.width;
        const h = item.height ?? dims.height;
        nodeBoxes.push({ x, y, w, h });
        nodeBoxLookup.set(item.id, { x, y, w, h });
        const isDimmed = hasSelection && !connectedIds.has(VIEW_OUTPUT_NODE_ID);
        return {
          id: `${idPrefix}${VIEW_OUTPUT_NODE_ID}`,
          type: 'joinViewOutput',
          position: { x, y },
          zIndex: 20,
          style: { width: w, height: h },
          data: {
            itemType: 'joinViewOutput',
            projection: primaryProjection,
            highlightedCol: options.highlightedProjectionCol,
            isDimmed,
            inputPorts: viewOutputInputPorts,
            onOpenInspector: options.onOpenProjectionInspector,
            onSelectColumn: options.onSelectProjectionColumn,
          },
        };
      }

      const tbl = tableLookup.get(item.id);
      if (!tbl) return null;
      const dims = nodeDims.get(item.id) ?? { width: JOIN_CARD_WIDTH, height: 84 };
      const w = item.width ?? dims.width;
      const h = item.height ?? dims.height;
      nodeBoxes.push({ x, y, w, h });
      nodeBoxLookup.set(item.id, { x, y, w, h });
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
        id: `${idPrefix}${tbl.id}`,
        type: 'joinTable',
        position: { x, y },
        selected: tbl.id === selectedTableId,
        zIndex: 20,
        style: { width: w, height: h },
        data: {
          itemType: 'joinTable',
          table: tbl,
          isFocused,
          isDimmed,
          activeDmlOp,
          connectedHandles: Array.from(connectedHandlesByTable.get(tbl.id) ?? []),
        },
      };
    })
    .filter((n): n is Node<JoinNodeData> => n !== null);

  // Compute clear, non-overlapping label positions across all ELK-routed edges
  const placedLabels: Array<{ x1: number; y1: number; x2: number; y2: number }> = [];
  const allocateClearLabelPos = (edgeId: string, label: string): ElkPoint | undefined =>
    allocateClearLabelPosition(elkPointsMap.get(edgeId) ?? [], label, nodeBoxes, placedLabels);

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

      const labelText = formatEdgeLabel(e);
      const assigned = joinHandleAssignments.get(e.id) ?? { sourceHandle: 'key-r-0', targetHandle: 'key-l-0' };
      const isDirectional = Boolean(e.isFilterSubquery) || e.joinKind !== 'inner';

      return {
        id: `${idPrefix}${e.id}`,
        source: `${idPrefix}${e.sourceTableId}`,
        target: `${idPrefix}${e.targetTableId}`,
        sourceHandle: isBackwardReverse ? 'bottom-src' : assigned.sourceHandle,
        targetHandle: isBackwardReverse ? 'bottom-tgt' : assigned.targetHandle,
        type: isBackwardReverse ? 'smoothstep' : 'elkRouted',
        ...(isBackwardReverse ? { pathOptions: { offset: 28, borderRadius: 12 } } : {}),
        animated: isRelated && hasSelection,
        label: labelText,
        data: isBackwardReverse
          ? { joinEdge: e }
          : {
              joinEdge: e,
              elkPoints: elkPointsMap.get(e.id),
              labelPosition: allocateClearLabelPos(e.id, labelText),
            },
        style: {
          stroke: st.stroke,
          strokeWidth: e.id === selectedEdgeId ? 2.8 : isRelated ? 2 : 1.2,
          strokeDasharray: st.dashed ? '6 4' : undefined,
          opacity: isRelated ? 1 : 0.16,
        },
        labelStyle: isBackwardReverse
          ? { fill: '#e2e8f0', fontSize: 10, fontWeight: 600, opacity: isRelated ? 1 : 0.22 }
          : { opacity: isRelated ? 1 : 0.22 },
        ...(isBackwardReverse
          ? {
              labelBgStyle: { fill: '#0f172a', fillOpacity: isRelated ? 0.92 : 0.4 },
              labelBgPadding: [5, 2] as [number, number],
              labelBgBorderRadius: 4,
            }
          : {}),
        ...(isDirectional
          ? {
              markerEnd: {
                type: MarkerType.Arrow,
                color: st.stroke,
                width: 15,
                height: 15,
              },
            }
          : {}),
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
            : primaryProjection.operationKind === 'cte'
              ? '#a78bfa'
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

      const labelPosition = allocateClearLabelPos(edgeId, colLabel);

      rfEdges.push({
        id: `${idPrefix}${edgeId}`,
        source: `${idPrefix}${link.table.id}`,
        target: `${idPrefix}${VIEW_OUTPUT_NODE_ID}`,
        sourceHandle: 'sel-r',
        targetHandle: projTargetHandleByTableId.get(link.table.id) ?? 'proj-in-0',
        type: 'elkRouted',
        animated: isRelated && hasSelection,
        label: colLabel,
        data: {
          elkPoints: elkPointsMap.get(edgeId),
          labelPosition,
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
