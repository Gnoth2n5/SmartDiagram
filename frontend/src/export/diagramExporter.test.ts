import { describe, expect, it } from 'vitest';
import type { FlowGraphDocument } from '../types/flowGraph';
import { generateMarkdownReport, generateMermaid, parseWorkspaceJson, serializeWorkspaceJson } from './diagramExporter';

const SAMPLE_DOC: FlowGraphDocument = {
  dialect: 'tsql',
  objects: [{ id: 'o1', kind: 'Procedure', name: 'dbo.P_Demo', targetTable: null, triggerEvents: null, span: { startLine: 1, startColumn: 1, endLine: 10, endColumn: 1, startOffset: 0, length: 50 } }],
  nodes: [
    { id: 'n1', kind: 'start', label: 'PROC dbo.P_Demo', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: '', leadingComment: null, details: null, span: { startLine: 1, startColumn: 1, endLine: 1, endColumn: 1, startOffset: 0, length: 1 }, isNoise: false },
    { id: 'n2', kind: 'insert', label: 'co_employees', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: '', leadingComment: null, details: null, span: { startLine: 2, startColumn: 1, endLine: 2, endColumn: 1, startOffset: 0, length: 1 }, isNoise: false },
  ],
  edges: [{ id: 'e1', source: 'n1', target: 'n2', kind: 'sequential', label: null }],
  groups: [],
  tables: [
    { fullName: 'WVNDOOR.[WIN-PAK PRO].dbo.co_employees', server: 'WVNDOOR', database: 'WIN-PAK PRO', schema: 'dbo', tableName: 'co_employees', operations: ['insert'], referenceCount: 1, isTempTable: false, isVirtualTriggerTable: false },
  ],
  commentedBlocks: [],
  diagnostics: [],
  metrics: { parseTimeMs: 4, totalLines: 10, nodeCount: 2, edgeCount: 1, groupCount: 0, tableCount: 1, commentedBlockCount: 0 },
  lineage: {
    clusters: [{ id: 'cl1', name: 'WVNDOOR', kind: 'server', tableCount: 1 }],
    tables: [{ id: 'lt1', fullName: 'co_employees', tableName: 'co_employees', server: 'WVNDOOR', database: null, schema: 'dbo', clusterId: 'cl1', operations: ['insert'], referenceCount: 1, isTempTable: false, isVirtualTriggerTable: false }],
    edges: [],
  },
};

describe('diagramExporter', () => {
  it('generates valid Mermaid and Markdown CRUD report', () => {
    const mmd = generateMermaid(SAMPLE_DOC, 'execution');
    expect(mmd).toContain('flowchart TD');
    expect(mmd).toContain('n1 --> n2');

    const md = generateMarkdownReport(SAMPLE_DOC, 'demo.sql', null, 'execution');
    expect(md).toContain('# SmartDiagram Report');
    expect(md).toContain('| WVNDOOR | `co_employees` | INSERT | 1 |');
  });

  it('round-trips workspace JSON cleanly', () => {
    const raw = serializeWorkspaceJson([{ fileId: 't1', fileName: 'a.sql', dialect: 'pgsql', sql: 'SELECT 1;' }]);
    const parsed = parseWorkspaceJson(raw);
    expect(parsed).toHaveLength(1);
    expect(parsed[0].dialect).toBe('pgsql');
  });

  it('contracts execution edges around hidden noise nodes in Mermaid', () => {
    const docWithNoise: FlowGraphDocument = {
      ...SAMPLE_DOC,
      nodes: [
        ...SAMPLE_DOC.nodes,
        { id: 'n_print', kind: 'print', label: 'log', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: '', leadingComment: null, details: null, span: { startLine: 1, startColumn: 1, endLine: 1, endColumn: 1, startOffset: 0, length: 1 }, isNoise: true },
        { id: 'n_set', kind: 'set', label: '@x = 1', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: '', leadingComment: null, details: null, span: { startLine: 2, startColumn: 1, endLine: 2, endColumn: 1, startOffset: 0, length: 1 }, isNoise: true },
      ],
      edges: [
        { id: 'e1', source: 'n1', target: 'n_print', kind: 'sequential', label: null },
        { id: 'e2', source: 'n_print', target: 'n_set', kind: 'sequential', label: null },
        { id: 'e3', source: 'n_set', target: 'n2', kind: 'sequential', label: null },
      ],
    };

    const mmd = generateMermaid(docWithNoise, 'execution');
    expect(mmd).not.toContain('n_print');
    expect(mmd).toContain('n_set');
    expect(mmd).toContain('n1 --> n_set');
    expect(mmd).toContain('n_set --> n2');
  });

  it('exports lineage and joins Mermaid + Markdown respecting active filters and projections', () => {
    const richDoc: FlowGraphDocument = {
      ...SAMPLE_DOC,
      lineage: {
        clusters: [{ id: 'cl1', name: 'Local DB', kind: 'local', tableCount: 2 }],
        tables: [
          { id: 't1', fullName: 'src_tbl', tableName: 'src_tbl', server: null, database: null, schema: 'dbo', clusterId: 'cl1', operations: ['read'], referenceCount: 1, isTempTable: false, isVirtualTriggerTable: false },
          { id: 't2', fullName: 'dst_tbl', tableName: 'dst_tbl', server: null, database: null, schema: 'dbo', clusterId: 'cl1', operations: ['update'], referenceCount: 1, isTempTable: false, isVirtualTriggerTable: false, selfOperations: ['update'] },
        ],
        edges: [
          { id: 'le1', sourceTableId: 't1', targetTableId: 't2', operation: 'update', stepCount: 1, sourceNodeIds: ['n2'], lineNumbers: [5], edgeKind: 'direct' },
          { id: 'le2', sourceTableId: 't2', targetTableId: 't1', operation: 'update', stepCount: 1, sourceNodeIds: ['n2'], lineNumbers: [8], edgeKind: 'conditionGuard', viaVariables: ['v_cnt'] },
        ],
      },
      joinGraph: {
        tables: [
          { id: 'jt1', fullName: 'orders', tableName: 'orders', server: null, database: null, schema: 'dbo', aliases: ['o'], joinColumns: ['id'], isView: false, selectedColumns: ['id'], branchIds: ['b_1'] },
          { id: 'jt2', fullName: 'items', tableName: 'items', server: null, database: null, schema: 'dbo', aliases: ['i'], joinColumns: ['order_id'], isView: false, branchIds: ['b_1'] },
          { id: 'jt3', fullName: 'audit_skip', tableName: 'audit_skip', server: null, database: null, schema: 'dbo', aliases: [], joinColumns: [], isView: false, isFilterOnly: true, branchIds: ['b_2'] },
        ],
        edges: [
          { id: 'je1', sourceTableId: 'jt1', targetTableId: 'jt2', joinKind: 'inner', isOracleOuterPlus: false, columnPairs: [{ leftColumn: 'id', rightColumn: 'order_id', line: 3 }], lineNumbers: [3], branchIds: ['b_1'] },
          { id: 'je2', sourceTableId: 'jt1', targetTableId: 'jt3', joinKind: 'left', isOracleOuterPlus: false, columnPairs: [], lineNumbers: [9], isFilterSubquery: true, branchIds: ['b_2'] },
        ],
        projections: [
          {
            viewName: 'V_ORDERS',
            startLine: 1,
            columns: [{ outputName: 'order_id', expression: 'o.id', sourceTable: 'orders', sourceColumn: 'id', line: 1 }],
          },
        ],
      },
    };

    const linHidden = generateMermaid(richDoc, 'lineage', { showIndirectLineage: false });
    expect(linHidden).toContain('t1 -->|UPDATE| t2');
    expect(linHidden).not.toContain('IF v_cnt');

    const linReport = generateMarkdownReport(richDoc, 'view.sql', null, 'lineage', { showIndirectLineage: true });
    expect(linReport).toContain('## Data Lineage Edges');
    expect(linReport).toContain('conditionGuard');

    const joinMmd = generateMermaid(richDoc, 'joins', { selectedJoinBranchId: 'b_1', showFilterJoinSubqueries: false });
    expect(joinMmd).toContain('VIEW OUTPUT: V_ORDERS');
    expect(joinMmd).toContain('jt1 -.->|"SELECT"|');
    expect(joinMmd).not.toContain('audit_skip');

    const joinReport = generateMarkdownReport(richDoc, 'view.sql', null, 'joins', { showFilterJoinSubqueries: true });
    expect(joinReport).toContain('## Join Relationships');
    expect(joinReport).toContain('## View Output Columns (`V_ORDERS`)');
    expect(joinReport).toContain('| `order_id` | `orders` | `id` |');
  });
});
