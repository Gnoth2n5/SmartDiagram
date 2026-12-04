import type { NodeProps } from '@xyflow/react';
import { Database, HardDrive, Layers, Server } from 'lucide-react';
import type { LineageNodeData } from '../../layout/lineageLayout';

export function LineageClusterNode({ data }: NodeProps) {
  const payload = data as Extract<LineageNodeData, { itemType: 'lineageCluster' }>;
  const { cluster } = payload;

  const isLocal = cluster.kind === 'local';
  const isCte = cluster.kind === 'cte';
  const Icon = isLocal ? HardDrive : isCte ? Layers : cluster.kind === 'server' ? Server : Database;

  return (
    <div
      data-testid="lineage-cluster"
      data-cluster-name={cluster.name}
      className={[
        'w-full h-full rounded-xl border-2 flex flex-col overflow-hidden',
        isLocal
          ? 'border-cyan-500/45 bg-cyan-950/15'
          : isCte
            ? 'border-violet-500/50 bg-violet-950/15'
            : 'border-indigo-500/50 bg-indigo-950/15',
      ].join(' ')}
    >
      <div
        className={[
          'pointer-events-auto px-3 py-2 border-b flex items-center justify-between gap-2 text-xs font-semibold',
          isLocal
            ? 'bg-cyan-950/70 border-cyan-500/35 text-cyan-200'
            : isCte
              ? 'bg-violet-950/70 border-violet-500/35 text-violet-200'
              : 'bg-indigo-950/70 border-indigo-500/35 text-indigo-200',
        ].join(' ')}
      >
        <div className="flex items-center gap-1.5 min-w-0">
          <Icon className="w-3.5 h-3.5 shrink-0" />
          <span className="truncate">{cluster.name}</span>
        </div>
        <span className="text-[10px] font-mono opacity-80 shrink-0">
          {cluster.tableCount} {isCte ? 'CTE' : 'tbl'}
        </span>
      </div>
    </div>
  );
}
