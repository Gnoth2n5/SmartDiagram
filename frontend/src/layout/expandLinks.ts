import type {
  CrossObjectLink,
  FlowEdge,
  FlowGraphDocument,
  FlowGroup,
  FlowNode,
  WorkspaceParseResult,
} from '../types/flowGraph';

export function expandCrossObjectLinks(
  doc: FlowGraphDocument,
  activeFileId: string,
  workspace: WorkspaceParseResult | null,
  expandedLinkIds: string[]
): FlowGraphDocument {
  if (!workspace || expandedLinkIds.length === 0) {
    return doc;
  }

  const expandedSet = new Set(expandedLinkIds);
  const activeLinks = workspace.links.filter(
    (l) => l.sourceFileId === activeFileId && expandedSet.has(l.linkId)
  );
  if (activeLinks.length === 0) {
    return doc;
  }

  const nodes = [...doc.nodes];
  const edges = [...doc.edges];
  const groups = [...doc.groups];
  const visitedObjects = new Set<string>(
    doc.objects.map((o) => `${activeFileId}:${o.id}`)
  );

  for (const link of activeLinks) {
    expandSingleLink(
      link,
      workspace,
      nodes,
      edges,
      groups,
      visitedObjects,
      1
    );
  }

  return {
    ...doc,
    nodes,
    edges,
    groups,
  };
}

function expandSingleLink(
  link: CrossObjectLink,
  workspace: WorkspaceParseResult,
  nodes: FlowNode[],
  edges: FlowEdge[],
  groups: FlowGroup[],
  visitedObjects: Set<string>,
  currentDepth: number
): void {
  if (currentDepth > 3) return;

  const visitKey = `${link.targetFileId}:${link.targetObjectId}`;
  if (visitedObjects.has(visitKey)) {
    return;
  }

  const targetFile = workspace.files.find((f) => f.fileId === link.targetFileId);
  if (!targetFile) return;

  const sourceNode = nodes.find((n) => n.id === link.sourceNodeId);
  if (!sourceNode) return;

  const targetDoc = targetFile.document;
  const targetObj = targetDoc.objects.find((o) => o.id === link.targetObjectId);
  if (!targetObj) return;

  // Select inner nodes & groups belonging to targetObj (excluding start/end terminals)
  const innerRawNodes = targetDoc.nodes.filter(
    (n) =>
      n.kind !== 'start' &&
      n.kind !== 'end' &&
      n.kind !== 'triggerEntry' &&
      n.span.startLine >= targetObj.span.startLine &&
      n.span.endLine <= targetObj.span.endLine
  );

  if (innerRawNodes.length === 0) return;

  visitedObjects.add(visitKey);
  const prefix = `exp_${link.linkId}__`;
  const innerNodeIds = new Set(innerRawNodes.map((n) => n.id));
  const innerGroupIds = new Set<string>();
  for (const n of innerRawNodes) {
    if (n.parentGroupId) innerGroupIds.add(n.parentGroupId);
  }

  const expGroupId = `${prefix}root`;
  const groupKind =
    link.kind === 'execCall'
      ? 'expandedExec'
      : link.kind === 'viewRef'
        ? 'expandedView'
        : 'expandedTrigger';
  const groupTitle =
    link.kind === 'execCall'
      ? `EXEC ${link.targetObjectName}`
      : link.kind === 'viewRef'
        ? `VIEW ${link.targetObjectName}`
        : `TRIGGER ${link.targetObjectName}`;

  groups.push({
    id: expGroupId,
    kind: groupKind,
    title: groupTitle,
    subtitle: targetFile.fileName,
    parentGroupId: sourceNode.parentGroupId,
    span: targetObj.span,
    statementCount: innerRawNodes.length,
  });

  // Clone inner groups (nested under expGroupId if top-level)
  for (const g of targetDoc.groups) {
    if (!innerGroupIds.has(g.id)) continue;
    groups.push({
      ...g,
      id: `${prefix}${g.id}`,
      parentGroupId: g.parentGroupId && innerGroupIds.has(g.parentGroupId)
        ? `${prefix}${g.parentGroupId}`
        : expGroupId,
    });
  }

  // Clone inner nodes
  for (const n of innerRawNodes) {
    nodes.push({
      ...n,
      id: `${prefix}${n.id}`,
      parentGroupId: n.parentGroupId && innerGroupIds.has(n.parentGroupId)
        ? `${prefix}${n.parentGroupId}`
        : expGroupId,
    });
  }

  // Clone internal edges
  const innerEdges = targetDoc.edges.filter(
    (e) => innerNodeIds.has(e.source) && innerNodeIds.has(e.target)
  );
  for (const e of innerEdges) {
    edges.push({
      ...e,
      id: `${prefix}${e.id}`,
      source: `${prefix}${e.source}`,
      target: `${prefix}${e.target}`,
    });
  }

  // Find entry nodes (no incoming internal edge) & exit nodes (no outgoing internal edge)
  const targetsInside = new Set(innerEdges.map((e) => e.target));
  const sourcesInside = new Set(innerEdges.map((e) => e.source));
  const entryIds = innerRawNodes.filter((n) => !targetsInside.has(n.id)).map((n) => n.id);
  const exitIds = innerRawNodes.filter((n) => !sourcesInside.has(n.id)).map((n) => n.id);

  const entryId = entryIds[0] ?? innerRawNodes[0].id;
  const effectiveExits = exitIds.length > 0 ? exitIds : [innerRawNodes[innerRawNodes.length - 1].id];

  // Connect sourceNode -> expanded entry
  edges.push({
    id: `${prefix}enter`,
    source: sourceNode.id,
    target: `${prefix}${entryId}`,
    kind: link.kind === 'execCall' ? 'execCall' : 'triggerFire',
    label: link.kind === 'execCall' ? 'EXEC' : 'Trigger',
  });

  // Re-wire sourceNode's outgoing edges (except other inline links) so flow passes through expanded routine
  if (link.kind === 'execCall') {
    const outgoingFromSource = edges
      .map((e, idx) => ({ e, idx }))
      .filter(
        ({ e }) =>
          e.source === sourceNode.id &&
          !e.id.startsWith(prefix) &&
          e.kind !== 'execCall' &&
          e.kind !== 'triggerFire'
      );

    for (let i = outgoingFromSource.length - 1; i >= 0; i--) {
      edges.splice(outgoingFromSource[i].idx, 1);
    }

    for (const { e } of outgoingFromSource) {
      for (const ex of effectiveExits) {
        edges.push({
          ...e,
          id: `${prefix}out_${ex}_${e.target}`,
          source: `${prefix}${ex}`,
        });
      }
    }
  }
}
