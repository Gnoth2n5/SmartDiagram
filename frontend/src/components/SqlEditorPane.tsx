import { useEffect, useRef } from 'react';
import * as monaco from 'monaco-editor';
import editorWorker from 'monaco-editor/editor/editor.worker.js?worker';
import Editor, { loader, type OnMount } from '@monaco-editor/react';
import { AlertTriangle, Link2, Link2Off } from 'lucide-react';
import { useDiagramStore } from '../store/useDiagramStore';
import type { WorkspaceFileInput } from '../types/flowGraph';

import { WorkspaceTabs } from './WorkspaceTabs';

// Configure Monaco offline so Vite serves workers locally with zero CDN dependency
(self as unknown as { MonacoEnvironment: monaco.Environment }).MonacoEnvironment = {
  getWorker: () => new editorWorker(),
};
loader.config({ monaco });

export function SqlEditorPane() {
  const {
    sqlText,
    dialect,
    document,
    syncCursorToDiagram,
    jumpToLineRequest,
    setSqlText,
    parseNow,
    setSyncCursorToDiagram,
    selectNode,
    requestJumpToLine,
  } = useDiagramStore();

  const editorRef = useRef<monaco.editor.IStandaloneCodeEditor | null>(null);
  const decorationIdsRef = useRef<string[]>([]);

  // Expose deterministic setters for Playwright E2E tests
  useEffect(() => {
    const win = window as unknown as Record<string, unknown>;
    win.__setSmartDiagramSql = (sql: string) => {
      useDiagramStore.getState().setSqlText(sql, true);
    };
    win.__setSmartDiagramWorkspace = (tabs: WorkspaceFileInput[]) =>
      useDiagramStore.getState().importWorkspaceTabs(tabs);
    return () => {
      delete win.__setSmartDiagramSql;
      delete win.__setSmartDiagramWorkspace;
    };
  }, []);

  // Jump & highlight line range when requested by clicking a node on the canvas
  useEffect(() => {
    const editor = editorRef.current;
    if (!editor || !jumpToLineRequest) return;

    const { line, endLine } = jumpToLineRequest;
    const model = editor.getModel();
    const maxLine = model?.getLineCount() ?? line;
    const safeStart = Math.max(1, Math.min(line, maxLine));
    const safeEnd = Math.max(safeStart, Math.min(endLine, maxLine));

    editor.revealLineInCenter(safeStart);
    decorationIdsRef.current = editor.deltaDecorations(decorationIdsRef.current, [
      {
        range: new monaco.Range(safeStart, 1, safeEnd, 1),
        options: {
          isWholeLine: true,
          className: 'monaco-highlighted-span',
          glyphMarginClassName: 'monaco-highlighted-glyph',
        },
      },
    ]);
  }, [jumpToLineRequest]);

  // Sync diagnostics to Monaco red squiggle markers
  useEffect(() => {
    const editor = editorRef.current;
    const model = editor?.getModel();
    if (!model) return;

    const markers: monaco.editor.IMarkerData[] = (document?.diagnostics ?? []).map((d) => ({
      severity:
        d.severity === 'error'
          ? monaco.MarkerSeverity.Error
          : d.severity === 'warning'
            ? monaco.MarkerSeverity.Warning
            : monaco.MarkerSeverity.Info,
      message: d.message,
      startLineNumber: d.line,
      startColumn: d.column,
      endLineNumber: d.line,
      endColumn: Math.max(d.column + 4, model.getLineMaxColumn(Math.min(d.line, model.getLineCount()))),
    }));

    monaco.editor.setModelMarkers(model, 'smartdiagram', markers);
  }, [document]);

  const handleEditorMount: OnMount = (editor) => {
    editorRef.current = editor;

    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => {
      void parseNow(true);
    });

    editor.onDidChangeCursorPosition((e) => {
      const state = useDiagramStore.getState();
      if (!state.syncCursorToDiagram || !state.document) return;
      // Only sync on explicit mouse clicks so typing doesn't steal focus
      if (e.reason !== monaco.editor.CursorChangeReason.Explicit) return;

      const line = e.position.lineNumber;
      const matching = state.document.nodes
        .filter((n) => line >= n.span.startLine && line <= n.span.endLine && n.kind !== 'start' && n.kind !== 'end')
        .sort((a, b) => (a.span.endLine - a.span.startLine) - (b.span.endLine - b.span.startLine));

      if (matching.length > 0) {
        selectNode(matching[0].id, false);
      }
    });
  };

  const diagnostics = document?.diagnostics ?? [];

  return (
    <div className="h-full flex flex-col bg-slate-950 border-r border-slate-800">
      <WorkspaceTabs />
      <div className="h-8 shrink-0 px-3 bg-slate-900/60 border-b border-slate-800 flex items-center justify-between text-xs">
        <div className="flex items-center gap-2 text-slate-300 font-medium">
          <span>SQL Editor</span>
          {document?.objects?.[0] && (
            <span
              data-testid="active-object-name"
              className="px-1.5 py-0.5 rounded bg-slate-800 text-cyan-300 font-mono text-[11px] truncate max-w-[200px]"
              title={document.objects[0].name}
            >
              {document.objects[0].name}
            </span>
          )}
        </div>
        <button
          type="button"
          onClick={() => setSyncCursorToDiagram(!syncCursorToDiagram)}
          title="Toggle editor cursor -> diagram sync"
          className={[
            'flex items-center gap-1 px-2 py-0.5 rounded text-[11px] border cursor-pointer',
            syncCursorToDiagram
              ? 'bg-cyan-500/15 text-cyan-300 border-cyan-500/30'
              : 'bg-slate-800 text-slate-400 border-slate-700',
          ].join(' ')}
        >
          {syncCursorToDiagram ? <Link2 className="w-3 h-3" /> : <Link2Off className="w-3 h-3" />}
          Sync
        </button>
      </div>

      <div className="flex-1 min-h-0">
        <Editor
          height="100%"
          language={dialect === 'pgsql' ? 'pgsql' : dialect === 'mysql' ? 'mysql' : 'sql'}
          theme="vs-dark"
          value={sqlText}
          onChange={(val) => setSqlText(val ?? '')}
          onMount={handleEditorMount}
          options={{
            minimap: { enabled: false },
            fontSize: 13,
            lineNumbers: 'on',
            scrollBeyondLastLine: false,
            wordWrap: 'off',
            automaticLayout: true,
            glyphMargin: true,
            tabSize: 4,
          }}
        />
      </div>

      {diagnostics.length > 0 && (
        <div
          data-testid="diagnostics-banner"
          className="shrink-0 max-h-36 overflow-y-auto bg-rose-950/70 border-t border-rose-500/50 px-3 py-2 space-y-1"
        >
          <div className="flex items-center gap-1.5 text-xs font-semibold text-rose-200">
            <AlertTriangle className="w-3.5 h-3.5 text-rose-400 shrink-0" />
            <span>{diagnostics.length} Syntax / Parse Issue(s)</span>
          </div>
          {diagnostics.map((d, idx) => (
            <button
              key={`${d.line}-${d.column}-${idx}`}
              type="button"
              onClick={() => requestJumpToLine(d.line, d.line)}
              className="w-full text-left text-[11px] font-mono text-rose-200/90 hover:text-white hover:bg-rose-900/50 rounded px-1.5 py-0.5 flex items-start gap-2 cursor-pointer"
            >
              <span className="text-rose-400 shrink-0">
                L{d.line}:C{d.column}
              </span>
              <span className="break-words">{d.message}</span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
