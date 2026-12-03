import { describe, expect, it } from 'vitest';
import type { FlowGraphDocument, WorkspaceParseResult } from '../types/flowGraph';
import { expandCrossObjectLinks } from './expandLinks';

function docWithProc(objId: string, procName: string, nodes: FlowGraphDocument['nodes'], edges: FlowGraphDocument['edges']): FlowGraphDocument {
  const span = { startLine: 1, startColumn: 1, endLine: 20, endColumn: 1, startOffset: 0, length: 100 };
  return {
    dialect: 'tsql',
    objects: [{ id: objId, kind: 'Procedure', name: procName, targetTable: null, triggerEvents: null, span }],
    nodes,
    edges,
    groups: [],
    tables: [],
    commentedBlocks: [],
    diagnostics: [],
    metrics: { parseTimeMs: 1, totalLines: 20, nodeCount: nodes.length, edgeCount: edges.length, groupCount: 0, tableCount: 0, commentedBlockCount: 0 },
    lineage: null,
  };
}

describe('expandCrossObjectLinks', () => {
  it('inlines target procedure steps into an expandedExec group and wires entry/exit', () => {
    const span = { startLine: 2, startColumn: 1, endLine: 5, endColumn: 1, startOffset: 0, length: 20 };
    const mainDoc = docWithProc(
      'obj_main',
      'P_Main',
      [
        { id: 'n_1', kind: 'start', label: 'Start', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: '', leadingComment: null, details: null, span, isNoise: false },
        { id: 'n_2', kind: 'exec', label: 'P_Child', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: 'EXEC P_Child', leadingComment: null, details: { conditionSummary: null, joins: [], whereSummary: null, execTarget: 'P_Child', isDynamicSql: false, triggerTable: null, triggerEvents: null }, span, isNoise: false },
        { id: 'n_3', kind: 'end', label: 'End', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: 'END', leadingComment: null, details: null, span, isNoise: false },
      ],
      [
        { id: 'e_1', source: 'n_1', target: 'n_2', kind: 'sequential', label: null },
        { id: 'e_2', source: 'n_2', target: 'n_3', kind: 'sequential', label: null },
      ]
    );

    const childDoc = docWithProc(
      'obj_child',
      'P_Child',
      [
        { id: 'c_1', kind: 'start', label: 'Start', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: '', leadingComment: null, details: null, span, isNoise: false },
        { id: 'c_2', kind: 'insert', label: 'AuditLog', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: 'INSERT INTO AuditLog ...', leadingComment: null, details: null, span, isNoise: false },
        { id: 'c_3', kind: 'end', label: 'End', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: 'END', leadingComment: null, details: null, span, isNoise: false },
      ],
      [
        { id: 'ce_1', source: 'c_1', target: 'c_2', kind: 'sequential', label: null },
        { id: 'ce_2', source: 'c_2', target: 'c_3', kind: 'sequential', label: null },
      ]
    );

    const ws: WorkspaceParseResult = {
      files: [
        { fileId: 'f1', fileName: 'main.sql', dialect: 'tsql', document: mainDoc },
        { fileId: 'f2', fileName: 'child.sql', dialect: 'tsql', document: childDoc },
      ],
      links: [
        {
          linkId: 'lnk_1',
          kind: 'execCall',
          sourceFileId: 'f1',
          sourceNodeId: 'n_2',
          targetFileId: 'f2',
          targetObjectId: 'obj_child',
          targetObjectName: 'P_Child',
          triggerTable: null,
          triggerEvents: null,
        },
      ],
      globalLineage: { clusters: [], tables: [], edges: [] },
    };

    const expanded = expandCrossObjectLinks(mainDoc, 'f1', ws, ['lnk_1']);

    expect(expanded.groups).toContainEqual(
      expect.objectContaining({ kind: 'expandedExec', title: 'EXEC P_Child' })
    );
    expect(expanded.nodes).toContainEqual(
      expect.objectContaining({ id: 'exp_lnk_1__c_2', label: 'AuditLog' })
    );
    expect(expanded.edges).toContainEqual(
      expect.objectContaining({ source: 'n_2', target: 'exp_lnk_1__c_2', kind: 'execCall' })
    );
    expect(expanded.edges).toContainEqual(
      expect.objectContaining({ source: 'exp_lnk_1__c_2', target: 'n_3' })
    );
  });

  it('guards against self-recursion cycles', () => {
    const span = { startLine: 2, startColumn: 1, endLine: 5, endColumn: 1, startOffset: 0, length: 20 };
    const selfDoc = docWithProc(
      'obj_self',
      'P_Self',
      [
        { id: 'n_1', kind: 'exec', label: 'P_Self', subtitle: null, parentGroupId: null, targetTable: null, tables: [], sqlSnippet: 'EXEC P_Self', leadingComment: null, details: null, span, isNoise: false },
      ],
      []
    );
    const ws: WorkspaceParseResult = {
      files: [{ fileId: 'f1', fileName: 'self.sql', dialect: 'tsql', document: selfDoc }],
      links: [
        { linkId: 'lnk_self', kind: 'execCall', sourceFileId: 'f1', sourceNodeId: 'n_1', targetFileId: 'f1', targetObjectId: 'obj_self', targetObjectName: 'P_Self', triggerTable: null, triggerEvents: null },
      ],
      globalLineage: { clusters: [], tables: [], edges: [] },
    };

    const expanded = expandCrossObjectLinks(selfDoc, 'f1', ws, ['lnk_self']);
    expect(expanded.groups).toHaveLength(0);
    expect(expanded.nodes).toHaveLength(1);
  });
});
