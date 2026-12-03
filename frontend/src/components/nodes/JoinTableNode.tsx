import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Eye, KeyRound, Table2 } from 'lucide-react';
import type { JoinNodeData } from '../../layout/joinsLayout';

export function JoinTableNode({ data, selected }: NodeProps) {
  const payload = data as JoinNodeData;
  const { table, isFocused, isDimmed } = payload;
  const visibleKeys = table.joinColumns.slice(0, 5);
  const extraKeys = Math.max(0, table.joinColumns.length - visibleKeys.length);

  const selectedCols = table.selectedColumns ?? [];
  const visibleSelected = selectedCols.slice(0, 4);
  const extraSelected = Math.max(0, selectedCols.length - visibleSelected.length);

  return (
    <div
      data-testid="join-table"
      data-table-name={table.tableName}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg bg-slate-900/95 border border-slate-700 shadow-md flex flex-col overflow-hidden transition-all select-none',
        selected || isFocused ? 'ring-2 ring-amber-400 border-amber-400' : '',
        isDimmed ? 'opacity-20' : '',
      ].join(' ')}
    >
      <Handle type="target" position={Position.Left} className="!w-2 !h-2 !bg-amber-400 !border-slate-900" />

      <div className="px-2.5 py-2 bg-slate-800/80 border-b border-slate-700/80 flex items-center justify-between gap-1.5 min-w-0">
        <div className="flex items-center gap-1.5 min-w-0">
          <Table2 className="w-3.5 h-3.5 text-amber-300 shrink-0" />
          <span className="text-xs font-semibold text-slate-100 truncate" title={table.fullName}>
            {table.tableName}
          </span>
        </div>
        <div className="flex items-center gap-1 shrink-0">
          {table.aliases.slice(0, 2).map((alias) => (
            <span
              key={alias}
              className="px-1.5 py-0.2 rounded bg-amber-500/15 text-amber-200 border border-amber-500/30 text-[9px] font-mono font-semibold"
            >
              {alias}
            </span>
          ))}
          {table.schema && (
            <span className="text-[9px] text-slate-400 truncate max-w-[60px]" title={table.schema}>
              {table.schema}
            </span>
          )}
        </div>
      </div>

      <div className="px-2.5 py-1.5 flex-1 flex flex-col justify-center gap-0.5">
        {visibleKeys.length === 0 ? (
          <div className="text-[10px] text-slate-500 italic">No key columns</div>
        ) : (
          visibleKeys.map((col) => (
            <div key={col} className="flex items-center gap-1.5 text-[11px] font-mono text-slate-300 truncate">
              <KeyRound className="w-2.5 h-2.5 text-amber-400/80 shrink-0" />
              <span className="truncate" title={col}>
                {col}
              </span>
            </div>
          ))
        )}
        {extraKeys > 0 && (
          <div className="text-[9px] font-mono text-slate-400 pl-4">+{extraKeys} more key(s)</div>
        )}

        {visibleSelected.length > 0 && (
          <div className="mt-1 pt-1 border-t border-slate-800/90 space-y-0.5">
            {visibleSelected.map((col) => (
              <div key={col} className="flex items-center gap-1.5 text-[10px] font-mono text-cyan-300/90 truncate">
                <Eye className="w-2.5 h-2.5 text-cyan-400/80 shrink-0" />
                <span className="truncate" title={`Selected: ${col}`}>
                  {col}
                </span>
              </div>
            ))}
            {extraSelected > 0 && (
              <div className="text-[9px] font-mono text-cyan-400/70 pl-4">+{extraSelected} more selected</div>
            )}
          </div>
        )}
      </div>

      <Handle type="source" position={Position.Right} className="!w-2 !h-2 !bg-amber-400 !border-slate-900" />
      <Handle id="bottom-src" type="source" position={Position.Bottom} className="!w-1.5 !h-1.5 !opacity-0 !pointer-events-none" />
      <Handle id="bottom-tgt" type="target" position={Position.Bottom} className="!w-1.5 !h-1.5 !opacity-0 !pointer-events-none" />
    </div>
  );
}
