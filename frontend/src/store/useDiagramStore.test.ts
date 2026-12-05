import { describe, expect, it } from 'vitest';
import type { FlowGraphDocument, FlowNode } from '../types/flowGraph';
import { resolveDefaultFlowLayout, useDiagramStore } from './useDiagramStore';

const SPAN = { startLine: 1, startColumn: 1, endLine: 1, endColumn: 10, startOffset: 0, length: 9 };

function makeNode(id: string): FlowNode {
  return {
    id,
    kind: 'update',
    label: `tbl_${id}`,
    subtitle: null,
    parentGroupId: null,
    targetTable: null,
    tables: [],
    sqlSnippet: 'UPDATE tbl SET x = 1',
    leadingComment: null,
    details: null,
    span: SPAN,
  };
}

function makeDoc(kind: string, name: string, nodeCount: number): FlowGraphDocument {
  return {
    dialect: 'tsql',
    objects: [{ id: 'obj_1', kind, name, targetTable: null, triggerEvents: null, span: SPAN }],
    nodes: Array.from({ length: nodeCount }, (_, i) => makeNode(`n_${i}`)),
    edges: [],
    groups: [],
    tables: [],
    commentedBlocks: [],
    diagnostics: [],
    metrics: { nodeCount, tableCount: 0, parseTimeMs: 1 },
    lineage: null,
  };
}

describe('useDiagramStore layout & join state reconciliation', () => {
  it('auto-selects compact for large procedures (>=25 nodes) and vertical for Views/CTE Queries/short blocks', () => {
    expect(resolveDefaultFlowLayout(makeDoc('Procedure', 'dbo.P_Big', 30))).toBe('compact');
    expect(resolveDefaultFlowLayout(makeDoc('Procedure', 'dbo.P_Small', 15))).toBe('vertical');
    expect(resolveDefaultFlowLayout(makeDoc('View', 'V_6G1HOLD', 40))).toBe('vertical');
    expect(resolveDefaultFlowLayout(makeDoc('Query', 'CTE Query', 30))).toBe('vertical');
  });

  it('clears stale selectedJoinBranchId and resets flowLayoutMode when switching tabs', () => {
    const bigProc = makeDoc('Procedure', 'dbo.P_Big', 30);
    const oracleView = makeDoc('View', 'V_6G1HOLD', 14);

    useDiagramStore.setState({
      tabs: [
        { fileId: 'tab-cte', fileName: 'cte.sql', dialect: 'pgsql', sql: 'WITH a AS (SELECT 1) SELECT * FROM a;' },
        { fileId: 'tab-proc', fileName: 'proc.sql', dialect: 'tsql', sql: 'CREATE PROC dbo.P_Big AS SELECT 1;' },
      ],
      activeTabId: 'tab-cte',
      workspaceResult: {
        files: [
          { fileId: 'tab-cte', fileName: 'cte.sql', dialect: 'pgsql', document: oracleView },
          { fileId: 'tab-proc', fileName: 'proc.sql', dialect: 'tsql', document: bigProc },
        ],
        links: [],
        globalLineage: { clusters: [], tables: [], edges: [] },
      },
      viewMode: 'joins',
      selectedJoinBranchId: 'cte_inner_data',
      selectedJoinTableId: 'jt_1',
      highlightedProjectionCol: 'plant',
      flowLayoutMode: 'vertical',
      flowLayoutModeManual: true,
    });

    useDiagramStore.getState().setActiveTab('tab-proc');
    const next = useDiagramStore.getState();

    expect(next.selectedJoinBranchId).toBeNull();
    expect(next.selectedJoinTableId).toBeNull();
    expect(next.highlightedProjectionCol).toBeNull();
    expect(next.flowLayoutMode).toBe('compact');
    expect(next.flowLayoutModeManual).toBe(false);
  });
});
