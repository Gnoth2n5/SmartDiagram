import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Eye, Filter, KeyRound, Sparkles, Table2 } from 'lucide-react';
import type { JoinTableNodeData } from '../../layout/joinsLayout';

const DML_BADGE_MAP: Record<string, { label: string; cls: string; border: string }> = {
  delete: {
    label: 'DEL TARGET',
    cls: 'bg-rose-500/20 text-rose-200 border-rose-500/50',
    border: 'border-rose-500/60',
  },
  update: {
    label: 'UPD TARGET',
    cls: 'bg-sky-500/20 text-sky-200 border-sky-500/50',
    border: 'border-sky-500/60',
  },
  insert: {
    label: 'INS TARGET',
    cls: 'bg-emerald-500/20 text-emerald-200 border-emerald-500/50',
    border: 'border-emerald-500/60',
  },
  merge: {
    label: 'MRG TARGET',
    cls: 'bg-teal-500/20 text-teal-200 border-teal-500/50',
    border: 'border-teal-500/60',
  },
};

export function JoinTableNode({ data, selected }: NodeProps) {
  const payload = data as JoinTableNodeData;
  const { table, isFocused, isDimmed, activeDmlOp } = payload;
  const visibleKeys = table.joinColumns.slice(0, 5);
  const extraKeys = Math.max(0, table.joinColumns.length - visibleKeys.length);

  const mappings =
    table.selectedColumnMappings && table.selectedColumnMappings.length > 0
      ? table.selectedColumnMappings
      : (table.selectedColumns ?? []).map((col) => ({
          sourceColumn: col,
          outputName: null as string | null,
          isComputed: false,
        }));
  const visibleSelected = mappings.slice(0, 5);
  const extraSelected = Math.max(0, mappings.length - visibleSelected.length);
  const isFilterOnly = Boolean(table.isFilterOnly);
  const resolvedDmlOp = activeDmlOp ?? table.dmlOperations?.[0] ?? null;
  const dmlMeta = resolvedDmlOp ? DML_BADGE_MAP[resolvedDmlOp.toLowerCase()] : undefined;

  return (
    <div
      data-testid="join-table"
      data-table-name={table.tableName}
      data-filter-only={isFilterOnly ? 'true' : 'false'}
      data-dml-target={resolvedDmlOp ?? ''}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg shadow-md flex flex-col overflow-hidden transition-all select-none border',
        isFilterOnly
          ? 'bg-slate-900/80 border-purple-500/45'
          : dmlMeta
            ? `bg-slate-900/95 ${dmlMeta.border}`
            : 'bg-slate-900/95 border-slate-700',
        selected || isFocused ? 'ring-2 ring-amber-400 border-amber-400' : '',
        isDimmed ? 'opacity-20' : '',
      ].join(' ')}
    >
      <Handle type="target" position={Position.Left} className="!w-2 !h-2 !bg-amber-400 !border-slate-900" />

      <div
        className={[
          'px-2.5 py-2 border-b flex items-center justify-between gap-1.5 min-w-0',
          isFilterOnly
            ? 'bg-purple-950/35 border-purple-500/30'
            : 'bg-slate-800/80 border-slate-700/80',
        ].join(' ')}
      >
        <div className="flex items-center gap-1.5 min-w-0">
          {isFilterOnly ? (
            <Filter className="w-3.5 h-3.5 text-purple-300 shrink-0" />
          ) : (
            <Table2 className="w-3.5 h-3.5 text-amber-300 shrink-0" />
          )}
          <span className="text-xs font-semibold text-slate-100 truncate" title={table.fullName}>
            {table.tableName}
          </span>
        </div>
        <div className="flex items-center gap-1 shrink-0">
          {dmlMeta && (
            <span
              data-testid="join-dml-badge"
              className={`px-1 py-0.2 rounded border text-[8px] font-bold ${dmlMeta.cls}`}
            >
              {dmlMeta.label}
            </span>
          )}
          {isFilterOnly && (
            <span
              data-testid="join-filter-badge"
              className="px-1 py-0.2 rounded bg-purple-500/20 text-purple-200 border border-purple-400/40 text-[8px] font-bold"
            >
              FILTER
            </span>
          )}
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
            {visibleSelected.map((m, idx) => {
              const renamed =
                m.outputName &&
                m.outputName.toLowerCase() !== m.sourceColumn.toLowerCase();
              const label = renamed ? `${m.sourceColumn} → ${m.outputName}` : m.sourceColumn;
              return (
                <div
                  key={`${m.sourceColumn}-${m.outputName ?? ''}-${idx}`}
                  className="flex items-center gap-1.5 text-[10px] font-mono text-cyan-300/90 truncate"
                  title={renamed ? `Selected ${m.sourceColumn} as ${m.outputName}` : `Selected ${m.sourceColumn}`}
                >
                  <Eye className="w-2.5 h-2.5 text-cyan-400/80 shrink-0" />
                  <span className="truncate">{label}</span>
                  {m.isComputed && <Sparkles className="w-2.5 h-2.5 text-amber-300/80 shrink-0" />}
                </div>
              );
            })}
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
