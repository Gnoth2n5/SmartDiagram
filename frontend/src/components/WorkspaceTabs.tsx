import { useState } from 'react';
import { Plus, Wand2, X } from 'lucide-react';
import { useDiagramStore } from '../store/useDiagramStore';

const DIALECT_OPTIONS = [
  { id: 'tsql', label: 'T-SQL' },
  { id: 'pgsql', label: 'PostgreSQL' },
  { id: 'mysql', label: 'MySQL' },
  { id: 'oracle', label: 'Oracle PL/SQL' },
];

export function WorkspaceTabs() {
  const {
    tabs,
    activeTabId,
    dialect,
    setActiveTab,
    addTab,
    closeTab,
    renameTab,
    setDialect,
    autoDetectDialect,
  } = useDiagramStore();

  const [editingId, setEditingId] = useState<string | null>(null);
  const [draftName, setDraftName] = useState('');

  return (
    <div className="shrink-0 bg-slate-900 border-b border-slate-800 flex flex-col">
      <div className="flex items-center gap-1 px-2 pt-1.5 overflow-x-auto">
        {tabs.map((tab) => {
          const isActive = tab.fileId === activeTabId;
          const isEditing = editingId === tab.fileId;
          return (
            <div
              key={tab.fileId}
              data-testid="workspace-tab"
              data-tab-id={tab.fileId}
              data-active={isActive ? 'true' : 'false'}
              onClick={() => setActiveTab(tab.fileId, true)}
              onDoubleClick={() => {
                setEditingId(tab.fileId);
                setDraftName(tab.fileName);
              }}
              className={[
                'group flex items-center gap-1.5 px-2.5 py-1 rounded-t-md text-[11px] border border-b-0 cursor-pointer shrink-0 max-w-[190px]',
                isActive
                  ? 'bg-slate-950 text-slate-100 border-slate-700 font-semibold'
                  : 'bg-slate-900/70 text-slate-400 border-transparent hover:text-slate-200 hover:bg-slate-800/50',
              ].join(' ')}
            >
              <span className="px-1 py-0.2 rounded text-[9px] uppercase bg-slate-800 text-cyan-300 font-mono shrink-0">
                {tab.dialect}
              </span>
              {isEditing ? (
                <input
                  autoFocus
                  value={draftName}
                  onChange={(e) => setDraftName(e.target.value)}
                  onBlur={() => {
                    renameTab(tab.fileId, draftName);
                    setEditingId(null);
                  }}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      renameTab(tab.fileId, draftName);
                      setEditingId(null);
                    } else if (e.key === 'Escape') {
                      setEditingId(null);
                    }
                  }}
                  className="bg-slate-800 text-slate-100 px-1 rounded outline-none w-24 text-[11px]"
                />
              ) : (
                <span className="truncate" title={tab.fileName}>
                  {tab.fileName}
                </span>
              )}
              {tabs.length > 1 && (
                <button
                  type="button"
                  title="Close tab"
                  onClick={(e) => {
                    e.stopPropagation();
                    closeTab(tab.fileId);
                  }}
                  className="opacity-60 hover:opacity-100 hover:text-rose-400 cursor-pointer shrink-0"
                >
                  <X className="w-3 h-3" />
                </button>
              )}
            </div>
          );
        })}

        <button
          type="button"
          data-testid="btn-add-tab"
          onClick={() => addTab()}
          title="New SQL tab"
          className="p-1 mb-0.5 rounded hover:bg-slate-800 text-slate-400 hover:text-slate-100 cursor-pointer shrink-0"
        >
          <Plus className="w-3.5 h-3.5" />
        </button>
      </div>

      <div className="px-2.5 py-1 bg-slate-950/70 border-t border-slate-800/80 flex items-center justify-between gap-2 text-[11px]">
        <div className="flex items-center gap-1.5">
          <span className="text-slate-400">Dialect:</span>
          <select
            data-testid="dialect-select"
            value={dialect}
            onChange={(e) => setDialect(e.target.value)}
            className="bg-slate-900 border border-slate-700 rounded px-1.5 py-0.5 text-[11px] text-cyan-200 focus:outline-none focus:border-cyan-500"
          >
            {DIALECT_OPTIONS.map((d) => (
              <option key={d.id} value={d.id}>
                {d.label}
              </option>
            ))}
          </select>

          <button
            type="button"
            data-testid="btn-detect-dialect"
            onClick={() => void autoDetectDialect()}
            title="Auto-detect SQL dialect"
            className="flex items-center gap-1 px-1.5 py-0.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 border border-slate-700 cursor-pointer"
          >
            <Wand2 className="w-3 h-3 text-cyan-400" />
            Auto
          </button>
        </div>
      </div>
    </div>
  );
}
