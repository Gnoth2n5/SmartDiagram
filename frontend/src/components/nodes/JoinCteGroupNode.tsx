import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Focus, Layers } from 'lucide-react';
import type { JoinCteGroupNodeData } from '../../layout/joinsLayout';

export function JoinCteGroupNode({ data }: NodeProps) {
  const payload = data as JoinCteGroupNodeData;
  const { branch, cteName, colCount, hasInput, hasOutput, onFocusBranch } = payload;

  return (
    <div
      data-testid="join-cte-group"
      data-cte-name={cteName}
      className="w-full h-full rounded-xl border-2 border-violet-500/45 bg-violet-950/15 flex flex-col overflow-hidden relative select-none"
    >
      <Handle
        id="cte-in"
        type="target"
        position={Position.Left}
        style={{ top: '50%' }}
        className={hasInput ? '!w-2.5 !h-2.5 !bg-violet-400 !border-slate-900' : '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none'}
      />
      <Handle
        id="cte-out"
        type="source"
        position={Position.Right}
        style={{ top: '50%' }}
        className={hasOutput ? '!w-2.5 !h-2.5 !bg-violet-400 !border-slate-900' : '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none'}
      />

      <div className="pointer-events-auto h-[36px] shrink-0 px-3 border-b border-violet-500/35 bg-violet-950/75 flex items-center justify-between gap-2 min-w-0">
        <div className="flex items-center gap-1.5 min-w-0">
          <Layers className="w-3.5 h-3.5 text-violet-300 shrink-0" />
          <span className="text-xs font-semibold text-violet-100 truncate" title={branch.label}>
            {branch.label}
          </span>
        </div>
        <div className="flex items-center gap-1.5 shrink-0">
          <span className="text-[10px] font-mono text-violet-200/80">
            {branch.tableCount} tbl{colCount > 0 ? ` · ${colCount} cols` : ''}
          </span>
          {onFocusBranch && (
            <button
              type="button"
              data-testid="btn-focus-cte-group"
              onClick={(e) => {
                e.stopPropagation();
                onFocusBranch(branch.id);
              }}
              title={`Focus on ${branch.label}`}
              className="flex items-center gap-1 px-1.5 py-0.5 rounded bg-violet-500/20 hover:bg-violet-500/40 text-violet-100 border border-violet-400/40 text-[10px] font-semibold cursor-pointer transition-colors"
            >
              <Focus className="w-3 h-3" />
              <span>Focus</span>
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
