import { Handle, Position, type NodeProps } from '@xyflow/react';
import { ChevronDown, ChevronRight, Layers } from 'lucide-react';
import type { FlowGroupKind } from '../../types/flowGraph';
import type { DiagramNodeData } from '../../layout/elkLayout';
import { useDiagramStore } from '../../store/useDiagramStore';

const GROUP_STYLES: Record<FlowGroupKind, { border: string; headerBg: string; badge: string }> = {
  ifTrue: {
    border: 'border-emerald-500/50 bg-emerald-950/15',
    headerBg: 'bg-emerald-950/75 border-emerald-500/40 text-emerald-200',
    badge: 'bg-emerald-500/20 text-emerald-300',
  },
  ifFalse: {
    border: 'border-rose-500/50 bg-rose-950/15',
    headerBg: 'bg-rose-950/75 border-rose-500/40 text-rose-200',
    badge: 'bg-rose-500/20 text-rose-300',
  },
  whileLoop: {
    border: 'border-amber-500/55 bg-amber-950/15',
    headerBg: 'bg-amber-950/75 border-amber-500/40 text-amber-200',
    badge: 'bg-amber-500/20 text-amber-300',
  },
  tryBlock: {
    border: 'border-sky-500/55 bg-sky-950/15',
    headerBg: 'bg-sky-950/75 border-sky-500/40 text-sky-200',
    badge: 'bg-sky-500/20 text-sky-300',
  },
  catchBlock: {
    border: 'border-red-500/55 bg-red-950/15',
    headerBg: 'bg-red-950/75 border-red-500/40 text-red-200',
    badge: 'bg-red-500/20 text-red-300',
  },
  procedure: {
    border: 'border-slate-600/60 bg-slate-900/20',
    headerBg: 'bg-slate-800/80 border-slate-700 text-slate-200',
    badge: 'bg-slate-700 text-slate-200',
  },
  trigger: {
    border: 'border-fuchsia-500/50 bg-fuchsia-950/15',
    headerBg: 'bg-fuchsia-950/75 border-fuchsia-500/40 text-fuchsia-200',
    badge: 'bg-fuchsia-500/20 text-fuchsia-300',
  },
  function: {
    border: 'border-indigo-500/50 bg-indigo-950/15',
    headerBg: 'bg-indigo-950/75 border-indigo-500/40 text-indigo-200',
    badge: 'bg-indigo-500/20 text-indigo-300',
  },
  batch: {
    border: 'border-slate-600/60 bg-slate-900/20',
    headerBg: 'bg-slate-800/80 border-slate-700 text-slate-200',
    badge: 'bg-slate-700 text-slate-200',
  },
  expandedExec: {
    border: 'border-violet-500/70 border-dashed bg-violet-950/20',
    headerBg: 'bg-violet-950/80 border-violet-500/40 text-violet-200',
    badge: 'bg-violet-500/25 text-violet-300',
  },
  expandedTrigger: {
    border: 'border-fuchsia-500/70 border-dashed bg-fuchsia-950/20',
    headerBg: 'bg-fuchsia-950/80 border-fuchsia-500/40 text-fuchsia-200',
    badge: 'bg-fuchsia-500/25 text-fuchsia-300',
  },
  expandedView: {
    border: 'border-cyan-500/70 border-dashed bg-cyan-950/20',
    headerBg: 'bg-cyan-950/80 border-cyan-500/40 text-cyan-200',
    badge: 'bg-cyan-500/25 text-cyan-300',
  },
};

export function GroupContainerNode({ data, selected }: NodeProps) {
  const payload = data as Extract<DiagramNodeData, { itemType: 'group' }>;
  const { flowGroup, isCollapsed, summary, isDimmed, isFocused, layoutDirection } = payload;
  const toggleGroupCollapse = useDiagramStore((s) => s.toggleGroupCollapse);
  const style = GROUP_STYLES[flowGroup.kind] ?? GROUP_STYLES.batch;
  const isHorizontal = layoutDirection === 'RIGHT';
  const auxHandle = '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none';
  const collapsedVisibleHandle = '!w-2.5 !h-2.5 !bg-cyan-400 !border-slate-900';

  return (
    <div
      data-testid="flow-group"
      data-group-id={flowGroup.id}
      data-group-kind={flowGroup.kind}
      data-collapsed={isCollapsed ? 'true' : 'false'}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-xl border-2 transition-all flex flex-col overflow-hidden',
        style.border,
        selected ? 'ring-2 ring-cyan-400' : '',
        isFocused ? 'ring-2 ring-cyan-400' : '',
        isDimmed ? 'opacity-25' : '',
      ].join(' ')}
    >
      <Handle
        id="top-tgt"
        type="target"
        position={Position.Top}
        className={isCollapsed && !isHorizontal ? collapsedVisibleHandle : auxHandle}
      />
      <Handle
        id="left-tgt"
        type="target"
        position={Position.Left}
        className={isCollapsed && isHorizontal ? collapsedVisibleHandle : auxHandle}
      />
      <Handle id="right-tgt" type="target" position={Position.Right} className={auxHandle} />
      <Handle id="bottom-tgt" type="target" position={Position.Bottom} className={auxHandle} />

      <div className={`pointer-events-auto flex items-center justify-between gap-2 px-3 py-2 border-b text-xs font-semibold ${style.headerBg}`}>
        <div className="flex items-center gap-1.5 min-w-0">
          <button
            type="button"
            data-testid="toggle-group"
            title={isCollapsed ? 'Expand group' : 'Collapse group'}
            onClick={(e) => {
              e.stopPropagation();
              toggleGroupCollapse(flowGroup.id);
            }}
            className="p-0.5 rounded hover:bg-white/10 text-current shrink-0 cursor-pointer"
          >
            {isCollapsed ? <ChevronRight className="w-4 h-4" /> : <ChevronDown className="w-4 h-4" />}
          </button>
          <span className="truncate" title={flowGroup.title}>
            {flowGroup.title}
          </span>
        </div>
        <span className="text-[10px] font-mono opacity-80 shrink-0">
          L{flowGroup.span.startLine}–{flowGroup.span.endLine}
        </span>
      </div>

      {isCollapsed && summary && (
        <div className="pointer-events-auto px-3 py-2 flex items-center justify-between gap-2 text-[11px] text-slate-300 bg-slate-900/80 flex-1">
          <div className="flex items-center gap-1.5 min-w-0">
            <Layers className="w-3.5 h-3.5 text-cyan-400 shrink-0" />
            <span className="font-medium shrink-0">{summary.stepCount} steps</span>
            <span className="text-slate-500">·</span>
            <span className="truncate text-slate-400" title={summary.tables.join(', ')}>
              {summary.tables.length > 0 ? `${summary.tables.length} tables` : 'no tables'}
            </span>
          </div>
          {summary.servers.length > 0 && (
            <span className={`px-1.5 py-0.5 rounded text-[10px] font-medium shrink-0 ${style.badge}`}>
              {summary.servers.slice(0, 2).join(', ')}
              {summary.servers.length > 2 ? ` +${summary.servers.length - 2}` : ''}
            </span>
          )}
        </div>
      )}

      <Handle
        id="bottom-src"
        type="source"
        position={Position.Bottom}
        className={isCollapsed && !isHorizontal ? collapsedVisibleHandle : auxHandle}
      />
      <Handle
        id="right-src"
        type="source"
        position={Position.Right}
        className={isCollapsed && isHorizontal ? collapsedVisibleHandle : auxHandle}
      />
      <Handle id="left-src" type="source" position={Position.Left} className={auxHandle} />
      <Handle id="top-src" type="source" position={Position.Top} className={auxHandle} />
    </div>
  );
}
