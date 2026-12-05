import { create } from 'zustand';
import type {
  FlowGraphDocument,
  JoinGraphEdge,
  LineageEdge,
  ViewProjectionSummary,
  WorkspaceFileInput,
  WorkspaceParseResult,
} from '../types/flowGraph';
import {
  detectSqlDialect,
  parseWorkspace,
} from '../api/parseClient';
import { loadWorkspaceFromDb, saveWorkspaceToDb } from '../storage/workspaceDb';

export type FlowLayoutMode = 'vertical' | 'compact' | 'horizontal';

export interface NoiseFilters {
  showPrint: boolean;
  showSet: boolean;
  showWaitfor: boolean;
  showDeclare: boolean;
  showCommentedBlocks: boolean;
}

export const DEFAULT_NOISE_FILTERS: NoiseFilters = {
  showPrint: false,
  showSet: true,
  showWaitfor: true,
  showDeclare: true,
  showCommentedBlocks: false,
};

const CLEAR_SELECTION = {
  selectedNodeId: null,
  selectedGroupId: null,
  selectedLineageTableId: null,
  selectedLineageEdge: null,
  selectedJoinTableId: null,
  selectedJoinEdge: null,
  selectedJoinProjection: null,
} as const;

const nextJump = (state: DiagramState, line: number, endLine = line) => ({
  line,
  endLine,
  seq: (state.jumpToLineRequest?.seq ?? 0) + 1,
});

export interface FocusedEntity {
  type: 'table' | 'server';
  value: string;
}

export interface BreadcrumbItem {
  fileId: string;
  fileName: string;
  objectName: string;
  nodeId?: string;
}

const INITIAL_TAB: WorkspaceFileInput = {
  fileId: 'tab-1',
  fileName: 'query_1.sql',
  dialect: 'tsql',
  sql: '',
};

let activeAbortController: AbortController | null = null;
let debounceTimer: ReturnType<typeof setTimeout> | null = null;
let saveDbTimer: ReturnType<typeof setTimeout> | null = null;

function persistDebounced(tabs: WorkspaceFileInput[], activeTabId: string) {
  if (saveDbTimer) clearTimeout(saveDbTimer);
  saveDbTimer = setTimeout(() => {
    void saveWorkspaceToDb({ tabs, activeTabId, updatedAt: Date.now() });
  }, 400);
}

function getActiveTab(tabs: WorkspaceFileInput[], activeTabId: string): WorkspaceFileInput {
  return tabs.find((t) => t.fileId === activeTabId) ?? tabs[0];
}

export function resolveDefaultFlowLayout(doc: FlowGraphDocument | null): FlowLayoutMode {
  if (!doc) return 'vertical';
  const primaryKind = doc.objects[0]?.kind;
  if (primaryKind === 'View' || primaryKind === 'Query') return 'vertical';
  return doc.nodes.length >= 25 ? 'compact' : 'vertical';
}

function getPrimaryObjectKey(doc: FlowGraphDocument | null): string {
  const first = doc?.objects[0];
  return first ? `${first.kind}:${first.name}` : '';
}

interface DiagramState {
  tabs: WorkspaceFileInput[];
  activeTabId: string;
  workspaceResult: WorkspaceParseResult | null;

  // Derived mirrors of the active tab for seamless single-file components
  sqlText: string;
  dialect: string;
  document: FlowGraphDocument | null;

  viewMode: 'execution' | 'lineage' | 'joins';
  flowLayoutMode: FlowLayoutMode;
  flowLayoutModeManual: boolean;
  expandedLinkIds: string[];
  breadcrumbStack: BreadcrumbItem[];

  isLoading: boolean;
  error: string | null;
  filters: NoiseFilters;
  showIndirectLineage: boolean;
  showFilterJoinSubqueries: boolean;
  selectedJoinBranchId: string | null;
  highlightedProjectionCol: string | null;
  collapsedGroupIds: string[];
  selectedNodeId: string | null;
  selectedGroupId: string | null;
  selectedLineageTableId: string | null;
  selectedLineageEdge: LineageEdge | null;
  selectedJoinTableId: string | null;
  selectedJoinEdge: JoinGraphEdge | null;
  selectedJoinProjection: ViewProjectionSummary | null;
  focusedEntity: FocusedEntity | null;
  syncCursorToDiagram: boolean;
  showSqlEditor: boolean;
  jumpToLineRequest: { line: number; endLine: number; seq: number } | null;
  fitViewSeq: number;

  initWorkspace: () => Promise<void>;
  setSqlText: (sql: string, immediate?: boolean) => void;
  setDialect: (dialect: string) => void;
  autoDetectDialect: () => Promise<void>;
  parseNow: (triggerFitView?: boolean) => Promise<void>;

  addTab: (name?: string, dialect?: string, sql?: string) => void;
  closeTab: (fileId: string) => void;
  renameTab: (fileId: string, newName: string) => void;
  setActiveTab: (fileId: string, clearBreadcrumbs?: boolean) => void;
  importWorkspaceTabs: (tabs: WorkspaceFileInput[]) => Promise<void>;

  setViewMode: (mode: 'execution' | 'lineage' | 'joins') => void;
  setFlowLayoutMode: (mode: FlowLayoutMode) => void;
  toggleExpandLink: (linkId: string) => void;
  drillDownToLink: (targetFileId: string, targetObjectName: string, sourceNodeId?: string) => void;
  navigateBreadcrumb: (index: number) => void;

  toggleFilter: (key: keyof NoiseFilters) => void;
  toggleIndirectLineage: () => void;
  toggleFilterJoinSubqueries: () => void;
  setSelectedJoinBranchId: (branchId: string | null) => void;
  setHighlightedProjectionCol: (colName: string | null) => void;
  toggleGroupCollapse: (groupId: string) => void;
  collapseAllGroups: () => void;
  expandAllGroups: () => void;
  selectNode: (nodeId: string | null, jumpEditor?: boolean) => void;
  selectGroup: (groupId: string | null, jumpEditor?: boolean) => void;
  selectLineageTable: (tableId: string | null) => void;
  selectLineageEdge: (edge: LineageEdge | null) => void;
  selectJoinTable: (tableId: string | null) => void;
  selectJoinEdge: (edge: JoinGraphEdge | null) => void;
  selectJoinProjection: (proj: ViewProjectionSummary | null) => void;
  setFocusedEntity: (entity: FocusedEntity | null) => void;
  setSyncCursorToDiagram: (enabled: boolean) => void;
  toggleSqlEditor: () => void;
  inspectNodeJoins: (nodeId: string) => void;
  requestJumpToLine: (line: number, endLine?: number) => void;
  requestFitView: () => void;
}

export const useDiagramStore = create<DiagramState>((set, get) => ({
  tabs: [INITIAL_TAB],
  activeTabId: INITIAL_TAB.fileId,
  workspaceResult: null,

  sqlText: INITIAL_TAB.sql,
  dialect: INITIAL_TAB.dialect,
  document: null,

  viewMode: 'execution',
  flowLayoutMode: 'vertical',
  flowLayoutModeManual: false,
  expandedLinkIds: [],
  breadcrumbStack: [],

  isLoading: false,
  error: null,
  filters: DEFAULT_NOISE_FILTERS,
  showIndirectLineage: true,
  showFilterJoinSubqueries: false,
  selectedJoinBranchId: null,
  highlightedProjectionCol: null,
  collapsedGroupIds: [],
  selectedNodeId: null,
  selectedGroupId: null,
  selectedLineageTableId: null,
  selectedLineageEdge: null,
  selectedJoinTableId: null,
  selectedJoinEdge: null,
  selectedJoinProjection: null,
  focusedEntity: null,
  syncCursorToDiagram: true,
  showSqlEditor: true,
  jumpToLineRequest: null,
  fitViewSeq: 0,

  initWorkspace: async () => {
    const persisted = await loadWorkspaceFromDb();
    if (persisted && persisted.tabs.length > 0) {
      const active = getActiveTab(persisted.tabs, persisted.activeTabId);
      set({
        tabs: persisted.tabs,
        activeTabId: active.fileId,
        sqlText: active.sql,
        dialect: active.dialect,
      });
    }
    await get().parseNow(true);
  },

  setSqlText: (sql: string, immediate = false) => {
    const { tabs, activeTabId } = get();
    const updatedTabs = tabs.map((t) => (t.fileId === activeTabId ? { ...t, sql } : t));
    set({ tabs: updatedTabs, sqlText: sql });
    persistDebounced(updatedTabs, activeTabId);

    if (debounceTimer) {
      clearTimeout(debounceTimer);
      debounceTimer = null;
    }

    if (immediate) {
      void get().parseNow(false);
      return;
    }

    debounceTimer = setTimeout(() => {
      void get().parseNow(false);
    }, 350);
  },

  setDialect: (dialect: string) => {
    const { tabs, activeTabId } = get();
    const updatedTabs = tabs.map((t) => (t.fileId === activeTabId ? { ...t, dialect } : t));
    set({ tabs: updatedTabs, dialect });
    persistDebounced(updatedTabs, activeTabId);
    void get().parseNow(true);
  },

  autoDetectDialect: async () => {
    const detected = await detectSqlDialect(get().sqlText);
    get().setDialect(detected);
  },

  parseNow: async (triggerFitView = false) => {
    const { tabs, activeTabId } = get();
    if (activeAbortController) {
      activeAbortController.abort();
    }

    const controller = new AbortController();
    activeAbortController = controller;
    set({ isLoading: true, error: null });

    try {
      const ws = await parseWorkspace(tabs, controller.signal);
      if (controller.signal.aborted) return;

      const activeFileRes = ws.files.find((f) => f.fileId === activeTabId) ?? ws.files[0];
      const doc = activeFileRes?.document ?? null;

      set((state) => {
        const prevObjKey = getPrimaryObjectKey(state.document);
        const nextObjKey = getPrimaryObjectKey(doc);
        const objectChanged = prevObjKey !== nextObjKey;

        const nextJoinBranchId =
          !objectChanged &&
          state.selectedJoinBranchId &&
          doc?.joinGraph?.branches?.some((b) => b.id === state.selectedJoinBranchId)
            ? state.selectedJoinBranchId
            : null;
        const nextJoinTableId =
          !objectChanged &&
          state.selectedJoinTableId &&
          doc?.joinGraph?.tables.some((t) => t.id === state.selectedJoinTableId)
            ? state.selectedJoinTableId
            : null;
        const nextJoinEdge =
          !objectChanged && state.selectedJoinEdge
            ? (doc?.joinGraph?.edges.find((e) => e.id === state.selectedJoinEdge!.id) ?? null)
            : null;
        const nextJoinProjection =
          !objectChanged && state.selectedJoinProjection
            ? (doc?.joinGraph?.projections?.find(
                (p) =>
                  p.viewName === state.selectedJoinProjection!.viewName &&
                  p.branchId === state.selectedJoinProjection!.branchId
              ) ?? null)
            : null;
        const nextHighlightedCol =
          !objectChanged && nextJoinBranchId === state.selectedJoinBranchId
            ? state.highlightedProjectionCol
            : null;

        const shouldAutoLayout = objectChanged || !state.flowLayoutModeManual;
        const nextFlowLayoutMode = shouldAutoLayout ? resolveDefaultFlowLayout(doc) : state.flowLayoutMode;

        return {
          workspaceResult: ws,
          document: doc,
          isLoading: false,
          error: null,
          fitViewSeq: triggerFitView ? state.fitViewSeq + 1 : state.fitViewSeq,
          flowLayoutMode: nextFlowLayoutMode,
          flowLayoutModeManual: objectChanged ? false : state.flowLayoutModeManual,
          selectedNodeId:
            !objectChanged && state.selectedNodeId && doc?.nodes.some((n) => n.id === state.selectedNodeId)
              ? state.selectedNodeId
              : null,
          selectedGroupId:
            !objectChanged && state.selectedGroupId && doc?.groups.some((g) => g.id === state.selectedGroupId)
              ? state.selectedGroupId
              : null,
          selectedJoinBranchId: nextJoinBranchId,
          selectedJoinTableId: nextJoinTableId,
          selectedJoinEdge: nextJoinEdge,
          selectedJoinProjection: nextJoinProjection,
          highlightedProjectionCol: nextHighlightedCol,
          collapsedGroupIds: objectChanged
            ? []
            : state.collapsedGroupIds.filter((gid) => doc?.groups.some((g) => g.id === gid)),
        };
      });
    } catch (err) {
      if ((err as Error).name === 'AbortError') return;
      set({
        isLoading: false,
        error: err instanceof Error ? err.message : 'Failed to parse workspace',
      });
    }
  },

  addTab: (name, dialect, sql) => {
    const { tabs } = get();
    const id = `tab-${Date.now()}`;
    const newTab: WorkspaceFileInput = {
      fileId: id,
      fileName: name ?? `query_${tabs.length + 1}.sql`,
      dialect: dialect ?? get().dialect ?? 'tsql',
      sql: sql ?? '-- Write SQL here\n',
    };
    const nextTabs = [...tabs, newTab];
    set({
      ...CLEAR_SELECTION,
      tabs: nextTabs,
      activeTabId: id,
      sqlText: newTab.sql,
      dialect: newTab.dialect,
      selectedJoinBranchId: null,
      highlightedProjectionCol: null,
      flowLayoutModeManual: false,
      collapsedGroupIds: [],
      expandedLinkIds: [],
    });
    persistDebounced(nextTabs, id);
    void get().parseNow(true);
  },

  closeTab: (fileId) => {
    const { tabs, activeTabId } = get();
    if (tabs.length <= 1) return;
    const idx = tabs.findIndex((t) => t.fileId === fileId);
    const nextTabs = tabs.filter((t) => t.fileId !== fileId);
    const nextActive =
      activeTabId === fileId ? nextTabs[Math.max(0, idx - 1)] : getActiveTab(nextTabs, activeTabId);

    set((state) => ({
      ...CLEAR_SELECTION,
      tabs: nextTabs,
      activeTabId: nextActive.fileId,
      sqlText: nextActive.sql,
      dialect: nextActive.dialect,
      breadcrumbStack: [],
      expandedLinkIds: [],
      selectedJoinBranchId: null,
      highlightedProjectionCol: null,
      flowLayoutModeManual: false,
      fitViewSeq: state.fitViewSeq + 1,
    }));
    persistDebounced(nextTabs, nextActive.fileId);
    void get().parseNow(true);
  },

  renameTab: (fileId, newName) => {
    const clean = newName.trim();
    if (!clean) return;
    const nextTabs = get().tabs.map((t) => (t.fileId === fileId ? { ...t, fileName: clean } : t));
    set({ tabs: nextTabs });
    persistDebounced(nextTabs, get().activeTabId);
  },

  setActiveTab: (fileId, clearBreadcrumbs = true) => {
    const { tabs, workspaceResult } = get();
    const tab = tabs.find((t) => t.fileId === fileId);
    if (!tab) return;

    const doc = workspaceResult?.files.find((f) => f.fileId === fileId)?.document ?? null;
    set((state) => ({
      ...CLEAR_SELECTION,
      activeTabId: fileId,
      sqlText: tab.sql,
      dialect: tab.dialect,
      document: doc,
      selectedJoinBranchId: null,
      highlightedProjectionCol: null,
      flowLayoutMode: resolveDefaultFlowLayout(doc),
      flowLayoutModeManual: false,
      collapsedGroupIds: [],
      expandedLinkIds: [],
      breadcrumbStack: clearBreadcrumbs ? [] : state.breadcrumbStack,
      fitViewSeq: state.fitViewSeq + 1,
    }));

    const firstObj = doc?.objects[0];
    if (firstObj && firstObj.span.startLine > 1) {
      get().requestJumpToLine(firstObj.span.startLine, firstObj.span.startLine);
    }
  },

  importWorkspaceTabs: async (importedTabs) => {
    if (!importedTabs || importedTabs.length === 0) return;
    const first = importedTabs[0];
    set({
      ...CLEAR_SELECTION,
      tabs: importedTabs,
      activeTabId: first.fileId,
      sqlText: first.sql,
      dialect: first.dialect,
      selectedJoinBranchId: null,
      highlightedProjectionCol: null,
      flowLayoutModeManual: false,
      collapsedGroupIds: [],
      expandedLinkIds: [],
      breadcrumbStack: [],
    });
    persistDebounced(importedTabs, first.fileId);
    await get().parseNow(true);
  },

  setViewMode: (mode) =>
    set((state) => ({
      viewMode: mode,
      ...CLEAR_SELECTION,
      selectedJoinBranchId: null,
      highlightedProjectionCol: null,
      fitViewSeq: state.fitViewSeq + 1,
    })),

  toggleExpandLink: (linkId) =>
    set((state) => ({
      expandedLinkIds: state.expandedLinkIds.includes(linkId)
        ? state.expandedLinkIds.filter((id) => id !== linkId)
        : [...state.expandedLinkIds, linkId],
      fitViewSeq: state.fitViewSeq + 1,
    })),

  drillDownToLink: (targetFileId, targetObjectName, sourceNodeId) => {
    const { tabs, activeTabId, document, breadcrumbStack } = get();
    const curTab = tabs.find((t) => t.fileId === activeTabId);
    const rootItem: BreadcrumbItem = {
      fileId: activeTabId,
      fileName: curTab?.fileName ?? 'Parent',
      objectName: document?.objects[0]?.name ?? curTab?.fileName ?? 'Parent',
      nodeId: sourceNodeId,
    };
    const targetItem: BreadcrumbItem = {
      fileId: targetFileId,
      fileName: tabs.find((t) => t.fileId === targetFileId)?.fileName ?? targetObjectName,
      objectName: targetObjectName,
    };

    set({
      breadcrumbStack: [...(breadcrumbStack.length === 0 ? [rootItem] : breadcrumbStack), targetItem],
    });
    get().setActiveTab(targetFileId, false);
  },

  navigateBreadcrumb: (index) => {
    const { breadcrumbStack } = get();
    const target = breadcrumbStack[index];
    if (!target) return;
    const nextStack = index === 0 ? [] : breadcrumbStack.slice(0, index + 1);
    set({ breadcrumbStack: nextStack });
    get().setActiveTab(target.fileId, false);
    if (target.nodeId) {
      setTimeout(() => {
        get().selectNode(target.nodeId!, true);
      }, 60);
    }
  },

  toggleFilter: (key) => {
    set((state) => ({
      filters: {
        ...state.filters,
        [key]: !state.filters[key],
      },
    }));
  },

  toggleIndirectLineage: () => {
    set((state) => ({ showIndirectLineage: !state.showIndirectLineage }));
  },

  toggleFilterJoinSubqueries: () => {
    set((state) => ({ showFilterJoinSubqueries: !state.showFilterJoinSubqueries }));
  },

  setSelectedJoinBranchId: (branchId) => {
    set({
      selectedJoinBranchId: branchId,
      selectedJoinTableId: null,
      selectedJoinEdge: null,
    });
  },

  setHighlightedProjectionCol: (colName) => {
    set({ highlightedProjectionCol: colName });
  },

  toggleSqlEditor: () => {
    set((state) => ({ showSqlEditor: !state.showSqlEditor }));
  },

  setFlowLayoutMode: (mode) => {
    set({ flowLayoutMode: mode, flowLayoutModeManual: true });
  },

  inspectNodeJoins: (nodeId) => {
    const { document } = get();
    const branches = document?.joinGraph?.branches ?? [];
    const matched = branches.find(
      (b) => b.nodeId === nodeId || b.id === `stmt_${nodeId}`
    );
    set((state) => ({
      viewMode: 'joins',
      ...CLEAR_SELECTION,
      selectedJoinBranchId: matched?.id ?? null,
      fitViewSeq: state.fitViewSeq + 1,
    }));
  },

  toggleGroupCollapse: (groupId) => {
    set((state) => {
      const exists = state.collapsedGroupIds.includes(groupId);
      return {
        collapsedGroupIds: exists
          ? state.collapsedGroupIds.filter((id) => id !== groupId)
          : [...state.collapsedGroupIds, groupId],
      };
    });
  },

  collapseAllGroups: () => {
    const doc = get().document;
    if (!doc) return;
    set({ collapsedGroupIds: doc.groups.map((g) => g.id) });
  },

  expandAllGroups: () => {
    set({ collapsedGroupIds: [] });
  },

  selectNode: (nodeId, jumpEditor = false) => {
    const doc = get().document;
    const node = nodeId ? doc?.nodes.find((n) => n.id === nodeId) : undefined;
    set((state) => ({
      ...CLEAR_SELECTION,
      selectedNodeId: nodeId,
      jumpToLineRequest:
        jumpEditor && node ? nextJump(state, node.span.startLine, node.span.endLine) : state.jumpToLineRequest,
    }));
  },

  selectGroup: (groupId, jumpEditor = false) => {
    const doc = get().document;
    const grp = groupId ? doc?.groups.find((g) => g.id === groupId) : undefined;
    set((state) => ({
      ...CLEAR_SELECTION,
      selectedGroupId: groupId,
      jumpToLineRequest:
        jumpEditor && grp ? nextJump(state, grp.span.startLine, grp.span.endLine) : state.jumpToLineRequest,
    }));
  },

  selectLineageTable: (tableId) => {
    set({ ...CLEAR_SELECTION, selectedLineageTableId: tableId });
  },

  selectLineageEdge: (edge) => {
    set((state) => ({
      ...CLEAR_SELECTION,
      selectedLineageEdge: edge,
      jumpToLineRequest:
        edge && edge.lineNumbers.length > 0 ? nextJump(state, edge.lineNumbers[0]) : state.jumpToLineRequest,
    }));
  },

  selectJoinTable: (tableId) => {
    set({
      ...CLEAR_SELECTION,
      selectedJoinTableId: tableId,
      highlightedProjectionCol: null,
    });
  },

  selectJoinEdge: (edge) => {
    set((state) => ({
      ...CLEAR_SELECTION,
      selectedJoinEdge: edge,
      jumpToLineRequest:
        edge && edge.lineNumbers.length > 0 ? nextJump(state, edge.lineNumbers[0]) : state.jumpToLineRequest,
    }));
  },

  selectJoinProjection: (proj) => {
    set({ ...CLEAR_SELECTION, selectedJoinProjection: proj });
  },

  setFocusedEntity: (entity) => set({ focusedEntity: entity }),
  setSyncCursorToDiagram: (enabled) => set({ syncCursorToDiagram: enabled }),
  requestJumpToLine: (line, endLine) =>
    set((state) => ({ jumpToLineRequest: nextJump(state, line, endLine) })),
  requestFitView: () => set((state) => ({ fitViewSeq: state.fitViewSeq + 1 })),
}));
