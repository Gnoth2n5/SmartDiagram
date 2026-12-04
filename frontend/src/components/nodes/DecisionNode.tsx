import { Handle, Position, type NodeProps } from '@xyflow/react';
import { GitBranch, Repeat } from 'lucide-react';
import type { DiagramNodeData } from '../../layout/elkLayout';

export function DecisionNode({ data, selected }: NodeProps) {
  const payload = data as Extract<DiagramNodeData, { itemType: 'node' }>;
  const { flowNode, isDimmed, isFocused, layoutDirection } = payload;
  const isWhile = flowNode.kind === 'whileCondition';
  const isHorizontal = layoutDirection === 'RIGHT';
  const auxHandle = '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none';
  const visibleHandle = '!w-2 !h-2 !bg-amber-400 !border-slate-900';

  return (
    <div
      data-testid="flow-node"
      data-node-id={flowNode.id}
      data-node-kind={flowNode.kind}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-xl bg-amber-950/50 border-2 border-amber-500/70 px-3 py-2 shadow-md transition-all flex flex-col justify-between select-none',
        selected ? 'ring-2 ring-cyan-400 border-cyan-400' : '',
        isFocused ? 'ring-2 ring-cyan-400 shadow-lg shadow-cyan-500/25' : '',
        isDimmed ? 'opacity-20' : '',
      ].join(' ')}
    >
      <Handle
        id="top-tgt"
        type="target"
        position={Position.Top}
        className={isHorizontal ? auxHandle : visibleHandle}
      />
      <Handle
        id="left-tgt"
        type="target"
        position={Position.Left}
        className={isHorizontal ? visibleHandle : auxHandle}
      />
      <Handle id="right-tgt" type="target" position={Position.Right} className={auxHandle} />
      <Handle id="bottom-tgt" type="target" position={Position.Bottom} className={auxHandle} />

      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-1.5">
          {isWhile ? (
            <Repeat className="w-3.5 h-3.5 text-amber-400 shrink-0" />
          ) : (
            <GitBranch className="w-3.5 h-3.5 text-amber-400 shrink-0" />
          )}
          <span className="px-1.5 py-0.5 text-[10px] font-bold rounded bg-amber-500/25 text-amber-200 border border-amber-400/40">
            {isWhile ? 'WHILE' : 'IF'}
          </span>
        </div>
        <span className="text-[10px] font-mono text-amber-300/80">L{flowNode.span.startLine}</span>
      </div>

      <div
        className="text-xs font-medium text-amber-50 truncate font-mono"
        title={flowNode.details?.conditionSummary ?? flowNode.label}
      >
        {flowNode.details?.conditionSummary ?? flowNode.label}
      </div>

      <Handle
        id="bottom-src"
        type="source"
        position={Position.Bottom}
        className={isHorizontal ? auxHandle : visibleHandle}
      />
      <Handle
        id="right-src"
        type="source"
        position={Position.Right}
        className={isHorizontal ? visibleHandle : auxHandle}
      />
      <Handle id="left-src" type="source" position={Position.Left} className={auxHandle} />
      <Handle id="top-src" type="source" position={Position.Top} className={auxHandle} />
    </div>
  );
}
