import { create } from 'zustand';
import type {
  FlowGraphDocument,
  LineageEdge,
  WorkspaceFileInput,
  WorkspaceParseResult,
} from '../types/flowGraph';
import {
  detectSqlDialect,
  fetchSampleSql,
  fetchSampleWorkspace,
  parseWorkspace,
} from '../api/parseClient';
import { loadWorkspaceFromDb, saveWorkspaceToDb } from '../storage/workspaceDb';
import { DIALECT_PRESET_SQL } from '../presets/dialectPresets';

export interface NoiseFilters {
  showPrint: boolean;
  showSet: boolean;
  showWaitfor: boolean;
  showDeclare: boolean;
  showCommentedBlocks: boolean;
}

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

const DEFAULT_STARTER_SQL = `CREATE PROCEDURE [dbo].[P_SyncOrders_Demo]
AS
BEGIN
    DECLARE @PendingCount INT = 0;

    -- Check pending staging records
    SELECT @PendingCount = COUNT(*) FROM dbo.Orders_Staging WHERE Status = 0;

    IF @PendingCount > 0
    BEGIN
        INSERT INTO dbo.Orders_History (OrderId, TotalAmount, SyncedAt)
        SELECT OrderId, TotalAmount, GETDATE()
        FROM dbo.Orders_Staging
        WHERE Status = 0;

        UPDATE A
        SET A.Status = 1, A.SyncedAt = GETDATE()
        FROM dbo.Orders_Staging A
        INNER JOIN dbo.Orders_History B ON A.OrderId = B.OrderId
        WHERE A.Status = 0;
    END
    ELSE
    BEGIN
        PRINT 'No pending orders to sync.';
    END
END;`;

const INITIAL_TAB: WorkspaceFileInput = {
  fileId: 'tab-1',
  fileName: 'P_SyncOrders_Demo.sql',
  dialect: 'tsql',
  sql: DEFAULT_STARTER_SQL,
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

interface DiagramState {
  tabs: WorkspaceFileInput[];
  activeTabId: string;
  workspaceResult: WorkspaceParseResult | null;

  // Derived mirrors of the active tab for seamless single-file components
  sqlText: string;
  dialect: string;
  document: FlowGraphDocument | null;

  viewMode: 'execution' | 'lineage';
  expandedLinkIds: string[];
  breadcrumbStack: BreadcrumbItem[];

  isLoading: boolean;
  error: string | null;
  filters: NoiseFilters;
  collapsedGroupIds: string[];
  selectedNodeId: string | null;
  selectedGroupId: string | null;
  selectedLineageTableId: string | null;
  selectedLineageEdge: LineageEdge | null;
  focusedEntity: FocusedEntity | null;
  syncCursorToDiagram: boolean;
  jumpToLineRequest: { line: number; endLine: number; seq: number } | null;
  fitViewSeq: number;

  initWorkspace: () => Promise<void>;
  setSqlText: (sql: string, immediate?: boolean) => void;
  setDialect: (dialect: string) => void;
  autoDetectDialect: () => Promise<void>;
  loadDialectPreset: (dialect: string) => Promise<void>;
  parseNow: (triggerFitView?: boolean) => Promise<void>;
  loadSample: () => Promise<void>;
  loadSampleWorkspace: () => Promise<void>;

  addTab: (name?: string, dialect?: string, sql?: string) => void;
  closeTab: (fileId: string) => void;
  renameTab: (fileId: string, newName: string) => void;
  setActiveTab: (fileId: string, clearBreadcrumbs?: boolean) => void;
  importWorkspaceTabs: (tabs: WorkspaceFileInput[]) => Promise<void>;

  setViewMode: (mode: 'execution' | 'lineage') => void;
  toggleExpandLink: (linkId: string) => void;
  drillDownToLink: (targetFileId: string, targetObjectName: string, sourceNodeId?: string) => void;
  navigateBreadcrumb: (index: number) => void;

  toggleFilter: (key: keyof NoiseFilters) => void;
  toggleGroupCollapse: (groupId: string) => void;
  collapseAllGroups: () => void;
  expandAllGroups: () => void;
  selectNode: (nodeId: string | null, jumpEditor?: boolean) => void;
  selectGroup: (groupId: string | null, jumpEditor?: boolean) => void;
  selectLineageTable: (tableId: string | null) => void;
  selectLineageEdge: (edge: LineageEdge | null) => void;
  setFocusedEntity: (entity: FocusedEntity | null) => void;
  setSyncCursorToDiagram: (enabled: boolean) => void;
  requestJumpToLine: (line: number, endLine?: number) => void;
}

export const useDiagramStore = create<DiagramState>((set, get) => ({
  tabs: [INITIAL_TAB],
  activeTabId: INITIAL_TAB.fileId,
  workspaceResult: null,

  sqlText: INITIAL_TAB.sql,
  dialect: INITIAL_TAB.dialect,
  document: null,

  viewMode: 'execution',
  expandedLinkIds: [],
  breadcrumbStack: [],

  isLoading: false,
  error: null,
  filters: {
    showPrint: false,
    showSet: true,
    showWaitfor: true,
    showDeclare: true,
    showCommentedBlocks: false,
  },
  collapsedGroupIds: [],
  selectedNodeId: null,
  selectedGroupId: null,
  selectedLineageTableId: null,
  selectedLineageEdge: null,
  focusedEntity: null,
  syncCursorToDiagram: true,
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

  loadDialectPreset: async (dialect: string) => {
    const preset = DIALECT_PRESET_SQL[dialect];
    if (!preset) {
      get().setDialect(dialect);
      return;
    }
    const { tabs, activeTabId } = get();
    const updatedTabs = tabs.map((t) =>
      t.fileId === activeTabId ? { ...t, dialect, fileName: preset.fileName, sql: preset.sql } : t
    );
    set({
      tabs: updatedTabs,
      dialect,
      sqlText: preset.sql,
      collapsedGroupIds: [],
      expandedLinkIds: [],
      selectedNodeId: null,
      selectedGroupId: null,
    });
    persistDebounced(updatedTabs, activeTabId);
    await get().parseNow(true);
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

      set((state) => ({
        workspaceResult: ws,
        document: doc,
        isLoading: false,
        error: null,
        fitViewSeq: triggerFitView ? state.fitViewSeq + 1 : state.fitViewSeq,
        selectedNodeId:
          state.selectedNodeId && doc?.nodes.some((n) => n.id === state.selectedNodeId)
            ? state.selectedNodeId
            : null,
        selectedGroupId:
          state.selectedGroupId && doc?.groups.some((g) => g.id === state.selectedGroupId)
            ? state.selectedGroupId
            : null,
        collapsedGroupIds: state.collapsedGroupIds.filter((gid) =>
          doc?.groups.some((g) => g.id === gid)
        ),
      }));
    } catch (err) {
      if ((err as Error).name === 'AbortError') return;
      set({
        isLoading: false,
        error: err instanceof Error ? err.message : 'Failed to parse workspace',
      });
    }
  },

  loadSample: async () => {
    if (debounceTimer) {
      clearTimeout(debounceTimer);
      debounceTimer = null;
    }
    set({ isLoading: true, error: null });
    try {
      const sample = await fetchSampleSql();
      const singleTab: WorkspaceFileInput = {
        fileId: 'tab-1',
        fileName: sample.name,
        dialect: sample.dialect || 'tsql',
        sql: sample.sql,
      };
      set({
        tabs: [singleTab],
        activeTabId: singleTab.fileId,
        sqlText: singleTab.sql,
        dialect: singleTab.dialect,
        collapsedGroupIds: [],
        expandedLinkIds: [],
        breadcrumbStack: [],
        selectedNodeId: null,
        selectedGroupId: null,
        selectedLineageTableId: null,
        selectedLineageEdge: null,
        focusedEntity: null,
      });
      persistDebounced([singleTab], singleTab.fileId);
      await get().parseNow(true);
      const firstObj = get().document?.objects[0];
      if (firstObj && firstObj.span.startLine > 1) {
        get().requestJumpToLine(firstObj.span.startLine, firstObj.span.startLine);
      }
    } catch (err) {
      set({
        isLoading: false,
        error: err instanceof Error ? err.message : 'Failed to load sample SQL',
      });
    }
  },

  loadSampleWorkspace: async () => {
    if (debounceTimer) {
      clearTimeout(debounceTimer);
      debounceTimer = null;
    }
    set({ isLoading: true, error: null });
    try {
      const wsSample = await fetchSampleWorkspace();
      const first = wsSample.files[0];
      set({
        tabs: wsSample.files,
        activeTabId: first.fileId,
        sqlText: first.sql,
        dialect: first.dialect,
        collapsedGroupIds: [],
        expandedLinkIds: [],
        breadcrumbStack: [],
        selectedNodeId: null,
        selectedGroupId: null,
        selectedLineageTableId: null,
        selectedLineageEdge: null,
        focusedEntity: null,
      });
      persistDebounced(wsSample.files, first.fileId);
      await get().parseNow(true);
      const firstObj = get().document?.objects[0];
      if (firstObj && firstObj.span.startLine > 1) {
        get().requestJumpToLine(firstObj.span.startLine, firstObj.span.startLine);
      }
    } catch (err) {
      set({
        isLoading: false,
        error: err instanceof Error ? err.message : 'Failed to load multi-file workspace',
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
      tabs: nextTabs,
      activeTabId: id,
      sqlText: newTab.sql,
      dialect: newTab.dialect,
      selectedNodeId: null,
      selectedGroupId: null,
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
      tabs: nextTabs,
      activeTabId: nextActive.fileId,
      sqlText: nextActive.sql,
      dialect: nextActive.dialect,
      breadcrumbStack: [],
      expandedLinkIds: [],
      selectedNodeId: null,
      selectedGroupId: null,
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
      activeTabId: fileId,
      sqlText: tab.sql,
      dialect: tab.dialect,
      document: doc,
      selectedNodeId: null,
      selectedGroupId: null,
      selectedLineageTableId: null,
      selectedLineageEdge: null,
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
      tabs: importedTabs,
      activeTabId: first.fileId,
      sqlText: first.sql,
      dialect: first.dialect,
      collapsedGroupIds: [],
      expandedLinkIds: [],
      breadcrumbStack: [],
      selectedNodeId: null,
      selectedGroupId: null,
    });
    persistDebounced(importedTabs, first.fileId);
    await get().parseNow(true);
  },

  setViewMode: (mode) =>
    set((state) => ({
      viewMode: mode,
      selectedNodeId: null,
      selectedGroupId: null,
      selectedLineageTableId: null,
      selectedLineageEdge: null,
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
    const curObjName = document?.objects[0]?.name ?? curTab?.fileName ?? 'Parent';

    const nextStack: BreadcrumbItem[] =
      breadcrumbStack.length === 0
        ? [
            {
              fileId: activeTabId,
              fileName: curTab?.fileName ?? 'Parent',
              objectName: curObjName,
              nodeId: sourceNodeId,
            },
            {
              fileId: targetFileId,
              fileName: tabs.find((t) => t.fileId === targetFileId)?.fileName ?? targetObjectName,
              objectName: targetObjectName,
            },
          ]
        : [
            ...breadcrumbStack,
            {
              fileId: targetFileId,
              fileName: tabs.find((t) => t.fileId === targetFileId)?.fileName ?? targetObjectName,
              objectName: targetObjectName,
            },
          ];

    set({ breadcrumbStack: nextStack });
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
      selectedNodeId: nodeId,
      selectedGroupId: null,
      selectedLineageTableId: null,
      selectedLineageEdge: null,
      jumpToLineRequest:
        jumpEditor && node
          ? {
              line: node.span.startLine,
              endLine: node.span.endLine,
              seq: (state.jumpToLineRequest?.seq ?? 0) + 1,
            }
          : state.jumpToLineRequest,
    }));
  },

  selectGroup: (groupId, jumpEditor = false) => {
    const doc = get().document;
    const grp = groupId ? doc?.groups.find((g) => g.id === groupId) : undefined;
    set((state) => ({
      selectedGroupId: groupId,
      selectedNodeId: null,
      selectedLineageTableId: null,
      selectedLineageEdge: null,
      jumpToLineRequest:
        jumpEditor && grp
          ? {
              line: grp.span.startLine,
              endLine: grp.span.endLine,
              seq: (state.jumpToLineRequest?.seq ?? 0) + 1,
            }
          : state.jumpToLineRequest,
    }));
  },

  selectLineageTable: (tableId) => {
    set({
      selectedLineageTableId: tableId,
      selectedLineageEdge: null,
      selectedNodeId: null,
      selectedGroupId: null,
    });
  },

  selectLineageEdge: (edge) => {
    set((state) => ({
      selectedLineageEdge: edge,
      selectedLineageTableId: null,
      selectedNodeId: null,
      selectedGroupId: null,
      jumpToLineRequest:
        edge && edge.lineNumbers.length > 0
          ? {
              line: edge.lineNumbers[0],
              endLine: edge.lineNumbers[0],
              seq: (state.jumpToLineRequest?.seq ?? 0) + 1,
            }
          : state.jumpToLineRequest,
    }));
  },

  setFocusedEntity: (entity) => set({ focusedEntity: entity }),
  setSyncCursorToDiagram: (enabled) => set({ syncCursorToDiagram: enabled }),
  requestJumpToLine: (line, endLine) =>
    set((state) => ({
      jumpToLineRequest: {
        line,
        endLine: endLine ?? line,
        seq: (state.jumpToLineRequest?.seq ?? 0) + 1,
      },
    })),
}));
