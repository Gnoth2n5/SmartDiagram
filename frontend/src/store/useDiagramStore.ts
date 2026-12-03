import { create } from 'zustand';
import type { FlowGraphDocument } from '../types/flowGraph';
import { fetchSampleSql, parseSql } from '../api/parseClient';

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

let activeAbortController: AbortController | null = null;
let debounceTimer: ReturnType<typeof setTimeout> | null = null;

interface DiagramState {
  sqlText: string;
  dialect: string;
  document: FlowGraphDocument | null;
  isLoading: boolean;
  error: string | null;
  filters: NoiseFilters;
  collapsedGroupIds: string[];
  selectedNodeId: string | null;
  selectedGroupId: string | null;
  focusedEntity: FocusedEntity | null;
  syncCursorToDiagram: boolean;
  jumpToLineRequest: { line: number; endLine: number; seq: number } | null;
  fitViewSeq: number;

  setSqlText: (sql: string, immediate?: boolean) => void;
  setDialect: (dialect: string) => void;
  parseNow: (triggerFitView?: boolean) => Promise<void>;
  loadSample: () => Promise<void>;
  toggleFilter: (key: keyof NoiseFilters) => void;
  toggleGroupCollapse: (groupId: string) => void;
  collapseAllGroups: () => void;
  expandAllGroups: () => void;
  selectNode: (nodeId: string | null, jumpEditor?: boolean) => void;
  selectGroup: (groupId: string | null, jumpEditor?: boolean) => void;
  setFocusedEntity: (entity: FocusedEntity | null) => void;
  setSyncCursorToDiagram: (enabled: boolean) => void;
  requestJumpToLine: (line: number, endLine?: number) => void;
}

export const useDiagramStore = create<DiagramState>((set, get) => ({
  sqlText: DEFAULT_STARTER_SQL,
  dialect: 'tsql',
  document: null,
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
  focusedEntity: null,
  syncCursorToDiagram: true,
  jumpToLineRequest: null,
  fitViewSeq: 0,

  setSqlText: (sql: string, immediate = false) => {
    set({ sqlText: sql });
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
    set({ dialect });
    void get().parseNow(true);
  },

  parseNow: async (triggerFitView = false) => {
    const { sqlText, dialect } = get();
    if (activeAbortController) {
      activeAbortController.abort();
    }

    const controller = new AbortController();
    activeAbortController = controller;
    set({ isLoading: true, error: null });

    try {
      const doc = await parseSql(sqlText, dialect, controller.signal);
      if (controller.signal.aborted) {
        return;
      }

      set((state) => ({
        document: doc,
        isLoading: false,
        error: null,
        fitViewSeq: triggerFitView ? state.fitViewSeq + 1 : state.fitViewSeq,
        // Keep selection only if ID still exists
        selectedNodeId:
          state.selectedNodeId && doc.nodes.some((n) => n.id === state.selectedNodeId)
            ? state.selectedNodeId
            : null,
        selectedGroupId:
          state.selectedGroupId && doc.groups.some((g) => g.id === state.selectedGroupId)
            ? state.selectedGroupId
            : null,
        collapsedGroupIds: state.collapsedGroupIds.filter((gid) =>
          doc.groups.some((g) => g.id === gid)
        ),
      }));
    } catch (err) {
      if ((err as Error).name === 'AbortError') {
        return;
      }
      set({
        isLoading: false,
        error: err instanceof Error ? err.message : 'Failed to parse SQL',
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
      set({
        sqlText: sample.sql,
        dialect: sample.dialect || 'tsql',
        collapsedGroupIds: [],
        selectedNodeId: null,
        selectedGroupId: null,
        focusedEntity: null,
      });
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
