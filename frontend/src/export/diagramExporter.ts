import { getNodesBounds, getViewportForBounds, type Node } from '@xyflow/react';
import { toPng, toSvg } from 'html-to-image';
import type {
  FlowGraphDocument,
  WorkspaceFileInput,
  WorkspaceParseResult,
} from '../types/flowGraph';

function sanitizeId(id: string): string {
  return id.replace(/[^a-zA-Z0-9_]/g, '_');
}

function escapeMermaidText(text: string): string {
  return text.replace(/"/g, "'").replace(/[\r\n]+/g, ' ').trim();
}

export function generateMermaid(
  doc: FlowGraphDocument,
  viewMode: 'execution' | 'lineage' | 'joins'
): string {
  if (viewMode === 'joins' && doc.joinGraph) {
    const lines: string[] = ['flowchart LR'];
    for (const tbl of doc.joinGraph.tables) {
      const tId = sanitizeId(tbl.id);
      const aliasSuffix = tbl.aliases.length > 0 ? ` (${tbl.aliases[0]})` : '';
      lines.push(`    ${tId}["${escapeMermaidText(tbl.tableName + aliasSuffix)}"]`);
    }
    for (const edge of doc.joinGraph.edges) {
      const prefix =
        edge.joinKind === 'left' && edge.isOracleOuterPlus ? 'LEFT (+)' : edge.joinKind.toUpperCase();
      const cols = edge.columnPairs.map((p) => (p.leftColumn === p.rightColumn ? p.leftColumn : `${p.leftColumn}=${p.rightColumn}`)).join(', ');
      const lbl = cols ? `${prefix}: ${cols}` : prefix;
      lines.push(
        `    ${sanitizeId(edge.sourceTableId)} -->|"${escapeMermaidText(lbl)}"| ${sanitizeId(edge.targetTableId)}`
      );
    }
    return lines.join('\n');
  }

  if (viewMode === 'lineage' && doc.lineage) {
    const lines: string[] = ['flowchart LR'];
    for (const cluster of doc.lineage.clusters) {
      const cId = sanitizeId(cluster.id);
      lines.push(`    subgraph ${cId}["${escapeMermaidText(cluster.name)}"]`);
      for (const tbl of doc.lineage.tables.filter((t) => t.clusterId === cluster.id)) {
        const tId = sanitizeId(tbl.id);
        const ops = tbl.operations.map((o) => o[0].toUpperCase()).join('/');
        lines.push(`        ${tId}["${escapeMermaidText(tbl.tableName)} (${ops})"]`);
      }
      lines.push('    end');
    }
    for (const edge of doc.lineage.edges) {
      const opUpper = edge.operation.toUpperCase();
      if (edge.edgeKind === 'variableData' || edge.edgeKind === 'conditionGuard') {
        const prefix = edge.edgeKind === 'variableData' ? 'VIA' : 'IF';
        const vars = edge.viaVariables?.length ? edge.viaVariables.join(', ') : '';
        const lbl = vars ? `${prefix} ${vars} -> ${opUpper}` : `${prefix} -> ${opUpper}`;
        lines.push(
          `    ${sanitizeId(edge.sourceTableId)} -.->|"${escapeMermaidText(lbl)}"| ${sanitizeId(edge.targetTableId)}`
        );
      } else {
        lines.push(
          `    ${sanitizeId(edge.sourceTableId)} -->|${opUpper}| ${sanitizeId(edge.targetTableId)}`
        );
      }
    }
    return lines.join('\n');
  }

  const lines: string[] = ['flowchart TD'];
  const groupsByParent = new Map<string | null, typeof doc.groups>();
  for (const g of doc.groups) {
    const key = g.parentGroupId ?? null;
    const list = groupsByParent.get(key) ?? [];
    list.push(g);
    groupsByParent.set(key, list);
  }

  const formatNode = (n: (typeof doc.nodes)[number]) => {
    const id = sanitizeId(n.id);
    const label = escapeMermaidText(`${n.kind.toUpperCase()}: ${n.label}`);
    if (n.kind === 'ifCondition' || n.kind === 'whileCondition') {
      return `${id}{{"${label}"}}`;
    }
    if (n.kind === 'start' || n.kind === 'end' || n.kind === 'triggerEntry') {
      return `${id}(["${label}"])`;
    }
    return `${id}["${label}"]`;
  };

  const emitGroup = (parentId: string | null, indent: string) => {
    for (const n of doc.nodes.filter((x) => (x.parentGroupId ?? null) === parentId && !x.isNoise)) {
      lines.push(`${indent}${formatNode(n)}`);
    }
    for (const g of groupsByParent.get(parentId) ?? []) {
      lines.push(`${indent}subgraph ${sanitizeId(g.id)}["${escapeMermaidText(g.title)}"]`);
      emitGroup(g.id, `${indent}    `);
      lines.push(`${indent}end`);
    }
  };

  emitGroup(null, '    ');

  const visibleIds = new Set(doc.nodes.filter((n) => !n.isNoise).map((n) => n.id));
  for (const e of doc.edges) {
    if (!visibleIds.has(e.source) || !visibleIds.has(e.target)) continue;
    const src = sanitizeId(e.source);
    const dst = sanitizeId(e.target);
    const arrow =
      e.kind === 'catchBranch' || e.kind === 'loopBack' || e.kind === 'returnExit'
        ? '-.->'
        : '-->';
    lines.push(e.label ? `    ${src} ${arrow}|"${escapeMermaidText(e.label)}"| ${dst}` : `    ${src} ${arrow} ${dst}`);
  }

  return lines.join('\n');
}

export function generateMarkdownReport(
  doc: FlowGraphDocument,
  fileName: string,
  workspace: WorkspaceParseResult | null,
  viewMode: 'execution' | 'lineage' | 'joins'
): string {
  const title = doc.objects[0]?.name ?? fileName;
  const mermaid = generateMermaid(doc, viewMode);

  const lines: string[] = [
    `# SmartDiagram Report — \`${title}\``,
    '',
    `- **File:** \`${fileName}\``,
    `- **Dialect:** \`${doc.dialect}\``,
    `- **Metrics:** ${doc.metrics.nodeCount} nodes · ${doc.metrics.tableCount} tables · ${doc.metrics.parseTimeMs}ms`,
    '',
    `## ${viewMode === 'lineage' ? 'Data Lineage Diagram' : viewMode === 'joins' ? 'Table Join Graph' : 'Execution Flow Diagram'}`,
    '',
    '```mermaid',
    mermaid,
    '```',
    '',
    '## CRUD Table Impact Matrix',
    '',
    '| Server / DB | Table | Operations | References |',
    '| :--- | :--- | :--- | ---: |',
  ];

  for (const t of doc.tables) {
    const scope = t.server ?? t.database ?? 'Local DB';
    const ops = t.operations.map((o) => o.toUpperCase()).join(', ');
    lines.push(`| ${scope} | \`${t.tableName}\` | ${ops} | ${t.referenceCount} |`);
  }

  if (workspace && workspace.links.length > 0) {
    lines.push('', '## Cross-Object Links (`EXEC` / `TRIGGER`)', '', '| Kind | Target Object | Target Table / Events |', '| :--- | :--- | :--- |');
    for (const l of workspace.links) {
      const detail = l.triggerTable ? `${l.triggerTable} (${(l.triggerEvents ?? []).join(', ')})` : 'Procedure / Function';
      lines.push(`| ${l.kind} | \`${l.targetObjectName}\` | ${detail} |`);
    }
  }

  return lines.join('\n');
}

export async function exportDiagramImage(
  format: 'png' | 'svg',
  nodes: Node[],
  fileBaseName: string
): Promise<void> {
  const viewportEl = document.querySelector('.react-flow__viewport') as HTMLElement | null;
  if (!viewportEl || nodes.length === 0) return;

  const bounds = getNodesBounds(nodes);
  const width = Math.max(800, Math.min(3600, Math.ceil(bounds.width + 160)));
  const height = Math.max(600, Math.min(3600, Math.ceil(bounds.height + 160)));
  const viewport = getViewportForBounds(bounds, width, height, 0.1, 1.5, 0.08);

  const options = {
    backgroundColor: '#020617',
    width,
    height,
    style: {
      width: `${width}px`,
      height: `${height}px`,
      transform: `translate(${viewport.x}px, ${viewport.y}px) scale(${viewport.zoom})`,
    },
  };

  const dataUrl = format === 'png' ? await toPng(viewportEl, options) : await toSvg(viewportEl, options);
  triggerDownload(dataUrl, `${fileBaseName}.${format}`);
}

export function downloadTextFile(content: string, filename: string, mimeType = 'text/plain;charset=utf-8'): void {
  const blob = new Blob([content], { type: mimeType });
  const url = URL.createObjectURL(blob);
  triggerDownload(url, filename);
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export function serializeWorkspaceJson(tabs: WorkspaceFileInput[]): string {
  return JSON.stringify({ version: 1, exportedAt: new Date().toISOString(), tabs }, null, 2);
}

export function parseWorkspaceJson(raw: string): WorkspaceFileInput[] {
  const parsed = JSON.parse(raw) as { tabs?: WorkspaceFileInput[] } | WorkspaceFileInput[];
  const list = Array.isArray(parsed) ? parsed : parsed.tabs;
  if (!Array.isArray(list) || list.length === 0) {
    throw new Error('Invalid workspace JSON: missing tabs array.');
  }
  return list.map((item, idx) => ({
    fileId: item.fileId || `tab-${Date.now()}-${idx}`,
    fileName: item.fileName || `file_${idx + 1}.sql`,
    dialect: item.dialect || 'tsql',
    sql: item.sql ?? '',
  }));
}

function triggerDownload(url: string, filename: string): void {
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
}
