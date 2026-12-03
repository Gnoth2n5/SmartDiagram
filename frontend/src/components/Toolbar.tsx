import { useMemo } from 'react';
import {
  ChevronsDownUp,
  ChevronsUpDown,
  Filter,
  GitFork,
  Link2,
  Loader2,
  Network,
  Play,
  Sparkles,
  X,
} from 'lucide-react';
import { useDiagramStore, type NoiseFilters } from '../store/useDiagramStore';
import { ExportMenu } from './ExportMenu';

interface FilterOption {
  key: keyof NoiseFilters;
  label: string;
  testId: string;
  countKind: string;
}

const FILTER_OPTIONS: FilterOption[] = [
  { key: 'showPrint', label: 'PRINT', testId: 'filter-print', countKind: 'print' },
  { key: 'showSet', label: 'SET', testId: 'filter-set', countKind: 'set' },
  { key: 'showWaitfor', label: 'WAITFOR', testId: 'filter-waitfor', countKind: 'waitfor' },
  { key: 'showDeclare', label: 'DECLARE', testId: 'filter-declare', countKind: 'declare' },
  { key: 'showCommentedBlocks', label: 'Commented', testId: 'filter-commented', countKind: 'commentedBlock' },
];

export function Toolbar({ onFitView }: { onFitView: () => void }) {
  const {
    dialect,
    document,
    viewMode,
    isLoading,
    filters,
    focusedEntity,
    setViewMode,
    parseNow,
    toggleFilter,
    collapseAllGroups,
    expandAllGroups,
    setFocusedEntity,
  } = useDiagramStore();

  const kindCounts = useMemo(() => {
    const counts: Record<string, number> = {};
    if (!document) return counts;
    for (const n of document.nodes) {
      counts[n.kind] = (counts[n.kind] ?? 0) + 1;
    }
    return counts;
  }, [document]);

  const { servers, tables } = useMemo(() => {
    if (!document) return { servers: [] as string[], tables: [] as string[] };
    const srvSet = new Set<string>();
    const tblSet = new Set<string>();
    for (const t of document.tables) {
      const qual = t.server ?? t.database;
      if (qual) srvSet.add(qual);
      if (t.tableName) tblSet.add(t.tableName);
    }
    return {
      servers: Array.from(srvSet).sort((a, b) => a.localeCompare(b)),
      tables: Array.from(tblSet).sort((a, b) => a.localeCompare(b)),
    };
  }, [document]);

  const focusValue = focusedEntity ? `${focusedEntity.type}:${focusedEntity.value}` : '';

  return (
    <header className="h-12 shrink-0 bg-slate-900 border-b border-slate-800 px-2.5 flex items-center justify-between gap-2 overflow-x-auto">
      <div className="flex items-center gap-2 shrink-0">
        <div className="flex items-center gap-1.5 pr-2 border-r border-slate-800">
          <div className="w-6 h-6 rounded-md bg-gradient-to-br from-cyan-500 to-blue-600 flex items-center justify-center shadow-sm">
            <Sparkles className="w-3.5 h-3.5 text-white" />
          </div>
          <div className="leading-tight">
            <div className="text-xs font-bold tracking-tight text-slate-100">SmartDiagram</div>
            <div className="text-[9px] text-slate-400">SQL Flow</div>
          </div>
        </div>

        <span className="px-1.5 py-0.5 text-[10px] font-semibold rounded bg-slate-800 text-cyan-300 border border-slate-700 uppercase">
          {dialect}
        </span>

        <div className="flex items-center rounded-md bg-slate-950 border border-slate-700 p-0.5">
          <button
            type="button"
            data-testid="view-execution"
            onClick={() => setViewMode('execution')}
            className={[
              'flex items-center gap-1 px-2 py-0.5 rounded text-[11px] font-medium cursor-pointer transition-colors',
              viewMode === 'execution'
                ? 'bg-cyan-600/30 text-cyan-200 border border-cyan-500/40'
                : 'text-slate-400 hover:text-slate-200',
            ].join(' ')}
          >
            <GitFork className="w-3 h-3" />
            Flow
          </button>
          <button
            type="button"
            data-testid="view-lineage"
            onClick={() => setViewMode('lineage')}
            className={[
              'flex items-center gap-1 px-2 py-0.5 rounded text-[11px] font-medium cursor-pointer transition-colors',
              viewMode === 'lineage'
                ? 'bg-indigo-600/30 text-indigo-200 border border-indigo-500/40'
                : 'text-slate-400 hover:text-slate-200',
            ].join(' ')}
          >
            <Network className="w-3 h-3" />
            Lineage
          </button>
          <button
            type="button"
            data-testid="view-joins"
            onClick={() => setViewMode('joins')}
            className={[
              'flex items-center gap-1 px-2 py-0.5 rounded text-[11px] font-medium cursor-pointer transition-colors',
              viewMode === 'joins'
                ? 'bg-amber-600/30 text-amber-200 border border-amber-500/40'
                : 'text-slate-400 hover:text-slate-200',
            ].join(' ')}
          >
            <Link2 className="w-3 h-3" />
            Joins
            {(document?.joinGraph?.edges.length ?? 0) > 0 && (
              <span className="text-[10px] font-mono opacity-80">
                ({document!.joinGraph!.edges.length})
              </span>
            )}
          </button>
        </div>

        <button
          type="button"
          data-testid="btn-parse-now"
          onClick={() => void parseNow(true)}
          disabled={isLoading}
          title="Re-parse SQL (Ctrl+Enter)"
          className="flex items-center gap-1 px-2 py-1 rounded-md text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 transition-colors cursor-pointer disabled:opacity-50"
        >
          {isLoading ? (
            <Loader2 className="w-3.5 h-3.5 animate-spin text-cyan-400" />
          ) : (
            <Play className="w-3.5 h-3.5 text-emerald-400" />
          )}
          Run
        </button>
      </div>

      <div className="flex items-center gap-1 shrink-0">
        <span className="flex items-center gap-1 text-[11px] text-slate-400 mr-0.5">
          <Filter className="w-3 h-3" />
        </span>
        {FILTER_OPTIONS.map((opt) => {
          const active = filters[opt.key];
          const count = kindCounts[opt.countKind] ?? 0;
          return (
            <button
              key={opt.key}
              type="button"
              data-testid={opt.testId}
              aria-pressed={active}
              onClick={() => toggleFilter(opt.key)}
              className={[
                'px-1.5 py-1 rounded text-[11px] font-medium border transition-colors cursor-pointer flex items-center gap-1',
                active
                  ? 'bg-slate-700/80 text-slate-100 border-slate-500'
                  : 'bg-slate-950/70 text-slate-500 border-slate-800 hover:text-slate-300',
              ].join(' ')}
            >
              <span>{opt.label}</span>
              <span className="text-[10px] font-mono opacity-80">({count})</span>
            </button>
          );
        })}
      </div>

      <div className="flex items-center gap-1.5 shrink-0">
        <button
          type="button"
          data-testid="btn-collapse-all"
          onClick={collapseAllGroups}
          title="Collapse all IF / WHILE / TRY blocks"
          className="flex items-center gap-1 px-2 py-1 rounded text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-300 border border-slate-700 cursor-pointer"
        >
          <ChevronsDownUp className="w-3.5 h-3.5" />
          Collapse
        </button>
        <button
          type="button"
          data-testid="btn-expand-all"
          onClick={expandAllGroups}
          title="Expand all blocks"
          className="flex items-center gap-1 px-2 py-1 rounded text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-300 border border-slate-700 cursor-pointer"
        >
          <ChevronsUpDown className="w-3.5 h-3.5" />
          Expand
        </button>

        <div className="flex items-center gap-1 ml-1">
          <select
            data-testid="focus-select"
            value={focusValue}
            onChange={(e) => {
              const v = e.target.value;
              if (!v) {
                setFocusedEntity(null);
                return;
              }
              const idx = v.indexOf(':');
              const type = v.slice(0, idx) as 'table' | 'server';
              const value = v.slice(idx + 1);
              setFocusedEntity({ type, value });
            }}
            className="bg-slate-950 border border-slate-700 rounded px-1.5 py-1 text-[11px] text-slate-200 max-w-[165px] focus:outline-none focus:border-cyan-500"
          >
            <option value="">Focus: All Tables & Servers</option>
            {servers.length > 0 && (
              <optgroup label="Linked Servers / External DBs">
                {servers.map((srv) => (
                  <option key={`srv:${srv}`} value={`server:${srv}`}>
                    Server: {srv}
                  </option>
                ))}
              </optgroup>
            )}
            {tables.length > 0 && (
              <optgroup label="Tables">
                {tables.map((tbl) => (
                  <option key={`tbl:${tbl}`} value={`table:${tbl}`}>
                    Table: {tbl}
                  </option>
                ))}
              </optgroup>
            )}
          </select>
          {focusedEntity && (
            <button
              type="button"
              data-testid="btn-clear-focus"
              onClick={() => setFocusedEntity(null)}
              title="Clear focus filter"
              className="p-1 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 border border-slate-700 cursor-pointer"
            >
              <X className="w-3.5 h-3.5" />
            </button>
          )}
        </div>

        <button
          type="button"
          data-testid="btn-fit-view"
          onClick={onFitView}
          className="px-2 py-1 rounded text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-300 border border-slate-700 cursor-pointer"
        >
          Fit
        </button>

        <ExportMenu />

        {document && (
          <div
            data-testid="metrics-pill"
            className="hidden xl:flex items-center gap-1.5 px-2.5 py-1 rounded bg-slate-950 border border-slate-800 text-[11px] font-mono text-slate-400"
          >
            <span>{document.metrics.nodeCount} nodes</span>
            <span>·</span>
            <span>{document.metrics.tableCount} tables</span>
            <span>·</span>
            <span className="text-emerald-400">{document.metrics.parseTimeMs}ms</span>
          </div>
        )}
      </div>
    </header>
  );
}
