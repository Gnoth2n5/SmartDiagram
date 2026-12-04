import { Handle, Position, type NodeProps } from '@xyflow/react';
import { ArrowUpRight, ChevronDown, ChevronRight, Eye, Zap } from 'lucide-react';
import type { FlowNodeKind } from '../../types/flowGraph';
import type { DiagramNodeData } from '../../layout/elkLayout';
import { useDiagramStore } from '../../store/useDiagramStore';

interface KindStyle {
  badge: string;
  badgeBg: string;
  accent: string;
  dashed?: boolean;
}

const KIND_STYLES: Record<FlowNodeKind, KindStyle> = {
  insert: { badge: 'INSERT', badgeBg: 'bg-emerald-500/20 text-emerald-300 border-emerald-500/40', accent: 'border-l-emerald-500' },
  update: { badge: 'UPDATE', badgeBg: 'bg-sky-500/20 text-sky-300 border-sky-500/40', accent: 'border-l-sky-500' },
  delete: { badge: 'DELETE', badgeBg: 'bg-rose-500/20 text-rose-300 border-rose-500/40', accent: 'border-l-rose-500' },
  merge: { badge: 'MERGE', badgeBg: 'bg-teal-500/20 text-teal-300 border-teal-500/40', accent: 'border-l-teal-500' },
  select: { badge: 'SELECT', badgeBg: 'bg-cyan-500/20 text-cyan-300 border-cyan-500/40', accent: 'border-l-cyan-500' },
  exec: { badge: 'EXEC', badgeBg: 'bg-violet-500/20 text-violet-300 border-violet-500/40', accent: 'border-l-violet-500' },
  transaction: { badge: 'TRAN', badgeBg: 'bg-orange-500/20 text-orange-300 border-orange-500/40', accent: 'border-l-orange-500' },
  return: { badge: 'RETURN', badgeBg: 'bg-purple-500/20 text-purple-300 border-purple-500/40', accent: 'border-l-purple-500' },
  throw: { badge: 'THROW', badgeBg: 'bg-red-500/20 text-red-300 border-red-500/40', accent: 'border-l-red-500' },
  cursor: { badge: 'CURSOR', badgeBg: 'bg-indigo-500/20 text-indigo-300 border-indigo-500/40', accent: 'border-l-indigo-500' },
  ddl: { badge: 'DDL', badgeBg: 'bg-amber-500/20 text-amber-300 border-amber-500/40', accent: 'border-l-amber-500' },
  print: { badge: 'PRINT', badgeBg: 'bg-slate-600/30 text-slate-300 border-slate-500/40', accent: 'border-l-slate-500' },
  set: { badge: 'SET', badgeBg: 'bg-slate-600/30 text-slate-300 border-slate-500/40', accent: 'border-l-slate-500' },
  waitfor: { badge: 'WAITFOR', badgeBg: 'bg-slate-600/30 text-slate-300 border-slate-500/40', accent: 'border-l-slate-500' },
  declare: { badge: 'DECLARE', badgeBg: 'bg-slate-600/30 text-slate-300 border-slate-500/40', accent: 'border-l-slate-500' },
  commentedBlock: {
    badge: 'COMMENTED',
    badgeBg: 'bg-zinc-700/40 text-zinc-300 border-zinc-500/40',
    accent: 'border-l-zinc-500',
    dashed: true,
  },
  ifCondition: { badge: 'IF', badgeBg: 'bg-amber-500/20 text-amber-300 border-amber-500/40', accent: 'border-l-amber-500' },
  whileCondition: { badge: 'WHILE', badgeBg: 'bg-amber-500/20 text-amber-300 border-amber-500/40', accent: 'border-l-amber-500' },
  start: { badge: 'START', badgeBg: 'bg-emerald-500/20 text-emerald-300 border-emerald-500/40', accent: 'border-l-emerald-500' },
  end: { badge: 'END', badgeBg: 'bg-slate-600/30 text-slate-300 border-slate-500/40', accent: 'border-l-slate-500' },
  triggerEntry: { badge: 'TRIGGER', badgeBg: 'bg-fuchsia-500/20 text-fuchsia-300 border-fuchsia-500/40', accent: 'border-l-fuchsia-500' },
  other: { badge: 'STEP', badgeBg: 'bg-slate-600/30 text-slate-300 border-slate-500/40', accent: 'border-l-slate-500' },
};

export function StatementNode({ data, selected }: NodeProps) {
  const payload = data as Extract<DiagramNodeData, { itemType: 'node' }>;
  const { flowNode, links = [], isDimmed, isFocused, layoutDirection } = payload;
  const isHorizontal = layoutDirection === 'RIGHT';
  const auxHandle = '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none';
  const visibleHandle = '!w-2 !h-2 !bg-slate-400 !border-slate-900';
  const { expandedLinkIds, toggleExpandLink, drillDownToLink } = useDiagramStore();
  const style = KIND_STYLES[flowNode.kind] ?? KIND_STYLES.other;
  const qualifier = flowNode.targetTable?.server ?? flowNode.targetTable?.database;

  return (
    <div
      data-testid="flow-node"
      data-node-id={flowNode.id}
      data-node-kind={flowNode.kind}
      data-dimmed={isDimmed ? 'true' : 'false'}
      data-focused={isFocused ? 'true' : 'false'}
      className={[
        'w-full h-full rounded-lg bg-slate-900/95 border border-slate-700/80 border-l-4 px-3 py-2 shadow-md transition-all flex flex-col justify-between select-none',
        style.accent,
        style.dashed ? 'border-dashed opacity-80' : '',
        selected ? 'ring-2 ring-cyan-400 border-cyan-400 shadow-cyan-500/20' : '',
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

      <div className="flex items-center justify-between gap-1.5 min-w-0">
        <div className="flex items-center gap-1.5 min-w-0">
          <span className={`px-1.5 py-0.5 text-[10px] font-bold tracking-wide rounded border shrink-0 ${style.badgeBg}`}>
            {style.badge}
          </span>
          {qualifier && (
            <span className="px-1.5 py-0.5 text-[10px] font-medium rounded bg-indigo-500/20 text-indigo-300 border border-indigo-500/30 truncate max-w-[115px]">
              {qualifier}
            </span>
          )}
          {flowNode.details?.isDynamicSql && (
            <span className="px-1.5 py-0.5 text-[10px] font-semibold rounded bg-amber-500/20 text-amber-300 border border-amber-500/40 shrink-0">
              DYN
            </span>
          )}
        </div>
        <span className="text-[10px] font-mono text-slate-400 shrink-0">
          L{flowNode.span.startLine}
        </span>
      </div>

      <div className="text-xs font-semibold text-slate-100 truncate mt-1" title={flowNode.label}>
        {flowNode.label}
      </div>

      <div className="text-[11px] text-slate-400 truncate" title={flowNode.subtitle ?? flowNode.leadingComment ?? ''}>
        {flowNode.subtitle ?? flowNode.leadingComment ?? '\u00A0'}
      </div>

      {links.length > 0 && (
        <div className="mt-1 pt-1 border-t border-slate-800 flex flex-col gap-1">
          {links.slice(0, 1).map((lnk) => {
            const isExpanded = expandedLinkIds.includes(lnk.linkId);
            const isTrig = lnk.kind === 'triggerFire';
            const isView = lnk.kind === 'viewRef';
            return (
              <div
                key={lnk.linkId}
                className="flex items-center justify-between gap-1 text-[10px]"
              >
                <span
                  className={[
                    'px-1.5 py-0.5 rounded font-medium truncate flex items-center gap-1',
                    isTrig
                      ? 'bg-fuchsia-500/20 text-fuchsia-300 border border-fuchsia-500/30'
                      : isView
                        ? 'bg-cyan-500/20 text-cyan-300 border border-cyan-500/30'
                        : 'bg-violet-500/20 text-violet-300 border border-violet-500/30',
                  ].join(' ')}
                  title={lnk.targetObjectName}
                >
                  {isTrig && <Zap className="w-2.5 h-2.5 shrink-0" />}
                  {isView && <Eye className="w-2.5 h-2.5 shrink-0" />}
                  <span className="truncate">
                    {isTrig
                      ? `Trigger: ${lnk.targetObjectName}`
                      : isView
                        ? `View: ${lnk.targetObjectName}`
                        : 'Linked Proc'}
                    {links.length > 1 ? ` (+${links.length - 1})` : ''}
                  </span>
                </span>
                <div className="flex items-center gap-1 shrink-0">
                  <button
                    type="button"
                    data-testid="btn-inline-expand"
                    title={isExpanded ? 'Collapse inline flow' : 'Expand inline flow'}
                    onClick={(e) => {
                      e.stopPropagation();
                      toggleExpandLink(lnk.linkId);
                    }}
                    className="px-1 py-0.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-600 flex items-center gap-0.5 cursor-pointer"
                  >
                    {isExpanded ? (
                      <ChevronDown className="w-2.5 h-2.5" />
                    ) : (
                      <ChevronRight className="w-2.5 h-2.5" />
                    )}
                    {isExpanded ? 'Hide' : 'Inline'}
                  </button>
                  <button
                    type="button"
                    data-testid="btn-drill-down"
                    title={`Open ${lnk.targetObjectName}`}
                    onClick={(e) => {
                      e.stopPropagation();
                      drillDownToLink(lnk.targetFileId, lnk.targetObjectName, flowNode.id);
                    }}
                    className="px-1 py-0.5 rounded bg-cyan-600/25 hover:bg-cyan-600/40 text-cyan-200 border border-cyan-500/40 flex items-center gap-0.5 cursor-pointer"
                  >
                    <ArrowUpRight className="w-2.5 h-2.5" />
                    Open
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      )}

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
