import { Handle, Position, type NodeProps } from '@xyflow/react';
import { Play, Square, Zap } from 'lucide-react';
import type { DiagramNodeData } from '../../layout/elkLayout';

export function TerminalNode({ data, selected }: NodeProps) {
  const payload = data as Extract<DiagramNodeData, { itemType: 'node' }>;
  const { flowNode, isDimmed, isFocused, layoutDirection } = payload;
  const isHorizontal = layoutDirection === 'RIGHT';
  const auxHandle = '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none';

  if (flowNode.kind === 'triggerEntry') {
    return (
      <div
        data-testid="flow-node"
        data-node-id={flowNode.id}
        data-node-kind={flowNode.kind}
        data-dimmed={isDimmed ? 'true' : 'false'}
        data-focused={isFocused ? 'true' : 'false'}
        className={[
          'w-full h-full rounded-xl bg-fuchsia-950/70 border-2 border-fuchsia-500/80 px-3 py-2 shadow-md transition-all flex flex-col justify-between select-none',
          selected ? 'ring-2 ring-cyan-400' : '',
          isFocused ? 'ring-2 ring-cyan-400' : '',
          isDimmed ? 'opacity-20' : '',
        ].join(' ')}
      >
        <div className="flex items-center justify-between gap-2">
          <div className="flex items-center gap-1.5">
            <Zap className="w-3.5 h-3.5 text-fuchsia-300 shrink-0" />
            <span className="px-1.5 py-0.5 text-[10px] font-bold rounded bg-fuchsia-500/30 text-fuchsia-200 border border-fuchsia-400/40">
              TRIGGER
            </span>
          </div>
          <span className="text-[10px] font-mono text-fuchsia-300/80">L{flowNode.span.startLine}</span>
        </div>
        <div className="text-xs font-semibold text-fuchsia-50 truncate" title={flowNode.label}>
          {flowNode.label}
        </div>
        <div className="text-[11px] text-fuchsia-200/80 truncate" title={flowNode.subtitle ?? ''}>
          {flowNode.subtitle ?? ''}
        </div>
        <Handle
          id="bottom-src"
          type="source"
          position={Position.Bottom}
          className={isHorizontal ? auxHandle : '!w-2 !h-2 !bg-fuchsia-400 !border-slate-900'}
        />
        <Handle
          id="right-src"
          type="source"
          position={Position.Right}
          className={isHorizontal ? '!w-2 !h-2 !bg-fuchsia-400 !border-slate-900' : auxHandle}
        />
        <Handle id="left-src" type="source" position={Position.Left} className={auxHandle} />
        <Handle id="top-src" type="source" position={Position.Top} className={auxHandle} />
      </div>
    );
  }

  const isStart = flowNode.kind === 'start';

  return (
    <div
      data-testid="flow-node"
      data-node-id={flowNode.id}
      data-node-kind={flowNode.kind}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-full border-2 px-4 flex items-center justify-center gap-2 shadow-md transition-all select-none',
        isStart
          ? 'bg-emerald-950/70 border-emerald-500/80 text-emerald-100'
          : 'bg-slate-800/90 border-slate-500/80 text-slate-200',
        selected ? 'ring-2 ring-cyan-400' : '',
        isDimmed ? 'opacity-20' : '',
      ].join(' ')}
    >
      {!isStart && (
        <>
          <Handle
            id="top-tgt"
            type="target"
            position={Position.Top}
            className={isHorizontal ? auxHandle : '!w-2 !h-2 !bg-slate-400 !border-slate-900'}
          />
          <Handle
            id="left-tgt"
            type="target"
            position={Position.Left}
            className={isHorizontal ? '!w-2 !h-2 !bg-slate-400 !border-slate-900' : auxHandle}
          />
          <Handle id="right-tgt" type="target" position={Position.Right} className={auxHandle} />
          <Handle id="bottom-tgt" type="target" position={Position.Bottom} className={auxHandle} />
        </>
      )}
      {isStart ? (
        <Play className="w-3.5 h-3.5 text-emerald-400 shrink-0 fill-emerald-400" />
      ) : (
        <Square className="w-3 h-3 text-slate-400 shrink-0 fill-slate-400" />
      )}
      <span className="text-xs font-bold truncate" title={flowNode.label}>
        {flowNode.label}
      </span>
      {isStart && (
        <>
          <Handle
            id="bottom-src"
            type="source"
            position={Position.Bottom}
            className={isHorizontal ? auxHandle : '!w-2 !h-2 !bg-emerald-400 !border-slate-900'}
          />
          <Handle
            id="right-src"
            type="source"
            position={Position.Right}
            className={isHorizontal ? '!w-2 !h-2 !bg-emerald-400 !border-slate-900' : auxHandle}
          />
          <Handle id="left-src" type="source" position={Position.Left} className={auxHandle} />
          <Handle id="top-src" type="source" position={Position.Top} className={auxHandle} />
        </>
      )}
    </div>
  );
}
