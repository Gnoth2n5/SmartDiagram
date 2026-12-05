import { describe, expect, it } from 'vitest';
import type { ElkPoint } from '../components/edges/ElkRoutedEdge';
import {
  allocateClearLabelPosition,
  extractEdgeSegments,
  type LabelRect,
  type NodeBox,
} from './edgeLabelLayout';

describe('edgeLabelLayout', () => {
  it('separates labels for 9 parallel edges converging into a single target node', () => {
    const targetBox: NodeBox = { x: 520, y: 120, w: 268, h: 72 };
    const nodeBoxes: NodeBox[] = [targetBox];
    const pointsByEdgeId = new Map<string, ElkPoint[]>();

    for (let i = 0; i < 9; i++) {
      const srcY = 20 + i * 80;
      const trunkX = 360 + i * 14;
      nodeBoxes.push({ x: 0, y: srcY, w: 268, h: 72 });
      pointsByEdgeId.set(`e_${i}`, [
        { x: 268, y: srcY + 36 },
        { x: trunkX, y: srcY + 36 },
        { x: trunkX, y: 156 },
        { x: 520, y: 156 },
      ]);
    }

    const allSegments = extractEdgeSegments(pointsByEdgeId);
    const placedLabels: LabelRect[] = [];

    for (let i = 0; i < 9; i++) {
      const pos = allocateClearLabelPosition(
        `e_${i}`,
        pointsByEdgeId.get(`e_${i}`)!,
        'VIEW (L190, L251…)',
        nodeBoxes,
        allSegments,
        placedLabels
      );
      expect(pos).toBeDefined();
    }

    expect(placedLabels).toHaveLength(9);
    // Verify no two placed label rects overlap
    for (let i = 0; i < placedLabels.length; i++) {
      for (let j = i + 1; j < placedLabels.length; j++) {
        const a = placedLabels[i];
        const b = placedLabels[j];
        const overlap = a.x1 < b.x2 && a.x2 > b.x1 && a.y1 < b.y2 && a.y2 > b.y1;
        expect(overlap).toBe(false);
      }
    }
  });

  it('avoids node boxes and other edge crossings when placing labels', () => {
    const blockerBox: NodeBox = { x: 250, y: 80, w: 120, h: 80 };
    const crossingSegPts: ElkPoint[] = [
      { x: 180, y: 0 },
      { x: 180, y: 240 },
    ];
    const targetPts: ElkPoint[] = [
      { x: 0, y: 120 },
      { x: 480, y: 120 },
    ];

    const pointsMap = new Map<string, ElkPoint[]>([
      ['main', targetPts],
      ['cross', crossingSegPts],
    ]);
    const allSegments = extractEdgeSegments(pointsMap);
    const placedLabels: LabelRect[] = [];

    const pos = allocateClearLabelPosition(
      'main',
      targetPts,
      'INNER · plant',
      [blockerBox],
      allSegments,
      placedLabels
    );

    expect(pos).toBeDefined();
    // Should NOT sit inside blockerBox (x: 250..370) or on cross (x: 180)
    expect(pos!.x < 240 || pos!.x > 380).toBe(true);
    expect(Math.abs(pos!.x - 180) > 40).toBe(true);
  });
});
