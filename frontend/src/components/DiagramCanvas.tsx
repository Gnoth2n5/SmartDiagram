import { useEffect, useMemo, useRef, useState } from 'react';
import {
  Background,
  BackgroundVariant,
  Controls,
  MiniMap,
  Panel,
  ReactFlow,
  type Edge,
  type Node,
  useReactFlow,
} from '@xyflow/react';
import { filterAndContractGraph } from '../layout/filterGraph';
import { layoutFilteredGraph, type DiagramNodeData } from '../layout/elkLayout';
import { useDiagramStore } from '../store/useDiagramStore';
import type { FlowGroup, FlowNode } from '../types/flowGraph';
import { StatementNode } from './nodes/StatementNode';
import { DecisionNode } from './nodes/DecisionNode';
import { GroupContainerNode } from './nodes/GroupContainerNode';
import { TerminalNode } from './nodes/TerminalNode';

const nodeTypes = {
  statement: StatementNode,
  decision: DecisionNode,
  groupContainer: GroupContainerNode,
  terminal: TerminalNode,
};

export function DiagramCanvas({ fitTrigger }: { fitTrigger: number }) {
  const {
    document,
    filters,
    collapsedGroupIds,
    focusedEntity,
    selectedNodeId,
    selectedGroupId,
    fitViewSeq,
    error,
    selectNode,
    selectGroup,
  } = useDiagramStore();

  const { fitView } = useReactFlow();
  const [rfNodes, setRfNodes] = useState<Node<DiagramNodeData>[]>([]);
  const [rfEdges, setRfEdges] = useState<Edge[]>([]);
  const [layoutSeq, setLayoutSeq] = useState(0);
  const lastFittedDocRef = useRef<unknown>(null);
  const lastFitTriggerRef = useRef(fitTrigger);
  const lastFitSeqRef = useRef(fitViewSeq);

  const filtered = useMemo(() => {
    if (!document) return null;
    return filterAndContractGraph(document, filters, collapsedGroupIds);
  }, [document, filters, collapsedGroupIds]);

  useEffect(() => {
    let cancelled = false;
    if (!filtered) {
      setRfNodes([]);
      setRfEdges([]);
      return;
    }

    const nodeMatchesFocus = (node: FlowNode) => {
      if (!focusedEntity) return { isFocused: false, isDimmed: false };
      const matched =
        focusedEntity.type === 'table'
          ? node.tables.some((t) => t.tableName.toLowerCase() === focusedEntity.value.toLowerCase())
          : node.tables.some(
              (t) => (t.server ?? t.database ?? '').toLowerCase() === focusedEntity.value.toLowerCase()
            );
      return { isFocused: matched, isDimmed: !matched };
    };

    const groupMatchesFocus = (grp: FlowGroup) => {
      if (!focusedEntity || !document) return { isFocused: false, isDimmed: false };
      const childIds = new Set<string>([grp.id]);
      let changed = true;
      while (changed) {
        changed = false;
        for (const g of document.groups) {
          if (g.parentGroupId && childIds.has(g.parentGroupId) && !childIds.has(g.id)) {
            childIds.add(g.id);
            changed = true;
          }
        }
      }
      const hasMatch = document.nodes.some(
        (n) => n.parentGroupId && childIds.has(n.parentGroupId) && nodeMatchesFocus(n).isFocused
      );
      return { isFocused: hasMatch, isDimmed: !hasMatch };
    };

    void layoutFilteredGraph(filtered, collapsedGroupIds, nodeMatchesFocus, groupMatchesFocus)
      .then(({ nodes, edges }) => {
        if (cancelled) return;
        const withSelection = nodes.map((n) => ({
          ...n,
          selected: n.id === selectedNodeId || n.id === selectedGroupId,
        }));
        setRfNodes(withSelection);
        setRfEdges(edges);
        if (lastFittedDocRef.current !== document) {
          lastFittedDocRef.current = document;
          setLayoutSeq((s) => s + 1);
        }
      })
      .catch((err) => {
        console.error('ELK layout failed:', err);
      });

    return () => {
      cancelled = true;
    };
  }, [filtered, collapsedGroupIds, focusedEntity, document, selectedNodeId, selectedGroupId]);

  // Fit view only AFTER ELK layout finishes for a new document or explicit Fit trigger
  useEffect(() => {
    if (rfNodes.length === 0) return;
    const triggerChanged =
      lastFitTriggerRef.current !== fitTrigger || lastFitSeqRef.current !== fitViewSeq;
    lastFitTriggerRef.current = fitTrigger;
    lastFitSeqRef.current = fitViewSeq;
    if (layoutSeq === 0 && !triggerChanged) return;

    const raf = requestAnimationFrame(() => {
      void fitView({ padding: 0.1, duration: 150 });
    });
    return () => cancelAnimationFrame(raf);
  }, [layoutSeq, fitTrigger, fitViewSeq, fitView, rfNodes.length]);

  return (
    <div className="h-full w-full relative bg-slate-950">
      <ReactFlow
        nodes={rfNodes}
        edges={rfEdges}
        nodeTypes={nodeTypes}
        onNodeClick={(_, node) => {
          const data = node.data as DiagramNodeData;
          if (data.itemType === 'group') {
            selectGroup(node.id, true);
          } else {
            selectNode(node.id, true);
          }
        }}
        onPaneClick={() => {
          selectNode(null, false);
        }}
        minZoom={0.04}
        maxZoom={2}
        proOptions={{ hideAttribution: true }}
      >
        <Background variant={BackgroundVariant.Dots} gap={20} size={1} color="#1e293b" />
        <Controls position="bottom-left" />
        <MiniMap
          position="bottom-right"
          pannable
          zoomable
          nodeColor={(node) => {
            const d = node.data as DiagramNodeData | undefined;
            if (!d) return '#334155';
            if (d.itemType === 'group') return '#1e293b';
            switch (d.flowNode.kind) {
              case 'insert':
                return '#10b981';
              case 'update':
                return '#0ea5e9';
              case 'delete':
                return '#f43f5e';
              case 'exec':
                return '#8b5cf6';
              case 'ifCondition':
              case 'whileCondition':
                return '#f59e0b';
              default:
                return '#64748b';
            }
          }}
        />
        <Panel position="top-left">
          <div className="px-2.5 py-1 rounded-md bg-slate-900/90 border border-slate-800 text-[11px] text-slate-300 flex items-center gap-3 shadow">
            <span className="flex items-center gap-1">
              <span className="w-2 h-2 rounded-full bg-emerald-400" /> INSERT
            </span>
            <span className="flex items-center gap-1">
              <span className="w-2 h-2 rounded-full bg-sky-400" /> UPDATE
            </span>
            <span className="flex items-center gap-1">
              <span className="w-2 h-2 rounded-full bg-rose-400" /> DELETE
            </span>
            <span className="flex items-center gap-1">
              <span className="w-2 h-2 rounded-full bg-amber-400" /> IF/WHILE
            </span>
            <span className="flex items-center gap-1">
              <span className="w-2 h-2 rounded-full bg-violet-400" /> EXEC
            </span>
          </div>
        </Panel>
      </ReactFlow>

      {error && (
        <div className="absolute top-12 left-4 right-4 z-20 px-3 py-2 rounded-lg bg-rose-950/90 border border-rose-500/60 text-xs text-rose-200">
          {error}
        </div>
      )}

      {!error && document && rfNodes.length === 0 && (
        <div className="absolute inset-0 flex items-center justify-center pointer-events-none">
          <div className="px-4 py-3 rounded-xl bg-slate-900/90 border border-slate-800 text-sm text-slate-400">
            Enter T-SQL on the left or click <strong className="text-cyan-300">Load Sample</strong> to visualize the execution flow.
          </div>
        </div>
      )}
    </div>
  );
}
