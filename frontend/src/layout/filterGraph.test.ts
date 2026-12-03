import { describe, expect, it } from 'vitest';
import type { FlowGraphDocument } from '../types/flowGraph';
import { filterAndContractGraph } from './filterGraph';

function makeDoc(): FlowGraphDocument {
  const span = { startLine: 1, startColumn: 1, endLine: 1, endColumn: 10, startOffset: 0, length: 9 };
  return {
    dialect: 'tsql',
    objects: [],
    nodes: [
      {
        id: 'n1',
        kind: 'ifCondition',
        label: 'IF @x > 0',
        subtitle: null,
        parentGroupId: null,
        targetTable: null,
        tables: [],
        sqlSnippet: 'IF @x > 0',
        leadingComment: null,
        details: null,
        span,
        isNoise: false,
      },
      {
        id: 'n2',
        kind: 'print',
        label: 'PRINT',
        subtitle: "'debug'",
        parentGroupId: 'grp1',
        targetTable: null,
        tables: [],
        sqlSnippet: "PRINT 'debug'",
        leadingComment: null,
        details: null,
        span,
        isNoise: true,
      },
      {
        id: 'n3',
        kind: 'insert',
        label: 'co_employees',
        subtitle: null,
        parentGroupId: 'grp1',
        targetTable: {
          server: 'WVNDOOR',
          database: 'WIN-PAK PRO',
          schema: 'dbo',
          tableName: 'co_employees',
          fullName: 'WVNDOOR.[WIN-PAK PRO].dbo.co_employees',
          alias: null,
          operation: 'insert',
          isTempTable: false,
          isCte: false,
          isVirtualTriggerTable: false,
        },
        tables: [
          {
            server: 'WVNDOOR',
            database: 'WIN-PAK PRO',
            schema: 'dbo',
            tableName: 'co_employees',
            fullName: 'WVNDOOR.[WIN-PAK PRO].dbo.co_employees',
            alias: null,
            operation: 'insert',
            isTempTable: false,
            isCte: false,
            isVirtualTriggerTable: false,
          },
        ],
        sqlSnippet: 'INSERT INTO ...',
        leadingComment: null,
        details: null,
        span,
        isNoise: false,
      },
      {
        id: 'n4',
        kind: 'end',
        label: 'End',
        subtitle: null,
        parentGroupId: null,
        targetTable: null,
        tables: [],
        sqlSnippet: 'END',
        leadingComment: null,
        details: null,
        span,
        isNoise: false,
      },
    ],
    edges: [
      { id: 'e1', source: 'n1', target: 'n2', kind: 'trueBranch', label: 'True' },
      { id: 'e2', source: 'n2', target: 'n3', kind: 'sequential', label: null },
      { id: 'e3', source: 'n3', target: 'n4', kind: 'sequential', label: null },
      { id: 'e4', source: 'n1', target: 'n4', kind: 'falseBranch', label: 'False' },
    ],
    groups: [
      {
        id: 'grp1',
        kind: 'ifTrue',
        title: 'IF True',
        subtitle: null,
        parentGroupId: null,
        span,
        statementCount: 2,
      },
    ],
    tables: [],
    commentedBlocks: [],
    diagnostics: [],
    metrics: {
      parseTimeMs: 1,
      totalLines: 10,
      nodeCount: 4,
      edgeCount: 4,
      groupCount: 1,
      tableCount: 1,
      commentedBlockCount: 0,
    },
    lineage: null,
  };
}

describe('filterAndContractGraph', () => {
  it('contracts hidden PRINT node and preserves TrueBranch label', () => {
    const doc = makeDoc();
    const res = filterAndContractGraph(
      doc,
      {
        showPrint: false,
        showSet: true,
        showWaitfor: true,
        showDeclare: true,
        showCommentedBlocks: false,
      },
      []
    );

    expect(res.nodes.map((n) => n.id)).toEqual(['n1', 'n3', 'n4']);
    expect(res.edges).toContainEqual(
      expect.objectContaining({
        source: 'n1',
        target: 'n3',
        kind: 'trueBranch',
        label: 'True',
      })
    );
    expect(res.edges).toContainEqual(
      expect.objectContaining({
        source: 'n3',
        target: 'n4',
      })
    );
  });

  it('redirects edges to group node and builds summary when collapsed', () => {
    const doc = makeDoc();
    const res = filterAndContractGraph(
      doc,
      {
        showPrint: false,
        showSet: true,
        showWaitfor: true,
        showDeclare: true,
        showCommentedBlocks: false,
      },
      ['grp1']
    );

    expect(res.nodes.map((n) => n.id)).toEqual(['n1', 'n4']);
    expect(res.groups.map((g) => g.id)).toEqual(['grp1']);
    expect(res.collapsedSummaries.grp1).toEqual({
      stepCount: 1,
      tables: ['co_employees'],
      servers: ['WVNDOOR'],
      hasLoop: false,
      hasExec: false,
    });
    expect(res.edges).toContainEqual(
      expect.objectContaining({ source: 'n1', target: 'grp1', kind: 'trueBranch', label: 'True' })
    );
    expect(res.edges).toContainEqual(
      expect.objectContaining({ source: 'grp1', target: 'n4', kind: 'sequential' })
    );
  });
});
