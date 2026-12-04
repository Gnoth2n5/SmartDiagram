import { Handle, Position, type NodeProps } from '@xyflow/react';
import { ArrowRightFromLine, Database, Eye, Layers, PencilLine, Sparkles, Trash2 } from 'lucide-react';
import { PROJ_MAX_VISIBLE_COLS, type JoinViewOutputNodeData } from '../../layout/joinsLayout';

function getOpTheme(opKind?: string | null) {
  switch (opKind) {
    case 'insert':
      return {
        border: 'border-emerald-500/60',
        headerBg: 'bg-emerald-950/60 hover:bg-emerald-950/85 border-emerald-500/35',
        titleText: 'text-emerald-100',
        badge: 'bg-emerald-500/20 text-emerald-200 border-emerald-400/40',
        hintText: 'text-emerald-300/80',
        activeRow: 'bg-emerald-500/25 text-emerald-100 ring-1 ring-emerald-400/60',
        handle: '!bg-emerald-400',
        label: 'INSERT',
        Icon: ArrowRightFromLine,
        iconCls: 'text-emerald-300',
      };
    case 'update':
      return {
        border: 'border-sky-500/60',
        headerBg: 'bg-sky-950/60 hover:bg-sky-950/85 border-sky-500/35',
        titleText: 'text-sky-100',
        badge: 'bg-sky-500/20 text-sky-200 border-sky-400/40',
        hintText: 'text-sky-300/80',
        activeRow: 'bg-sky-500/25 text-sky-100 ring-1 ring-sky-400/60',
        handle: '!bg-sky-400',
        label: 'UPDATE SET',
        Icon: PencilLine,
        iconCls: 'text-sky-300',
      };
    case 'delete':
      return {
        border: 'border-rose-500/60',
        headerBg: 'bg-rose-950/60 hover:bg-rose-950/85 border-rose-500/35',
        titleText: 'text-rose-100',
        badge: 'bg-rose-500/20 text-rose-200 border-rose-400/40',
        hintText: 'text-rose-300/80',
        activeRow: 'bg-rose-500/25 text-rose-100 ring-1 ring-rose-400/60',
        handle: '!bg-rose-400',
        label: 'DELETE TARGET',
        Icon: Trash2,
        iconCls: 'text-rose-300',
      };
    case 'merge':
      return {
        border: 'border-teal-500/60',
        headerBg: 'bg-teal-950/60 hover:bg-teal-950/85 border-teal-500/35',
        titleText: 'text-teal-100',
        badge: 'bg-teal-500/20 text-teal-200 border-teal-400/40',
        hintText: 'text-teal-300/80',
        activeRow: 'bg-teal-500/25 text-teal-100 ring-1 ring-teal-400/60',
        handle: '!bg-teal-400',
        label: 'MERGE',
        Icon: Database,
        iconCls: 'text-teal-300',
      };
    case 'cte':
      return {
        border: 'border-violet-500/55',
        headerBg: 'bg-violet-950/60 hover:bg-violet-950/85 border-violet-500/35',
        titleText: 'text-violet-100',
        badge: 'bg-violet-500/20 text-violet-200 border-violet-400/40',
        hintText: 'text-violet-300/80',
        activeRow: 'bg-violet-500/25 text-violet-100 ring-1 ring-violet-400/60',
        handle: '!bg-violet-400',
        label: 'CTE OUTPUT',
        Icon: Layers,
        iconCls: 'text-violet-300',
      };
    default:
      return {
        border: 'border-cyan-500/50',
        headerBg: 'bg-cyan-950/60 hover:bg-cyan-950/85 border-cyan-500/30',
        titleText: 'text-cyan-100',
        badge: 'bg-cyan-500/20 text-cyan-200 border-cyan-400/40',
        hintText: 'text-cyan-300/80',
        activeRow: 'bg-cyan-500/25 text-cyan-100 ring-1 ring-cyan-400/60',
        handle: '!bg-cyan-400',
        label: opKind === 'select' ? 'SELECT' : 'VIEW',
        Icon: Eye,
        iconCls: 'text-cyan-300',
      };
  }
}

export function JoinViewOutputNode({ data }: NodeProps) {
  const payload = data as JoinViewOutputNodeData;
  const { projection, highlightedCol, isDimmed, inputPorts = [], onOpenInspector, onSelectColumn } = payload;
  const opKind = projection.operationKind ?? 'view';
  const theme = getOpTheme(opKind);
  const Icon = theme.Icon;

  const visibleCols = projection.columns.slice(0, PROJ_MAX_VISIBLE_COLS);
  const extraCount = Math.max(0, projection.columns.length - visibleCols.length);

  return (
    <div
      data-testid="join-view-output"
      data-operation-kind={opKind}
      data-dimmed={isDimmed ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg bg-slate-900/95 border shadow-lg flex flex-col overflow-hidden transition-all select-none relative',
        theme.border,
        isDimmed ? 'opacity-25' : '',
      ].join(' ')}
    >
      {inputPorts.length > 0 ? (
        inputPorts.map((port) => (
          <Handle
            key={port.id}
            id={port.id}
            type="target"
            position={Position.Left}
            style={{ top: port.y }}
            className={`!w-2 !h-2 !border-slate-900 ${theme.handle}`}
          />
        ))
      ) : (
        <Handle
          id="proj-in-0"
          type="target"
          position={Position.Left}
          className={`!w-2.5 !h-2.5 !border-slate-900 ${theme.handle}`}
        />
      )}

      <button
        type="button"
        onClick={(e) => {
          e.stopPropagation();
          onOpenInspector?.(projection);
        }}
        title="Open full Output / Target Columns Inspector"
        className={`h-[36px] shrink-0 w-full px-3 border-b flex items-center justify-between gap-2 text-left cursor-pointer ${theme.headerBg}`}
      >
        <div className="flex items-center gap-1.5 min-w-0">
          <Icon className={`w-3.5 h-3.5 shrink-0 ${theme.iconCls}`} />
          <span className={`text-xs font-bold truncate ${theme.titleText}`}>{projection.viewName}</span>
        </div>
        <span className={`px-1.5 py-0.5 rounded border text-[9px] font-bold shrink-0 ${theme.badge}`}>
          {projection.columns.length > 0 ? `${theme.label} · ${projection.columns.length} cols` : theme.label}
        </span>
      </button>

      <div className="flex-1 px-2 pt-[6px] pb-[6px] flex flex-col overflow-hidden">
        {visibleCols.length === 0 ? (
          <div className="h-[22px] shrink-0 flex items-center px-2 text-[10px] text-slate-400 italic">
            Target modified via joined rows
          </div>
        ) : (
          visibleCols.map((col, idx) => {
            const isHighlighted =
              highlightedCol !== null &&
              col.outputName.toLowerCase() === highlightedCol.toLowerCase();
            const sourceHint = col.sourceTable
              ? col.sourceColumn
                ? `${col.sourceTable}.${col.sourceColumn}`
                : col.sourceTable
              : 'expr';

            return (
              <button
                key={`${col.outputName}-${idx}`}
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  onSelectColumn?.(projection, col);
                }}
                title={`${col.outputName} ← ${col.expression}`}
                className={[
                  'h-[22px] shrink-0 w-full px-1.5 rounded flex items-center justify-between gap-2 text-[10px] font-mono text-left cursor-pointer transition-colors',
                  isHighlighted
                    ? theme.activeRow
                    : 'hover:bg-slate-800/80 text-slate-200',
                ].join(' ')}
              >
                <span className="truncate font-semibold flex items-center gap-1">
                  {col.isComputed && (
                    <Sparkles className="w-2.5 h-2.5 text-amber-300 shrink-0" />
                  )}
                  <span className="truncate">{col.outputName}</span>
                </span>
                <span className={`text-[9px] truncate max-w-[135px] shrink-0 ${theme.hintText}`}>
                  ← {sourceHint}
                </span>
              </button>
            );
          })
        )}
      </div>

      {extraCount > 0 && (
        <button
          type="button"
          onClick={(e) => {
            e.stopPropagation();
            onOpenInspector?.(projection);
          }}
          className={`h-[26px] shrink-0 px-3 bg-slate-950/80 hover:bg-slate-900 border-t border-slate-800 text-[10px] font-medium flex items-center justify-center cursor-pointer ${theme.hintText}`}
        >
          +{extraCount} more columns — view all in Inspector
        </button>
      )}
    </div>
  );
}
