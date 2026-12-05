import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Eye, Filter, KeyRound, Layers, Sparkles, Table2 } from 'lucide-react';
import {
  JOIN_MAX_VISIBLE_KEYS,
  JOIN_MAX_VISIBLE_SEL,
  computeJoinTableDimensions,
  getSelectedColumnMappings,
  joinKeyRowCenterY,
  type JoinTableNodeData,
} from '../../layout/joinsLayout';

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
  const { table, isFocused, isDimmed, activeDmlOp, connectedHandles = [] } = payload;
  const connectedSet = new Set(connectedHandles);

  const visibleKeys = table.joinColumns.slice(0, JOIN_MAX_VISIBLE_KEYS);
  const extraKeys = Math.max(0, table.joinColumns.length - visibleKeys.length);

  const mappings = getSelectedColumnMappings(table);
  const visibleSelected = mappings.slice(0, JOIN_MAX_VISIBLE_SEL);
  const extraSelected = Math.max(0, mappings.length - visibleSelected.length);
  const isFilterOnly = Boolean(table.isFilterOnly);
  const resolvedDmlOp = activeDmlOp ?? table.dmlOperations?.[0] ?? null;
  const dmlMeta = resolvedDmlOp ? DML_BADGE_MAP[resolvedDmlOp.toLowerCase()] : undefined;

  const { selPortY } = computeJoinTableDimensions(table);
  const keySlotCount = Math.max(1, visibleKeys.length);
  const visibleHandleCls = '!w-2 !h-2 !bg-amber-400 !border-slate-900';
  const auxHandleCls = '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none';

  return (
    <div
      data-testid="join-table"
      data-table-name={table.tableName}
      data-filter-only={isFilterOnly ? 'true' : 'false'}
      data-dml-target={resolvedDmlOp ?? ''}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg shadow-md flex flex-col overflow-hidden transition-all select-none border relative',
        isFilterOnly
          ? 'bg-slate-900/80 border-purple-500/45'
          : dmlMeta
            ? `bg-slate-900/95 ${dmlMeta.border}`
            : table.isCte
              ? 'bg-slate-900/95 border-violet-500/50'
              : 'bg-slate-900/95 border-slate-700',
        selected || isFocused ? 'ring-2 ring-amber-400 border-amber-400' : '',
        isDimmed ? 'opacity-20' : '',
      ].join(' ')}
    >
      {Array.from({ length: keySlotCount }, (_, idx) => {
        const top = joinKeyRowCenterY(idx);
        const lId = `key-l-${idx}`;
        const rId = `key-r-${idx}`;
        return (
          <span key={`ports-${idx}`}>
            <Handle
              id={lId}
              type="target"
              position={Position.Left}
              style={{ top }}
              className={connectedSet.has(lId) ? visibleHandleCls : auxHandleCls}
            />
            <Handle
              id={rId}
              type="source"
              position={Position.Right}
              style={{ top }}
              className={connectedSet.has(rId) ? visibleHandleCls : auxHandleCls}
            />
          </span>
        );
      })}

      <div
        className={[
          'h-[34px] shrink-0 px-2.5 border-b flex items-center justify-between gap-1.5 min-w-0',
          isFilterOnly
            ? 'bg-purple-950/35 border-purple-500/30'
            : 'bg-slate-800/80 border-slate-700/80',
        ].join(' ')}
      >
        <div className="flex items-center gap-1.5 min-w-0">
          {isFilterOnly ? (
            <Filter className="w-3.5 h-3.5 text-purple-300 shrink-0" />
          ) : table.isCte ? (
            <Layers className="w-3.5 h-3.5 text-violet-300 shrink-0" />
          ) : (
            <Table2 className="w-3.5 h-3.5 text-amber-300 shrink-0" />
          )}
          <span className="text-xs font-semibold text-slate-100 truncate" title={table.fullName}>
            {table.tableName}
          </span>
        </div>
        <div className="flex items-center gap-1 shrink-0">
          {table.isCte && (
            <span
              data-testid="join-cte-badge"
              className="px-1 py-0.2 rounded border bg-violet-500/20 text-violet-200 border-violet-400/40 text-[8px] font-bold"
            >
              CTE
            </span>
          )}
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
          {table.server || table.database ? (
            <span
              data-testid="join-server-badge"
              className="px-1 py-0.2 rounded border bg-indigo-500/20 text-indigo-200 border-indigo-400/40 text-[8px] font-bold truncate max-w-[78px]"
              title={table.fullName}
            >
              {table.server ?? table.database}
            </span>
          ) : (
            table.schema && (
              <span className="text-[9px] text-slate-400 truncate max-w-[60px]" title={table.fullName}>
                {table.schema}
              </span>
            )
          )}
        </div>
      </div>

      <div className="px-2.5 pt-[6px] pb-[6px] flex flex-col">
        {visibleKeys.length === 0 ? (
          <div className="h-[22px] shrink-0 flex items-center text-[10px] text-slate-500 italic">
            No key columns
          </div>
        ) : (
          visibleKeys.map((col, idx) => {
            const isActiveKey = connectedSet.has(`key-l-${idx}`) || connectedSet.has(`key-r-${idx}`);
            return (
              <div
                key={col}
                className={[
                  'h-[22px] shrink-0 flex items-center gap-1.5 text-[11px] font-mono truncate',
                  isActiveKey ? 'text-slate-100' : 'text-slate-300',
                ].join(' ')}
              >
                <KeyRound
                  className={[
                    'w-2.5 h-2.5 shrink-0',
                    isActiveKey ? 'text-amber-300' : 'text-amber-400/70',
                  ].join(' ')}
                />
                <span className="truncate" title={col}>
                  {col}
                </span>
              </div>
            );
          })
        )}
        {extraKeys > 0 && (
          <div className="h-[16px] shrink-0 flex items-center text-[9px] font-mono text-slate-400 pl-4">
            +{extraKeys} more key(s)
          </div>
        )}

        {visibleSelected.length > 0 && (
          <div className="mt-[4px] pt-[4px] border-t border-slate-800/90 flex flex-col shrink-0">
            {visibleSelected.map((m, idx) => {
              const renamed =
                m.outputName &&
                m.outputName.toLowerCase() !== m.sourceColumn.toLowerCase();
              const label = renamed ? `${m.sourceColumn} → ${m.outputName}` : m.sourceColumn;
              return (
                <div
                  key={`${m.sourceColumn}-${m.outputName ?? ''}-${idx}`}
                  className="h-[20px] shrink-0 flex items-center gap-1.5 text-[10px] font-mono text-cyan-300/90 truncate"
                  title={renamed ? `Selected ${m.sourceColumn} as ${m.outputName}` : `Selected ${m.sourceColumn}`}
                >
                  <Eye className="w-2.5 h-2.5 text-cyan-400/80 shrink-0" />
                  <span className="truncate">{label}</span>
                  {m.isComputed && <Sparkles className="w-2.5 h-2.5 text-amber-300/80 shrink-0" />}
                </div>
              );
            })}
            {extraSelected > 0 && (
              <div className="h-[16px] shrink-0 flex items-center text-[9px] font-mono text-cyan-400/70 pl-4">
                +{extraSelected} more selected
              </div>
            )}
          </div>
        )}
      </div>

      <Handle
        id="sel-r"
        type="source"
        position={Position.Right}
        style={{ top: selPortY }}
        className={connectedSet.has('sel-r') ? '!w-2 !h-2 !bg-cyan-400 !border-slate-900' : auxHandleCls}
      />
      <Handle id="bottom-src" type="source" position={Position.Bottom} className={auxHandleCls} />
      <Handle id="bottom-tgt" type="target" position={Position.Bottom} className={auxHandleCls} />
    </div>
  );
}
