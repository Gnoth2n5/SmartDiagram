import type { Edge, Node, Rect } from '@xyflow/react';
import { filterAndContractGraph } from '../layout/filterGraph';
import type {
  DataLineageGraph,
  FlowGraphDocument,
  WorkspaceFileInput,
  WorkspaceParseResult,
} from '../types/flowGraph';

export interface ExportNoiseFilters {
  showPrint: boolean;
  showSet: boolean;
  showWaitfor: boolean;
  showDeclare: boolean;
  showCommentedBlocks: boolean;
}

export interface ExportTextOptions {
  filters?: ExportNoiseFilters;
  showIndirectLineage?: boolean;
  showFilterJoinSubqueries?: boolean;
  selectedJoinBranchId?: string | null;
  fallbackLineage?: DataLineageGraph | null;
}

export interface ExportImageParams {
  nodes: Node[];
  edges: Edge[];
  nodesBounds: Rect;
  fileBaseName: string;
}

const DEFAULT_EXPORT_FILTERS: ExportNoiseFilters = {
  showPrint: false,
  showSet: true,
  showWaitfor: true,
  showDeclare: true,
  showCommentedBlocks: false,
};

function sanitizeId(id: string): string {
  return id.replace(/[^a-zA-Z0-9_]/g, '_');
}

function escapeMermaidText(text: string): string {
  return text.replace(/"/g, "'").replace(/[\r\n]+/g, ' ').trim();
}

export function generateMermaid(
  doc: FlowGraphDocument,
  viewMode: 'execution' | 'lineage' | 'joins',
  options?: ExportTextOptions
): string {
  if (viewMode === 'joins' && doc.joinGraph) {
    const jg = doc.joinGraph;
    const branchId = options?.selectedJoinBranchId ?? null;
    const showFilterSub = options?.showFilterJoinSubqueries ?? false;

    const visibleEdges = jg.edges.filter((e) => {
      if (!showFilterSub && e.isFilterSubquery) return false;
      if (branchId && e.branchIds && e.branchIds.length > 0 && !e.branchIds.includes(branchId)) {
        return false;
      }
      return true;
    });

    const activeTableIds = new Set<string>();
    for (const e of visibleEdges) {
      activeTableIds.add(e.sourceTableId);
      activeTableIds.add(e.targetTableId);
    }

    const visibleTables = jg.tables.filter((t) => {
      if (branchId && t.branchIds && t.branchIds.length > 0 && !t.branchIds.includes(branchId)) {
        return activeTableIds.has(t.id);
      }
      if (!showFilterSub && t.isFilterOnly && !activeTableIds.has(t.id)) {
        return false;
      }
      return true;
    });

    const lines: string[] = ['flowchart LR'];
    for (const tbl of visibleTables) {
      const tId = sanitizeId(tbl.id);
      const aliasSuffix = tbl.aliases.length > 0 ? ` (${tbl.aliases[0]})` : '';
      const filterSuffix = tbl.isFilterOnly ? ' [EXISTS]' : '';
      const selCount = tbl.selectedColumns?.length ? ` · ${tbl.selectedColumns.length} cols` : '';
      lines.push(`    ${tId}["${escapeMermaidText(tbl.tableName + aliasSuffix + filterSuffix + selCount)}"]`);
    }

    for (const edge of visibleEdges) {
      const prefix = edge.isFilterSubquery
        ? 'NOT EXISTS'
        : edge.joinKind === 'left' && edge.isOracleOuterPlus
          ? 'LEFT (+)'
          : edge.joinKind.toUpperCase();
      const cols = edge.columnPairs
        .map((p) => (p.leftColumn === p.rightColumn ? p.leftColumn : `${p.leftColumn}=${p.rightColumn}`))
        .join(', ');
      const lbl = cols ? `${prefix}: ${cols}` : prefix;
      const arrow = edge.isFilterSubquery ? '-.->' : '-->';
      lines.push(
        `    ${sanitizeId(edge.sourceTableId)} ${arrow}|"${escapeMermaidText(lbl)}"| ${sanitizeId(edge.targetTableId)}`
      );
    }

    const activeProjections = branchId
      ? (jg.projections ?? []).filter((p) => !p.branchId || p.branchId === branchId)
      : (jg.projections ?? []).filter(
          (p, _, arr) =>
            arr.length === 1 || !p.operationKind || p.operationKind === 'view' || p.operationKind === 'select'
        );

    for (const proj of activeProjections) {
      const projId = sanitizeId(`view_output_${proj.viewName}_${proj.startLine}`);
      const opTitle =
        proj.operationKind === 'insert'
          ? 'INSERT TARGET'
          : proj.operationKind === 'update'
            ? 'UPDATE SET'
            : proj.operationKind === 'delete'
              ? 'DELETE TARGET'
              : proj.operationKind === 'merge'
                ? 'MERGE TARGET'
                : 'VIEW OUTPUT';
      const colPreview = proj.columns
        .slice(0, 8)
        .map((c) => c.outputName)
        .join(', ');
      const more = proj.columns.length > 8 ? ` (+${proj.columns.length - 8} more)` : '';
      lines.push(
        `    ${projId}[["${opTitle}: ${escapeMermaidText(proj.viewName)} (${proj.columns.length} cols)${colPreview ? ` — ${escapeMermaidText(colPreview + more)}` : ''}"]]`
      );
      const linkedSources = new Set<string>();
      for (const col of proj.columns) {
        if (!col.sourceTable) continue;
        const match = visibleTables.find(
          (t) => t.tableName.toLowerCase() === col.sourceTable!.toLowerCase()
        );
        if (match && !linkedSources.has(match.id)) {
          linkedSources.add(match.id);
          lines.push(`    ${sanitizeId(match.id)} -.->|"${proj.operationKind === 'insert' ? 'INSERT' : 'SELECT'}"| ${projId}`);
        }
      }
    }

    return lines.join('\n');
  }

  const lineage = doc.lineage ?? options?.fallbackLineage ?? null;
  if (viewMode === 'lineage' && lineage) {
    const showIndirect = options?.showIndirectLineage ?? true;
    const visibleEdges = showIndirect
      ? lineage.edges
      : lineage.edges.filter((e) => !e.edgeKind || e.edgeKind === 'direct');
    const emittedTableIds = new Set<string>();

    const lines: string[] = ['flowchart LR'];
    for (const cluster of lineage.clusters) {
      const clusterTables = lineage.tables.filter((t) => t.clusterId === cluster.id);
      if (clusterTables.length === 0) continue;
      const cId = sanitizeId(cluster.id);
      lines.push(`    subgraph ${cId}["${escapeMermaidText(cluster.name)}"]`);
      for (const tbl of clusterTables) {
        emittedTableIds.add(tbl.id);
        const tId = sanitizeId(tbl.id);
        const ops = tbl.operations.map((o) => o[0].toUpperCase()).join('/');
        const badges = [
          tbl.isView ? 'VIEW' : null,
          ops ? `(${ops})` : null,
          tbl.selfOperations && tbl.selfOperations.length > 0 ? '[SELF]' : null,
        ]
          .filter(Boolean)
          .join(' ');
        lines.push(`        ${tId}["${escapeMermaidText(`${tbl.tableName} ${badges}`)}"]`);
      }
      lines.push('    end');
    }

    for (const tbl of lineage.tables) {
      if (emittedTableIds.has(tbl.id)) continue;
      const tId = sanitizeId(tbl.id);
      const ops = tbl.operations.map((o) => o[0].toUpperCase()).join('/');
      lines.push(`    ${tId}["${escapeMermaidText(tbl.tableName)} (${ops})"]`);
    }

    for (const edge of visibleEdges) {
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

  const filtered = filterAndContractGraph(doc, options?.filters ?? DEFAULT_EXPORT_FILTERS, []);
  const lines: string[] = ['flowchart TD'];
  const groupsByParent = new Map<string | null, typeof filtered.groups>();
  for (const g of filtered.groups) {
    const key = g.parentGroupId ?? null;
    const list = groupsByParent.get(key) ?? [];
    list.push(g);
    groupsByParent.set(key, list);
  }

  const formatNode = (n: (typeof filtered.nodes)[number]) => {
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
    for (const n of filtered.nodes.filter((x) => (x.parentGroupId ?? null) === parentId)) {
      lines.push(`${indent}${formatNode(n)}`);
    }
    for (const g of groupsByParent.get(parentId) ?? []) {
      lines.push(`${indent}subgraph ${sanitizeId(g.id)}["${escapeMermaidText(g.title)}"]`);
      emitGroup(g.id, `${indent}    `);
      lines.push(`${indent}end`);
    }
  };

  emitGroup(null, '    ');

  const visibleIds = new Set(filtered.nodes.map((n) => n.id));
  for (const e of filtered.edges) {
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
  viewMode: 'execution' | 'lineage' | 'joins',
  options?: ExportTextOptions
): string {
  const title = doc.objects[0]?.name ?? fileName;
  const effectiveLineage = doc.lineage ?? options?.fallbackLineage ?? workspace?.globalLineage ?? null;
  const mermaid = generateMermaid(doc, viewMode, {
    ...options,
    fallbackLineage: effectiveLineage,
  });

  const lines: string[] = [
    `# SmartDiagram Report — \`${title}\``,
    '',
    `- **File:** \`${fileName}\``,
    `- **Dialect:** \`${doc.dialect}\``,
    `- **View:** \`${viewMode}\``,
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

  if (viewMode === 'lineage' && effectiveLineage && effectiveLineage.edges.length > 0) {
    const showIndirect = options?.showIndirectLineage ?? true;
    const tableLookup = new Map(effectiveLineage.tables.map((t) => [t.id, t.tableName]));
    const visibleEdges = showIndirect
      ? effectiveLineage.edges
      : effectiveLineage.edges.filter((e) => !e.edgeKind || e.edgeKind === 'direct');

    lines.push(
      '',
      '## Data Lineage Edges',
      '',
      '| Source | Target | Operation | Kind | Variables | Lines |',
      '| :--- | :--- | :--- | :--- | :--- | :--- |'
    );
    for (const edge of visibleEdges) {
      const srcName = tableLookup.get(edge.sourceTableId) ?? edge.sourceTableId;
      const dstName = tableLookup.get(edge.targetTableId) ?? edge.targetTableId;
      const vars = edge.viaVariables?.length ? edge.viaVariables.join(', ') : '-';
      const lineRefs = edge.lineNumbers.length > 0 ? edge.lineNumbers.map((l) => `L${l}`).join(', ') : '-';
      lines.push(
        `| \`${srcName}\` | \`${dstName}\` | ${edge.operation.toUpperCase()} | ${edge.edgeKind ?? 'direct'} | ${vars} | ${lineRefs} |`
      );
    }
  }

  if (viewMode === 'joins' && doc.joinGraph) {
    const jg = doc.joinGraph;
    const tableLookup = new Map(jg.tables.map((t) => [t.id, t.tableName]));
    const showFilterSub = options?.showFilterJoinSubqueries ?? false;
    const branchId = options?.selectedJoinBranchId ?? null;
    const visibleEdges = jg.edges.filter((e) => {
      if (!showFilterSub && e.isFilterSubquery) return false;
      if (branchId && e.branchIds && e.branchIds.length > 0 && !e.branchIds.includes(branchId)) {
        return false;
      }
      return true;
    });

    if (visibleEdges.length > 0) {
      lines.push(
        '',
        '## Join Relationships',
        '',
        '| Left Table | Right Table | Join Kind | Conditions | Lines |',
        '| :--- | :--- | :--- | :--- | :--- |'
      );
      for (const edge of visibleEdges) {
        const leftName = tableLookup.get(edge.sourceTableId) ?? edge.sourceTableId;
        const rightName = tableLookup.get(edge.targetTableId) ?? edge.targetTableId;
        const kind = edge.isFilterSubquery
          ? 'NOT EXISTS'
          : edge.joinKind === 'left' && edge.isOracleOuterPlus
            ? 'LEFT (+)'
            : edge.joinKind.toUpperCase();
        const conds =
          edge.columnPairs.length > 0
            ? edge.columnPairs.map((p) => `${p.leftColumn} = ${p.rightColumn}`).join(', ')
            : '-';
        const lineRefs = edge.lineNumbers.length > 0 ? edge.lineNumbers.map((l) => `L${l}`).join(', ') : '-';
        lines.push(`| \`${leftName}\` | \`${rightName}\` | ${kind} | ${conds} | ${lineRefs} |`);
      }
    }

    const exportProjections = branchId
      ? (jg.projections ?? []).filter((p) => !p.branchId || p.branchId === branchId)
      : (jg.projections ?? []).filter(
          (p, _, arr) =>
            arr.length === 1 || !p.operationKind || p.operationKind === 'view' || p.operationKind === 'select'
        );

    for (const proj of exportProjections) {
      if (proj.columns.length === 0) continue;
      const heading =
        proj.operationKind === 'insert'
          ? `INSERT Target Columns (\`${proj.viewName}\`)`
          : proj.operationKind === 'update'
            ? `UPDATE SET Columns (\`${proj.viewName}\`)`
            : `View Output Columns (\`${proj.viewName}\`)`;
      lines.push(
        '',
        `## ${heading}`,
        '',
        '| Column | Source Table | Source Column | Expression | Line |',
        '| :--- | :--- | :--- | :--- | ---: |'
      );
      for (const col of proj.columns) {
        lines.push(
          `| \`${col.outputName}\` | ${col.sourceTable ? `\`${col.sourceTable}\`` : '-'} | ${col.sourceColumn ? `\`${col.sourceColumn}\`` : '-'} | \`${escapeMermaidText(col.expression)}\` | L${col.line} |`
        );
      }
    }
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

function hasExternalUrl(cssText: string): boolean {
  const matches = cssText.match(/url\(\s*(['"]?)([^)'"]+)\1\s*\)/gi);
  if (!matches) return false;
  for (const m of matches) {
    const inner = m.replace(/^url\(\s*['"]?|['"]?\s*\)$/gi, '').trim();
    if (!inner.startsWith('#') && !inner.startsWith('data:image/svg+xml')) {
      return true;
    }
  }
  return false;
}

function filterCssRule(rule: CSSRule): string {
  const cssText = rule.cssText;
  const trimmed = cssText.trimStart();

  // Skip @font-face and @keyframes rules
  if (
    rule.type === CSSRule.FONT_FACE_RULE ||
    rule.type === CSSRule.KEYFRAMES_RULE ||
    trimmed.startsWith('@font-face') ||
    trimmed.startsWith('@keyframes')
  ) {
    return '';
  }

  // Handle CSSStyleRule BEFORE CSSGroupingRule checks because CSS Nesting makes CSSStyleRule expose an empty cssRules list
  if (rule.type === CSSRule.STYLE_RULE || 'selectorText' in rule) {
    const selector = (rule as CSSStyleRule).selectorText ?? '';
    if (/\.monaco-|\.mtk\d|^\.vs-dark/.test(selector)) {
      return '';
    }
    return hasExternalUrl(cssText) ? '' : cssText;
  }

  // Filter container/grouping rules (@layer, @media, @supports) recursively
  if ('cssRules' in rule && (rule as CSSGroupingRule).cssRules?.length > 0) {
    const container = rule as CSSGroupingRule;
    const innerParts: string[] = [];
    for (const child of Array.from(container.cssRules)) {
      const kept = filterCssRule(child);
      if (kept) innerParts.push(kept);
    }
    if (innerParts.length === 0) return '';
    const openBrace = cssText.indexOf('{');
    if (openBrace === -1) return '';
    return `${cssText.slice(0, openBrace + 1)}${innerParts.join('\n')}\n}`;
  }

  if (hasExternalUrl(cssText)) {
    return '';
  }

  return cssText;
}

function collectDiagramCss(): string {
  const chunks: string[] = [];
  for (const sheet of Array.from(document.styleSheets)) {
    try {
      const rules = sheet.cssRules;
      if (!rules) continue;
      for (const rule of Array.from(rules)) {
        const kept = filterCssRule(rule);
        if (kept) chunks.push(kept);
      }
    } catch {
      // Ignore cross-origin stylesheets that block cssRules access
    }
  }
  return chunks.join('\n');
}

function computeFullDiagramBounds(
  viewportEl: HTMLElement,
  nodesBounds: Rect,
  edges: Edge[]
): Rect {
  let minX = Number.POSITIVE_INFINITY;
  let minY = Number.POSITIVE_INFINITY;
  let maxX = Number.NEGATIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;

  const expand = (x1: number, y1: number, x2: number, y2: number) => {
    if (!Number.isFinite(x1) || !Number.isFinite(y1) || !Number.isFinite(x2) || !Number.isFinite(y2)) {
      return;
    }
    minX = Math.min(minX, x1);
    minY = Math.min(minY, y1);
    maxX = Math.max(maxX, x2);
    maxY = Math.max(maxY, y2);
  };

  if (nodesBounds.width > 0 || nodesBounds.height > 0) {
    expand(nodesBounds.x, nodesBounds.y, nodesBounds.x + nodesBounds.width, nodesBounds.y + nodesBounds.height);
  }

  // Measure actual rendered DOM node boxes in graph coordinates by inverting the viewport transform
  const m = viewportEl.style.transform.match(
    /translate\(([-\d.]+)px,\s*([-\d.]+)px\)\s*scale\(([-\d.]+)\)/
  );
  const tx = m ? parseFloat(m[1]) : 0;
  const ty = m ? parseFloat(m[2]) : 0;
  const sc = m ? parseFloat(m[3]) : 1;
  const parentRect = viewportEl.parentElement?.getBoundingClientRect();

  if (parentRect && sc > 0) {
    for (const nodeEl of Array.from(viewportEl.querySelectorAll('.react-flow__node'))) {
      const r = nodeEl.getBoundingClientRect();
      if (r.width === 0 && r.height === 0) continue;
      expand(
        (r.left - parentRect.left - tx) / sc,
        (r.top - parentRect.top - ty) / sc,
        (r.right - parentRect.left - tx) / sc,
        (r.bottom - parentRect.top - ty) / sc
      );
    }
  }

  // Include routed ELK edge points & SVG edge path bounding boxes so side/bottom channels are never clipped
  for (const edge of edges) {
    const elkPoints = (edge.data as { elkPoints?: Array<{ x: number; y: number }> } | undefined)?.elkPoints;
    if (Array.isArray(elkPoints)) {
      for (const pt of elkPoints) {
        expand(pt.x, pt.y, pt.x, pt.y);
      }
    }
  }

  for (const pathEl of Array.from(viewportEl.querySelectorAll<SVGGeometryElement>('.react-flow__edge-path'))) {
    try {
      const b = pathEl.getBBox();
      if (b.width > 0 || b.height > 0) {
        expand(b.x - 16, b.y - 16, b.x + b.width + 16, b.y + b.height + 16);
      }
    } catch {
      // Ignore unrendered SVG paths
    }
  }

  if (!Number.isFinite(minX)) {
    return nodesBounds.width > 0 || nodesBounds.height > 0
      ? nodesBounds
      : { x: 0, y: 0, width: 800, height: 600 };
  }

  return {
    x: minX,
    y: minY,
    width: Math.max(1, maxX - minX),
    height: Math.max(1, maxY - minY),
  };
}

function buildSelfContainedSvg(
  viewportEl: HTMLElement,
  bounds: Rect,
  format: 'png' | 'svg'
): { svgString: string; width: number; height: number } {
  const SVG_NS = 'http://www.w3.org/2000/svg';
  const XHTML_NS = 'http://www.w3.org/1999/xhtml';
  const PADDING = 56;

  const paddedX = bounds.x - PADDING;
  const paddedY = bounds.y - PADDING;
  const paddedW = Math.max(200, bounds.width + PADDING * 2);
  const paddedH = Math.max(150, bounds.height + PADDING * 2);

  let scale = 1;
  if (format === 'png') {
    const MAX_SIDE = 10000;
    const MAX_PIXELS = 40_000_000;
    const desiredScale = 1.5;
    scale = Math.min(
      desiredScale,
      MAX_SIDE / paddedW,
      MAX_SIDE / paddedH,
      Math.sqrt(MAX_PIXELS / (paddedW * paddedH))
    );
  }

  const exportW = Math.max(1, Math.ceil(paddedW * scale));
  const exportH = Math.max(1, Math.ceil(paddedH * scale));
  const tx = -paddedX * scale;
  const ty = -paddedY * scale;

  const svgEl = document.createElementNS(SVG_NS, 'svg');
  svgEl.setAttribute('xmlns', SVG_NS);
  svgEl.setAttribute('width', String(exportW));
  svgEl.setAttribute('height', String(exportH));
  svgEl.setAttribute('viewBox', `0 0 ${exportW} ${exportH}`);

  const defsEl = document.createElementNS(SVG_NS, 'defs');

  // Preserve marker definitions if React Flow mounts them outside .react-flow__viewport
  const rfRoot = viewportEl.closest('.react-flow');
  if (rfRoot) {
    for (const marker of Array.from(rfRoot.querySelectorAll('marker'))) {
      if (!viewportEl.contains(marker)) {
        defsEl.appendChild(marker.cloneNode(true));
      }
    }
  }

  const styleEl = document.createElementNS(SVG_NS, 'style');
  styleEl.textContent = [
    collectDiagramCss(),
    '.react-flow, .react-flow__viewport { font-family: ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; color: #f1f5f9; }',
    '.react-flow * { animation: none !important; transition: none !important; }',
  ].join('\n');
  defsEl.appendChild(styleEl);
  svgEl.appendChild(defsEl);

  const bgRect = document.createElementNS(SVG_NS, 'rect');
  bgRect.setAttribute('width', '100%');
  bgRect.setAttribute('height', '100%');
  bgRect.setAttribute('fill', '#020617');
  svgEl.appendChild(bgRect);

  const foreignObj = document.createElementNS(SVG_NS, 'foreignObject');
  foreignObj.setAttribute('x', '0');
  foreignObj.setAttribute('y', '0');
  foreignObj.setAttribute('width', '100%');
  foreignObj.setAttribute('height', '100%');

  const wrapper = document.createElementNS(XHTML_NS, 'div');
  wrapper.setAttribute('class', 'react-flow dark');
  wrapper.setAttribute(
    'style',
    `width:${exportW}px;height:${exportH}px;position:relative;overflow:hidden;background:#020617;`
  );

  const viewportClone = viewportEl.cloneNode(true) as HTMLElement;
  viewportClone.style.position = 'absolute';
  viewportClone.style.left = '0';
  viewportClone.style.top = '0';
  viewportClone.style.width = `${paddedW}px`;
  viewportClone.style.height = `${paddedH}px`;
  viewportClone.style.transformOrigin = '0 0';
  viewportClone.style.transform = `translate(${tx}px, ${ty}px) scale(${scale})`;

  wrapper.appendChild(viewportClone);
  foreignObj.appendChild(wrapper);
  svgEl.appendChild(foreignObj);

  const svgString = new XMLSerializer().serializeToString(svgEl);
  return { svgString, width: exportW, height: exportH };
}

export async function exportDiagramImage(
  format: 'png' | 'svg',
  params: ExportImageParams
): Promise<void> {
  const viewportEl = document.querySelector('.react-flow__viewport') as HTMLElement | null;
  if (!viewportEl || params.nodes.length === 0) {
    throw new Error('No rendered diagram nodes available to export.');
  }

  const fullBounds = computeFullDiagramBounds(viewportEl, params.nodesBounds, params.edges);
  const { svgString, width, height } = buildSelfContainedSvg(viewportEl, fullBounds, format);

  if (format === 'svg') {
    const blob = new Blob([svgString], { type: 'image/svg+xml;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    triggerDownload(url, `${params.fileBaseName}.svg`);
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    return;
  }

  const svgDataUrl = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svgString)}`;
  const img = await new Promise<HTMLImageElement>((resolve, reject) => {
    const image = new Image();
    image.onload = () => resolve(image);
    image.onerror = () => reject(new Error('Failed to rasterize SVG diagram into PNG canvas.'));
    image.src = svgDataUrl;
  });

  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const ctx = canvas.getContext('2d');
  if (!ctx) {
    throw new Error('Browser 2D canvas context unavailable.');
  }

  ctx.fillStyle = '#020617';
  ctx.fillRect(0, 0, width, height);
  ctx.drawImage(img, 0, 0, width, height);

  const pngBlob = await new Promise<Blob>((resolve, reject) => {
    canvas.toBlob(
      (b) => (b ? resolve(b) : reject(new Error('Failed to encode PNG image blob.'))),
      'image/png'
    );
  });

  const pngUrl = URL.createObjectURL(pngBlob);
  triggerDownload(pngUrl, `${params.fileBaseName}.png`);
  setTimeout(() => URL.revokeObjectURL(pngUrl), 1500);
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
