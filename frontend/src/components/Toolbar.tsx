import { useEffect, useMemo, useRef, useState } from 'react';
import {
  Check,
  ChevronDown,
  ChevronsDownUp,
  ChevronsUpDown,
  Filter,
  GitFork,
  Link2,
  Loader2,
  Maximize2,
  Network,
  PanelLeftClose,
  PanelLeftOpen,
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
    document,
    viewMode,
    isLoading,
    filters,
    focusedEntity,
    showSqlEditor,
    setViewMode,
    parseNow,
    toggleFilter,
    collapseAllGroups,
    expandAllGroups,
    setFocusedEntity,
    toggleSqlEditor,
  } = useDiagramStore();

  const [filtersOpen, setFiltersOpen] = useState(false);
  const filtersMenuRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    if (!filtersOpen) return;
    const handleMouseDown = (e: MouseEvent) => {
      if (filtersMenuRef.current && !filtersMenuRef.current.contains(e.target as Node)) {
        setFiltersOpen(false);
      }
    };
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setFiltersOpen(false);
    };
    window.addEventListener('mousedown', handleMouseDown);
    window.addEventListener('keydown', handleKeyDown);
    return () => {
      window.removeEventListener('mousedown', handleMouseDown);
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [filtersOpen]);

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

  const activeFilterCount = FILTER_OPTIONS.filter((o) => filters[o.key]).length;
  const totalNoiseCount = FILTER_OPTIONS.reduce((sum, o) => sum + (kindCounts[o.countKind] ?? 0), 0);
  const focusValue = focusedEntity ? `${focusedEntity.type}:${focusedEntity.value}` : '';

  return (
    <header className="relative z-30 h-12 shrink-0 bg-slate-900 border-b border-slate-800 px-3 flex items-center justify-between gap-3 overflow-visible">
      <div className="flex items-center gap-2.5 shrink-0">
        <div className="flex items-center gap-1.5 pr-2.5 border-r border-slate-800">
          <div className="w-6 h-6 rounded-md bg-gradient-to-br from-cyan-500 to-blue-600 flex items-center justify-center shadow-sm">
            <Sparkles className="w-3.5 h-3.5 text-white" />
          </div>
          <div className="leading-tight">
            <div className="text-xs font-bold tracking-tight text-slate-100">SmartDiagram</div>
            <div className="text-[9px] text-slate-400">SQL Flow</div>
          </div>
        </div>

        <button
          type="button"
          data-testid="btn-toggle-editor"
          onClick={toggleSqlEditor}
          title={showSqlEditor ? 'Hide SQL Editor (Ctrl+B)' : 'Show SQL Editor (Ctrl+B)'}
          aria-label={showSqlEditor ? 'Hide SQL Editor' : 'Show SQL Editor'}
          aria-pressed={showSqlEditor}
          className={`flex items-center gap-1 px-2 py-1 rounded-md text-[11px] font-medium border transition-colors ${
            showSqlEditor
              ? 'bg-slate-800/80 hover:bg-slate-700 text-slate-200 border-slate-700'
              : 'bg-cyan-500/20 hover:bg-cyan-500/30 text-cyan-200 border-cyan-500/50'
          }`}
        >
          {showSqlEditor ? (
            <PanelLeftClose className="w-3.5 h-3.5 text-slate-300" />
          ) : (
            <PanelLeftOpen className="w-3.5 h-3.5 text-cyan-300" />
          )}
          <span>{showSqlEditor ? 'SQL' : 'Show SQL'}</span>
        </button>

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
          className="flex items-center gap-1 px-2.5 py-1 rounded-md text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 transition-colors cursor-pointer disabled:opacity-50"
        >
          {isLoading ? (
            <Loader2 className="w-3.5 h-3.5 animate-spin text-cyan-400" />
          ) : (
            <Play className="w-3.5 h-3.5 text-emerald-400" />
          )}
          Run
        </button>
      </div>

      <div className="flex items-center gap-2 shrink-0">
        {viewMode === 'execution' && (
          <>
            <div className="flex items-center gap-1">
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
                className="bg-slate-950 border border-slate-700 rounded px-2 py-1 text-[11px] text-slate-200 max-w-[165px] focus:outline-none focus:border-cyan-500"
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

            <div ref={filtersMenuRef} className="relative">
              <button
                type="button"
                data-testid="btn-filters-menu"
                aria-expanded={filtersOpen}
                title={`Statement filters & block controls (${totalNoiseCount} noise statements)`}
                onClick={() => setFiltersOpen((v) => !v)}
                className={[
                  'flex items-center gap-1.5 px-2.5 py-1 rounded text-[11px] font-medium border transition-colors cursor-pointer',
                  filtersOpen
                    ? 'bg-slate-700 text-slate-100 border-cyan-500/60'
                    : 'bg-slate-800 hover:bg-slate-700 text-slate-200 border-slate-700',
                ].join(' ')}
              >
                <Filter className="w-3.5 h-3.5 text-cyan-400" />
                <span>Filters</span>
                <span className="px-1 py-0.2 rounded bg-slate-950/80 text-[10px] font-mono text-cyan-300">
                  {activeFilterCount}/{FILTER_OPTIONS.length}
                </span>
                <ChevronDown className="w-3 h-3 text-slate-400" />
              </button>

              {filtersOpen && (
                <div
                  data-testid="filters-dropdown"
                  className="absolute right-0 mt-1.5 w-60 rounded-lg bg-slate-900 border border-slate-700 shadow-xl py-2 z-50 text-xs"
                >
                  <div className="text-[10px] font-semibold uppercase tracking-wider text-slate-400 px-3 pb-1.5">
                    Show Statements
                  </div>

                  <div className="flex flex-col">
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
                          className="w-full px-3 py-1.5 text-left hover:bg-slate-800/80 flex items-center justify-between gap-2 cursor-pointer transition-colors"
                        >
                          <span className="flex items-center gap-2 text-slate-200">
                            <span
                              className={[
                                'w-3.5 h-3.5 rounded border flex items-center justify-center transition-colors',
                                active
                                  ? 'bg-cyan-500/20 border-cyan-400 text-cyan-300'
                                  : 'bg-slate-950 border-slate-700 text-transparent',
                              ].join(' ')}
                            >
                              <Check className="w-2.5 h-2.5" />
                            </span>
                            <span className={active ? 'text-slate-100 font-medium' : 'text-slate-400'}>
                              {opt.label}
                            </span>
                          </span>
                          <span
                            className={[
                              'px-1.5 py-0.5 rounded text-[10px] font-mono',
                              count > 0
                                ? 'bg-slate-800 text-slate-200'
                                : 'bg-slate-950/60 text-slate-500',
                            ].join(' ')}
                          >
                            {count}
                          </span>
                        </button>
                      );
                    })}
                  </div>

                  <div className="my-2 border-t border-slate-800" />

                  <div className="text-[10px] font-semibold uppercase tracking-wider text-slate-400 px-3 pb-1.5">
                    Blocks
                  </div>
                  <div className="px-3 grid grid-cols-2 gap-1.5">
                    <button
                      type="button"
                      data-testid="btn-collapse-all"
                      onClick={() => {
                        collapseAllGroups();
                        setFiltersOpen(false);
                      }}
                      title="Collapse all IF / WHILE / TRY blocks"
                      className="flex items-center justify-center gap-1 px-2 py-1.5 rounded text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 cursor-pointer"
                    >
                      <ChevronsDownUp className="w-3.5 h-3.5" />
                      Collapse
                    </button>
                    <button
                      type="button"
                      data-testid="btn-expand-all"
                      onClick={() => {
                        expandAllGroups();
                        setFiltersOpen(false);
                      }}
                      title="Expand all blocks"
                      className="flex items-center justify-center gap-1 px-2 py-1.5 rounded text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 cursor-pointer"
                    >
                      <ChevronsUpDown className="w-3.5 h-3.5" />
                      Expand
                    </button>
                  </div>
                </div>
              )}
            </div>

            <div className="h-5 w-px bg-slate-800" />
          </>
        )}

        <button
          type="button"
          data-testid="btn-fit-view"
          onClick={onFitView}
          className="flex items-center gap-1 px-2.5 py-1 rounded text-[11px] font-medium bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 cursor-pointer"
        >
          <Maximize2 className="w-3 h-3 text-slate-400" />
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
