import type {
  FlowEdge,
  FlowEdgeKind,
  FlowGraphDocument,
  FlowGroup,
  FlowNode,
} from '../types/flowGraph';
import type { NoiseFilters } from '../store/useDiagramStore';

export interface CollapsedGroupSummary {
  stepCount: number;
  tables: string[];
  servers: string[];
  hasLoop: boolean;
  hasExec: boolean;
}

export interface FilteredGraph {
  nodes: FlowNode[];
  edges: FlowEdge[];
  groups: FlowGroup[];
  collapsedSummaries: Record<string, CollapsedGroupSummary>;
}

function isHiddenByFilter(node: FlowNode, filters: NoiseFilters): boolean {
  switch (node.kind) {
    case 'print':
      return !filters.showPrint;
    case 'set':
      return !filters.showSet;
    case 'waitfor':
      return !filters.showWaitfor;
    case 'declare':
      return !filters.showDeclare;
    case 'commentedBlock':
      return !filters.showCommentedBlocks;
    default:
      return false;
  }
}

function pickMergedEdgeMeta(
  incoming: FlowEdge,
  outgoing: FlowEdge
): { kind: FlowEdgeKind; label: string | null } {
  if (incoming.kind !== 'sequential') {
    return { kind: incoming.kind, label: incoming.label };
  }
  return { kind: outgoing.kind, label: outgoing.label };
}

export function filterAndContractGraph(
  doc: FlowGraphDocument,
  filters: NoiseFilters,
  collapsedGroupIds: string[]
): FilteredGraph {
  const hiddenIds = new Set<string>();
  for (const node of doc.nodes) {
    if (isHiddenByFilter(node, filters)) {
      hiddenIds.add(node.id);
    }
  }

  // Step 1: Contract hidden noise nodes while preserving CFG connectivity & branch labels
  let workingEdges: FlowEdge[] = doc.edges.map((e) => ({ ...e }));

  for (const hiddenId of hiddenIds) {
    const incoming = workingEdges.filter((e) => e.target === hiddenId && e.source !== hiddenId);
    const outgoing = workingEdges.filter((e) => e.source === hiddenId && e.target !== hiddenId);
    const remaining = workingEdges.filter((e) => e.source !== hiddenId && e.target !== hiddenId);

    const seen = new Set(remaining.map((e) => `${e.source}->${e.target}:${e.kind}:${e.label ?? ''}`));
    let bridgeSeq = 0;

    for (const inc of incoming) {
      for (const out of outgoing) {
        if (inc.source === out.target && inc.kind === 'sequential' && out.kind === 'sequential') {
          continue;
        }
        const meta = pickMergedEdgeMeta(inc, out);
        const key = `${inc.source}->${out.target}:${meta.kind}:${meta.label ?? ''}`;
        if (!seen.has(key)) {
          seen.add(key);
          remaining.push({
            id: `c_${hiddenId}_${++bridgeSeq}_${inc.source}_${out.target}`,
            source: inc.source,
            target: out.target,
            kind: meta.kind,
            label: meta.label,
          });
        }
      }
    }

    workingEdges = remaining;
  }

  const unhiddenNodes = doc.nodes.filter((n) => !hiddenIds.has(n.id));
  const groupById = new Map(doc.groups.map((g) => [g.id, g]));

  // Keep only groups that contain at least one visible descendant node
  const activeGroupIds = new Set<string>();
  for (const node of unhiddenNodes) {
    let cur = node.parentGroupId;
    while (cur) {
      activeGroupIds.add(cur);
      cur = groupById.get(cur)?.parentGroupId ?? null;
    }
  }

  const activeGroups = doc.groups.filter((g) => activeGroupIds.has(g.id));
  const collapsedSet = new Set(collapsedGroupIds.filter((id) => activeGroupIds.has(id)));

  // Step 2: Collapse groups (top-most collapsed ancestor owns all descendants)
  const getTopCollapsedAncestor = (groupId: string | null): string | null => {
    let cur = groupId;
    let topCollapsed: string | null = null;
    while (cur) {
      if (collapsedSet.has(cur)) {
        topCollapsed = cur;
      }
      cur = groupById.get(cur)?.parentGroupId ?? null;
    }
    return topCollapsed;
  };

  const collapsedSummaries: Record<string, CollapsedGroupSummary> = {};
  const hiddenByCollapseNodes = new Set<string>();
  const hiddenByCollapseGroups = new Set<string>();

  for (const gid of collapsedSet) {
    // Only summarize top-level collapsed groups (nested ones are hidden inside them)
    const parentCollapsed = getTopCollapsedAncestor(groupById.get(gid)?.parentGroupId ?? null);
    if (parentCollapsed) {
      hiddenByCollapseGroups.add(gid);
      continue;
    }
    collapsedSummaries[gid] = {
      stepCount: 0,
      tables: [],
      servers: [],
      hasLoop: groupById.get(gid)?.kind === 'whileLoop',
      hasExec: false,
    };
  }

  const tableSets: Record<string, Set<string>> = {};
  const serverSets: Record<string, Set<string>> = {};
  const ownerMap = new Map<string, string>(); // nodeId -> topCollapsedGroupId (or nodeId if visible)

  for (const node of unhiddenNodes) {
    const ownerGroup = getTopCollapsedAncestor(node.parentGroupId);
    if (ownerGroup) {
      hiddenByCollapseNodes.add(node.id);
      ownerMap.set(node.id, ownerGroup);

      const summary = collapsedSummaries[ownerGroup];
      if (summary) {
        summary.stepCount++;
        if (node.kind === 'whileCondition') summary.hasLoop = true;
        if (node.kind === 'exec') summary.hasExec = true;

        tableSets[ownerGroup] ??= new Set();
        serverSets[ownerGroup] ??= new Set();
        for (const t of node.tables) {
          if (!t.isCte) {
            tableSets[ownerGroup].add(t.tableName);
          }
          const qualifier = t.server ?? t.database;
          if (qualifier) {
            serverSets[ownerGroup].add(qualifier);
          }
        }
      }
    } else {
      ownerMap.set(node.id, node.id);
    }
  }

  for (const gid of Object.keys(collapsedSummaries)) {
    collapsedSummaries[gid].tables = Array.from(tableSets[gid] ?? []);
    collapsedSummaries[gid].servers = Array.from(serverSets[gid] ?? []);
  }

  // Hide descendant groups nested under a collapsed parent
  for (const grp of activeGroups) {
    const parentCollapsed = getTopCollapsedAncestor(grp.parentGroupId);
    if (parentCollapsed) {
      hiddenByCollapseGroups.add(grp.id);
    }
  }

  // Rewrite edges across collapsed group boundaries
  const finalEdges: FlowEdge[] = [];
  const seenFinalEdges = new Set<string>();

  for (const edge of workingEdges) {
    const newSource = ownerMap.get(edge.source) ?? edge.source;
    const newTarget = ownerMap.get(edge.target) ?? edge.target;

    // Drop internal edges completely inside the same collapsed group
    if (newSource === newTarget && collapsedSet.has(newSource)) {
      continue;
    }

    const key = `${newSource}->${newTarget}:${edge.kind}:${edge.label ?? ''}`;
    if (!seenFinalEdges.has(key)) {
      seenFinalEdges.add(key);
      finalEdges.push({
        ...edge,
        source: newSource,
        target: newTarget,
      });
    }
  }

  return {
    nodes: unhiddenNodes.filter((n) => !hiddenByCollapseNodes.has(n.id)),
    edges: finalEdges,
    groups: activeGroups.filter((g) => !hiddenByCollapseGroups.has(g.id)),
    collapsedSummaries,
  };
}
