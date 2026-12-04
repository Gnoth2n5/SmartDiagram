import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Eye, Layers, Table2 } from 'lucide-react';
import type { TableOperation } from '../../types/flowGraph';
import type { LineageNodeData } from '../../layout/lineageLayout';

const OP_BADGES: Record<TableOperation, { label: string; cls: string }> = {
  read: { label: 'R', cls: 'bg-slate-700/80 text-slate-200 border-slate-500/50' },
  insert: { label: 'I', cls: 'bg-emerald-500/20 text-emerald-300 border-emerald-500/40' },
  update: { label: 'U', cls: 'bg-sky-500/20 text-sky-300 border-sky-500/40' },
  delete: { label: 'D', cls: 'bg-rose-500/20 text-rose-300 border-rose-500/40' },
  merge: { label: 'M', cls: 'bg-teal-500/20 text-teal-300 border-teal-500/40' },
};

export function LineageTableNode({ data, selected }: NodeProps) {
  const payload = data as Extract<LineageNodeData, { itemType: 'lineageTable' }>;
  const { table, isFocused, isDimmed } = payload;

  return (
    <div
      data-testid="lineage-table"
      data-table-name={table.tableName}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg bg-slate-900/95 border px-3 py-2 shadow-md flex flex-col justify-between transition-all select-none',
        table.isView ? 'border-cyan-500/50' : table.isCte ? 'border-violet-500/50' : 'border-slate-700',
        selected || isFocused ? 'ring-2 ring-cyan-400 border-cyan-400' : '',
        isDimmed ? 'opacity-20' : '',
      ].join(' ')}
    >
      <Handle type="target" position={Position.Left} className="!w-2 !h-2 !bg-slate-400 !border-slate-900" />

      <div className="flex items-center justify-between gap-2 min-w-0">
        <div className="flex items-center gap-1.5 min-w-0">
          {table.isView ? (
            <Eye className="w-3.5 h-3.5 text-cyan-300 shrink-0" />
          ) : table.isCte ? (
            <Layers className="w-3.5 h-3.5 text-violet-300 shrink-0" />
          ) : (
            <Table2 className="w-3.5 h-3.5 text-cyan-400 shrink-0" />
          )}
          <span className="text-xs font-semibold text-slate-100 truncate" title={table.fullName}>
            {table.tableName}
          </span>
        </div>
        <span className="text-[10px] font-mono text-slate-400 shrink-0">{table.referenceCount}x</span>
      </div>

      <div className="flex items-center justify-between gap-1.5">
        <div className="flex items-center gap-1">
          {table.isView && (
            <span
              data-testid="view-badge"
              className="px-1.5 py-0.2 rounded border bg-cyan-500/20 text-cyan-300 border-cyan-500/40 text-[9px] font-bold shrink-0"
            >
              VIEW
            </span>
          )}
          {!table.isView && table.isCte && (
            <span
              data-testid="cte-badge"
              className="px-1.5 py-0.2 rounded border bg-violet-500/20 text-violet-200 border-violet-500/40 text-[9px] font-bold shrink-0"
            >
              CTE
            </span>
          )}
          {table.operations.map((op) => {
            const b = OP_BADGES[op];
            return (
              <span
                key={op}
                className={`px-1.5 py-0.2 rounded border text-[10px] font-bold ${b.cls}`}
              >
                {b.label}
              </span>
            );
          })}
          {table.isVirtualTriggerTable && (
            <span className="px-1 py-0.2 rounded bg-fuchsia-500/20 text-fuchsia-300 text-[9px] font-bold">
              VIRTUAL
            </span>
          )}
          {table.selfOperations && table.selfOperations.length > 0 && (
            <span
              data-testid="self-op-badge"
              title={`Self-referencing ${table.selfOperations.map((o) => o.toUpperCase()).join('/')}`}
              className="px-1.5 py-0.2 rounded border bg-amber-500/20 text-amber-300 border-amber-500/40 text-[9px] font-bold shrink-0"
            >
              ↻ SELF
            </span>
          )}
        </div>
        <span className="text-[10px] text-slate-500 truncate max-w-[95px]" title={table.schema ?? ''}>
          {table.schema ?? ''}
        </span>
      </div>

      <Handle type="source" position={Position.Right} className="!w-2 !h-2 !bg-slate-400 !border-slate-900" />
      <Handle id="bottom-src" type="source" position={Position.Bottom} className="!w-1.5 !h-1.5 !opacity-0 !pointer-events-none" />
      <Handle id="bottom-tgt" type="target" position={Position.Bottom} className="!w-1.5 !h-1.5 !opacity-0 !pointer-events-none" />
    </div>
  );
}
