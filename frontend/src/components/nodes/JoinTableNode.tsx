import { Handle, Position, type NodeProps } from '@xyflow/react';
import { KeyRound, Table2 } from 'lucide-react';
import type { JoinNodeData } from '../../layout/joinsLayout';

export function JoinTableNode({ data, selected }: NodeProps) {
  const payload = data as JoinNodeData;
  const { table, isFocused, isDimmed } = payload;
  const visibleCols = table.joinColumns.slice(0, 6);
  const extraCount = Math.max(0, table.joinColumns.length - visibleCols.length);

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
        {visibleCols.length === 0 ? (
          <div className="text-[10px] text-slate-500 italic">No key columns</div>
        ) : (
          visibleCols.map((col) => (
            <div key={col} className="flex items-center gap-1.5 text-[11px] font-mono text-slate-300 truncate">
              <KeyRound className="w-2.5 h-2.5 text-amber-400/80 shrink-0" />
              <span className="truncate" title={col}>
                {col}
              </span>
            </div>
          ))
        )}
        {extraCount > 0 && (
          <div className="text-[9px] font-mono text-slate-400 pl-4">+{extraCount} more key(s)</div>
        )}
      </div>

      <Handle type="source" position={Position.Right} className="!w-2 !h-2 !bg-amber-400 !border-slate-900" />
    </div>
  );
}
