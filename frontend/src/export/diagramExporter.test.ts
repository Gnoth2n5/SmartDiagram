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
});
