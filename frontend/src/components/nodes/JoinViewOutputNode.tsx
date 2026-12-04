import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Eye, Sparkles } from 'lucide-react';
import type { JoinViewOutputNodeData } from '../../layout/joinsLayout';

export function JoinViewOutputNode({ data }: NodeProps) {
  const payload = data as JoinViewOutputNodeData;
  const { projection, highlightedCol, isDimmed, onOpenInspector, onSelectColumn } = payload;

  const visibleCols = projection.columns.slice(0, 12);
  const extraCount = Math.max(0, projection.columns.length - visibleCols.length);

  return (
    <div
      data-testid="join-view-output"
      data-dimmed={isDimmed ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg bg-slate-900/95 border border-cyan-500/50 shadow-lg flex flex-col overflow-hidden transition-all select-none',
        isDimmed ? 'opacity-25' : '',
      ].join(' ')}
    >
      <Handle type="target" position={Position.Left} className="!w-2.5 !h-2.5 !bg-cyan-400 !border-slate-900" />

      <button
        type="button"
        onClick={(e) => {
          e.stopPropagation();
          onOpenInspector?.(projection);
        }}
        title="Open full View SELECT Output Inspector"
        className="w-full px-3 py-2 bg-cyan-950/60 hover:bg-cyan-950/85 border-b border-cyan-500/30 flex items-center justify-between gap-2 text-left cursor-pointer"
      >
        <div className="flex items-center gap-1.5 min-w-0">
          <Eye className="w-3.5 h-3.5 text-cyan-300 shrink-0" />
          <span className="text-xs font-bold text-cyan-100 truncate">{projection.viewName}</span>
        </div>
        <span className="px-1.5 py-0.5 rounded bg-cyan-500/20 text-cyan-200 border border-cyan-400/40 text-[9px] font-bold shrink-0">
          VIEW · {projection.columns.length} cols
        </span>
      </button>

      <div className="flex-1 px-2 py-1.5 space-y-0.5 overflow-hidden">
        {visibleCols.map((col, idx) => {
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
                'w-full px-1.5 py-0.5 rounded flex items-center justify-between gap-2 text-[10px] font-mono text-left cursor-pointer transition-colors',
                isHighlighted
                  ? 'bg-cyan-500/25 text-cyan-100 ring-1 ring-cyan-400/60'
                  : 'hover:bg-slate-800/80 text-slate-200',
              ].join(' ')}
            >
              <span className="truncate font-semibold flex items-center gap-1">
                {col.isComputed && (
                  <Sparkles className="w-2.5 h-2.5 text-amber-300 shrink-0" />
                )}
                <span className="truncate">{col.outputName}</span>
              </span>
              <span className="text-[9px] text-cyan-300/80 truncate max-w-[135px] shrink-0">
                ← {sourceHint}
              </span>
            </button>
          );
        })}
      </div>

      {extraCount > 0 && (
        <button
          type="button"
          onClick={(e) => {
            e.stopPropagation();
            onOpenInspector?.(projection);
          }}
          className="px-3 py-1 bg-slate-950/80 hover:bg-slate-900 border-t border-slate-800 text-[10px] font-medium text-cyan-300 text-center cursor-pointer"
        >
          +{extraCount} more columns — view all in Inspector
        </button>
      )}
    </div>
  );
}
