import { BaseEdge, EdgeLabelRenderer, Position, getSmoothStepPath, type EdgeProps } from '@xyflow/react';

export interface ElkPoint {
  x: number;
  y: number;
}

export interface ElkRoutedEdgeData extends Record<string, unknown> {
  elkPoints?: ElkPoint[];
  isProjection?: boolean;
  labelPosition?: ElkPoint;
  labelBgColor?: string;
}

function buildOrthogonalPoints(
  sourceX: number,
  sourceY: number,
  targetX: number,
  targetY: number,
  elkPoints?: ElkPoint[],
  sourcePosition?: Position,
  targetPosition?: Position
): ElkPoint[] {
  const isVerticalPorts =
    (sourcePosition === Position.Top || sourcePosition === Position.Bottom) &&
    (targetPosition === Position.Top || targetPosition === Position.Bottom);

  if (!elkPoints || elkPoints.length < 3) {
    if (isVerticalPorts) {
      const midY = (sourceY + targetY) / 2;
      return [
        { x: sourceX, y: sourceY },
        { x: sourceX, y: midY },
        { x: targetX, y: midY },
        { x: targetX, y: targetY },
      ];
    }
    const midX = (sourceX + targetX) / 2;
    return [
      { x: sourceX, y: sourceY },
      { x: midX, y: sourceY },
      { x: midX, y: targetY },
      { x: targetX, y: targetY },
    ];
  }

  const raw: ElkPoint[] = [{ x: sourceX, y: sourceY }];
  const bends = elkPoints.slice(1, -1);

  if (isVerticalPorts) {
    if (bends.length >= 2) {
      const first = bends[0];
      if (Math.abs(first.y - bends[1].y) < 2) {
        raw.push({ x: sourceX, y: first.y });
      } else {
        raw.push({ x: sourceX, y: first.y });
        raw.push({ ...first });
      }

      for (let i = 1; i < bends.length - 1; i++) {
        raw.push({ ...bends[i] });
      }

      const last = bends[bends.length - 1];
      const prev = bends[bends.length - 2];
      if (Math.abs(last.y - prev.y) < 2) {
        raw.push({ x: targetX, y: last.y });
      } else {
        raw.push({ ...last });
        raw.push({ x: targetX, y: last.y });
      }
    } else if (bends.length === 1) {
      raw.push({ x: sourceX, y: bends[0].y });
      raw.push({ x: targetX, y: bends[0].y });
    }
  } else {
    if (bends.length >= 2) {
      const first = bends[0];
      if (Math.abs(first.x - bends[1].x) < 2) {
        raw.push({ x: first.x, y: sourceY });
      } else {
        raw.push({ x: first.x, y: sourceY });
        raw.push({ ...first });
      }

      for (let i = 1; i < bends.length - 1; i++) {
        raw.push({ ...bends[i] });
      }

      const last = bends[bends.length - 1];
      const prev = bends[bends.length - 2];
      if (Math.abs(last.x - prev.x) < 2) {
        raw.push({ x: last.x, y: targetY });
      } else {
        raw.push({ ...last });
        raw.push({ x: last.x, y: targetY });
      }
    } else if (bends.length === 1) {
      raw.push({ x: bends[0].x, y: sourceY });
      raw.push({ x: bends[0].x, y: targetY });
    }
  }

  raw.push({ x: targetX, y: targetY });

  // Deduplicate identical & collinear intermediate points
  const cleaned: ElkPoint[] = [];
  for (const pt of raw) {
    const prev = cleaned[cleaned.length - 1];
    if (prev && Math.hypot(pt.x - prev.x, pt.y - prev.y) < 0.5) continue;
    if (cleaned.length >= 2) {
      const a = cleaned[cleaned.length - 2];
      const b = cleaned[cleaned.length - 1];
      const sameX = Math.abs(a.x - b.x) < 0.5 && Math.abs(b.x - pt.x) < 0.5;
      const sameY = Math.abs(a.y - b.y) < 0.5 && Math.abs(b.y - pt.y) < 0.5;
      if (sameX || sameY) {
        cleaned[cleaned.length - 1] = pt;
        continue;
      }
    }
    cleaned.push(pt);
  }

  return cleaned;
}

function buildRoundedSvgPath(pts: ElkPoint[], radius = 8): string {
  if (pts.length === 0) return '';
  if (pts.length === 1) return `M ${pts[0].x} ${pts[0].y}`;
  if (pts.length === 2) return `M ${pts[0].x} ${pts[0].y} L ${pts[1].x} ${pts[1].y}`;

  const cmds: string[] = [`M ${pts[0].x} ${pts[0].y}`];
  for (let i = 1; i < pts.length - 1; i++) {
    const p0 = pts[i - 1];
    const p1 = pts[i];
    const p2 = pts[i + 1];

    const dx1 = p1.x - p0.x;
    const dy1 = p1.y - p0.y;
    const len1 = Math.hypot(dx1, dy1);
    const dx2 = p2.x - p1.x;
    const dy2 = p2.y - p1.y;
    const len2 = Math.hypot(dx2, dy2);

    const r = Math.min(radius, len1 / 2, len2 / 2);
    if (r < 1) {
      cmds.push(`L ${p1.x} ${p1.y}`);
      continue;
    }

    const sx = p1.x - (dx1 / len1) * r;
    const sy = p1.y - (dy1 / len1) * r;
    const ex = p1.x + (dx2 / len2) * r;
    const ey = p1.y + (dy2 / len2) * r;
    cmds.push(`L ${sx} ${sy} Q ${p1.x} ${p1.y} ${ex} ${ey}`);
  }
  const last = pts[pts.length - 1];
  cmds.push(`L ${last.x} ${last.y}`);
  return cmds.join(' ');
}

function pickLabelPosition(pts: ElkPoint[]): { x: number; y: number } {
  if (pts.length < 2) return { x: 0, y: 0 };

  // Prefer the final horizontal segment near target if wide enough so stacked trunk labels separate cleanly
  for (let i = pts.length - 2; i >= 0; i--) {
    const a = pts[i];
    const b = pts[i + 1];
    if (Math.abs(a.y - b.y) < 1 && Math.abs(b.x - a.x) >= 64) {
      return { x: (a.x + b.x) / 2, y: a.y };
    }
  }

  let bestIdx = 0;
  let bestLen = -1;
  for (let i = 0; i < pts.length - 1; i++) {
    const len = Math.hypot(pts[i + 1].x - pts[i].x, pts[i + 1].y - pts[i].y);
    if (len > bestLen) {
      bestLen = len;
      bestIdx = i;
    }
  }
  return {
    x: (pts[bestIdx].x + pts[bestIdx + 1].x) / 2,
    y: (pts[bestIdx].y + pts[bestIdx + 1].y) / 2,
  };
}

export function ElkRoutedEdge({
  id,
  sourceX,
  sourceY,
  targetX,
  targetY,
  sourcePosition,
  targetPosition,
  style,
  markerEnd,
  label,
  labelStyle,
  data,
}: EdgeProps) {
  const edgeData = data as ElkRoutedEdgeData | undefined;
  const elkPoints = edgeData?.elkPoints;

  let edgePath: string;
  let labelPos: { x: number; y: number };

  if (elkPoints && elkPoints.length >= 2) {
    const orthoPts = buildOrthogonalPoints(
      sourceX,
      sourceY,
      targetX,
      targetY,
      elkPoints,
      sourcePosition,
      targetPosition
    );
    edgePath = buildRoundedSvgPath(orthoPts, 8);
    labelPos = edgeData?.labelPosition ?? pickLabelPosition(orthoPts);
  } else {
    const [smoothPath, lx, ly] = getSmoothStepPath({
      sourceX,
      sourceY,
      sourcePosition,
      targetX,
      targetY,
      targetPosition,
      borderRadius: 8,
    });
    edgePath = smoothPath;
    labelPos = edgeData?.labelPosition ?? { x: lx, y: ly };
  }

  const labelOpacity = (labelStyle?.opacity as number | undefined) ?? 1;
  const labelColor = labelStyle?.fill as string | undefined;
  const labelBg = edgeData?.labelBgColor;

  return (
    <>
      <BaseEdge id={id} path={edgePath} style={style} markerEnd={markerEnd} interactionWidth={20} />
      {label && (
        <EdgeLabelRenderer>
          <div
            style={{
              position: 'absolute',
              transform: `translate(-50%, -50%) translate(${labelPos.x}px,${labelPos.y}px)`,
              opacity: labelOpacity,
              pointerEvents: 'none',
              ...(labelColor ? { color: labelColor } : {}),
              ...(labelBg ? { backgroundColor: labelBg, borderColor: labelColor ?? undefined } : {}),
            }}
            className="nodrag nopan px-1.5 py-0.5 rounded bg-slate-900/95 border border-slate-700/80 text-[10px] font-semibold text-slate-200 whitespace-nowrap shadow-sm"
          >
            {label}
          </div>
        </EdgeLabelRenderer>
      )}
    </>
  );
}
