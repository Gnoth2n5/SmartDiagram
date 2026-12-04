import { useEffect, useRef, useState } from 'react';
import { ReactFlowProvider } from '@xyflow/react';
import { Toolbar } from './components/Toolbar';
import { SqlEditorPane } from './components/SqlEditorPane';
import { DiagramCanvas } from './components/DiagramCanvas';
import { InspectorPanel } from './components/InspectorPanel';
import { useDiagramStore } from './store/useDiagramStore';

export default function App() {
  const initWorkspace = useDiagramStore((s) => s.initWorkspace);
  const showSqlEditor = useDiagramStore((s) => s.showSqlEditor);
  const toggleSqlEditor = useDiagramStore((s) => s.toggleSqlEditor);
  const [editorWidthPct, setEditorWidthPct] = useState(37);
  const [fitTrigger, setFitTrigger] = useState(0);
  const containerRef = useRef<HTMLDivElement | null>(null);
  const draggingRef = useRef(false);
  const didMountRef = useRef(false);

  useEffect(() => {
    void initWorkspace();
  }, [initWorkspace]);

  useEffect(() => {
    const onMouseMove = (e: MouseEvent) => {
      if (!draggingRef.current || !containerRef.current) return;
      const rect = containerRef.current.getBoundingClientRect();
      const pct = ((e.clientX - rect.left) / rect.width) * 100;
      setEditorWidthPct(Math.max(20, Math.min(65, pct)));
    };
    const onMouseUp = () => {
      draggingRef.current = false;
    };
    window.addEventListener('mousemove', onMouseMove);
    window.addEventListener('mouseup', onMouseUp);
    return () => {
      window.removeEventListener('mousemove', onMouseMove);
      window.removeEventListener('mouseup', onMouseUp);
    };
  }, []);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'b') {
        e.preventDefault();
        toggleSqlEditor();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [toggleSqlEditor]);

  useEffect(() => {
    if (!didMountRef.current) {
      didMountRef.current = true;
      return;
    }
    const timer = window.setTimeout(() => {
      setFitTrigger((c) => c + 1);
    }, 60);
    return () => window.clearTimeout(timer);
  }, [showSqlEditor]);

  return (
    <ReactFlowProvider>
      <div className="h-screen w-screen flex flex-col bg-slate-950 text-slate-100 overflow-hidden">
        <Toolbar onFitView={() => setFitTrigger((c) => c + 1)} />

        <div ref={containerRef} className="flex-1 min-h-0 flex overflow-hidden">
          <div
            data-testid="sql-editor-pane"
            style={showSqlEditor ? { width: `${editorWidthPct}%` } : undefined}
            className={showSqlEditor ? 'h-full shrink-0 min-w-[240px]' : 'hidden'}
          >
            <SqlEditorPane />
          </div>

          {showSqlEditor && (
            <div
              role="separator"
              aria-orientation="vertical"
              onMouseDown={() => {
                draggingRef.current = true;
              }}
              className="w-1.5 h-full bg-slate-900 hover:bg-cyan-500/60 border-x border-slate-800 cursor-col-resize shrink-0 transition-colors"
            />
          )}

          <div className="flex-1 min-w-0 h-full">
            <DiagramCanvas fitTrigger={fitTrigger} />
          </div>

          <InspectorPanel />
        </div>
      </div>
    </ReactFlowProvider>
  );
}
