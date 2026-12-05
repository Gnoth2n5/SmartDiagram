import type { ElkPoint } from '../components/edges/ElkRoutedEdge';

export interface NodeBox {
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface LabelRect {
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

export interface OrthoSegment {
  edgeId: string;
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

export function extractEdgeSegments(pointsByEdgeId: Map<string, ElkPoint[]>): OrthoSegment[] {
  const segments: OrthoSegment[] = [];
  for (const [edgeId, pts] of pointsByEdgeId.entries()) {
    for (let i = 0; i < pts.length - 1; i++) {
      const a = pts[i];
      const b = pts[i + 1];
      if (Math.hypot(b.x - a.x, b.y - a.y) < 4) continue;
      segments.push({ edgeId, x1: a.x, y1: a.y, x2: b.x, y2: b.y });
    }
  }
  return segments;
}

export function overlapsBox(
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

function overlapsLabel(cx: number, cy: number, w: number, h: number, placedLabels: LabelRect[]): boolean {
  const x1 = cx - w / 2 - 4;
  const x2 = cx + w / 2 + 4;
  const y1 = cy - h / 2 - 2;
  const y2 = cy + h / 2 + 2;
  return placedLabels.some((p) => x1 < p.x2 && x2 > p.x1 && y1 < p.y2 && y2 > p.y1);
}

function countOtherEdgeCrossings(
  edgeId: string,
  cx: number,
  cy: number,
  w: number,
  h: number,
  allSegments: OrthoSegment[]
): number {
  const x1 = cx - w / 2;
  const x2 = cx + w / 2;
  const y1 = cy - h / 2;
  const y2 = cy + h / 2;
  let crossings = 0;

  for (const seg of allSegments) {
    if (seg.edgeId === edgeId) continue;
    const minX = Math.min(seg.x1, seg.x2);
    const maxX = Math.max(seg.x1, seg.x2);
    const minY = Math.min(seg.y1, seg.y2);
    const maxY = Math.max(seg.y1, seg.y2);
    if (maxX > x1 && minX < x2 && maxY > y1 && minY < y2) {
      crossings++;
    }
  }

  return crossings;
}

const CANDIDATE_RATIOS = [0.5, 0.32, 0.68, 0.2, 0.8];
const VERTICAL_OFFSETS = [0, -24, 24, -48, 48, -72, 72, -96, 96, -120, 120];

export function allocateClearLabelPosition(
  edgeId: string,
  pts: ElkPoint[],
  label: string,
  nodeBoxes: NodeBox[],
  allSegments: OrthoSegment[],
  placedLabels: LabelRect[]
): ElkPoint | undefined {
  if (!pts || pts.length < 2 || !label) return undefined;

  const estW = Math.min(260, Math.max(48, label.length * 6.8 + 18));
  const estH = 22;

  const scorePoint = (
    cx: number,
    cy: number,
    baseScore: number
  ): { score: number; hitNode: boolean; hitLabel: boolean } => {
    const hitNode = nodeBoxes.some((box) => overlapsBox(cx, cy, estW, estH, box, 8, 4));
    const hitLabel = overlapsLabel(cx, cy, estW, estH, placedLabels);
    const crossings = countOtherEdgeCrossings(edgeId, cx, cy, estW, estH, allSegments);
    let score = baseScore;
    if (hitNode) score -= 2000;
    if (hitLabel) score -= 1600;
    score -= crossings * 320;
    return { score, hitNode, hitLabel };
  };

  interface AnchorCandidate {
    x: number;
    y: number;
    baseScore: number;
  }

  const anchors: AnchorCandidate[] = [];
  for (let i = 0; i < pts.length - 1; i++) {
    const a = pts[i];
    const b = pts[i + 1];
    const dx = b.x - a.x;
    const dy = b.y - a.y;
    const len = Math.hypot(dx, dy);
    if (len < 24) continue;

    const isHorizontal = Math.abs(dy) < 1.5;
    const segBonus =
      len + (isHorizontal ? 260 : 0) + (len >= estW + 16 ? 120 : 0);

    for (const t of CANDIDATE_RATIOS) {
      if (t !== 0.5 && len * Math.min(t, 1 - t) < 16) continue;
      anchors.push({
        x: a.x + dx * t,
        y: a.y + dy * t,
        baseScore: segBonus - 40 * Math.abs(t - 0.5),
      });
    }
  }

  if (anchors.length === 0) {
    anchors.push({
      x: (pts[0].x + pts[pts.length - 1].x) / 2,
      y: (pts[0].y + pts[pts.length - 1].y) / 2,
      baseScore: 0,
    });
  }

  let bestX = anchors[0].x;
  let bestY = anchors[0].y;
  let bestEval = scorePoint(bestX, bestY, anchors[0].baseScore);

  const rankedAnchors: Array<{ anchor: AnchorCandidate; evalRes: ReturnType<typeof scorePoint> }> = [];
  for (const anchor of anchors) {
    const evalRes = scorePoint(anchor.x, anchor.y, anchor.baseScore);
    rankedAnchors.push({ anchor, evalRes });
    if (evalRes.score > bestEval.score) {
      bestEval = evalRes;
      bestX = anchor.x;
      bestY = anchor.y;
    }
  }

  // If best on-segment candidate still hits a label or node, try vertical de-overlap offsets on top anchors
  if (bestEval.hitLabel || bestEval.hitNode) {
    rankedAnchors.sort((a, b) => b.anchor.baseScore - a.anchor.baseScore);
    const topAnchors = rankedAnchors.slice(0, 4).map((r) => r.anchor);
    for (const anchor of topAnchors) {
      for (const dy of VERTICAL_OFFSETS) {
        const cy = anchor.y + dy;
        const evalRes = scorePoint(anchor.x, cy, anchor.baseScore - Math.abs(dy) * 0.5);
        if (evalRes.score > bestEval.score) {
          bestEval = evalRes;
          bestX = anchor.x;
          bestY = cy;
        }
      }
    }
  }

  placedLabels.push({
    x1: bestX - estW / 2 - 4,
    y1: bestY - estH / 2 - 2,
    x2: bestX + estW / 2 + 4,
    y2: bestY + estH / 2 + 2,
  });

  return { x: bestX, y: bestY };
}
