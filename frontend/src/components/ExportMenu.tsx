import { useEffect, useRef, useState } from 'react';
import { useReactFlow } from '@xyflow/react';
import {
  Check,
  ChevronDown,
  Code2,
  Copy,
  Download,
  FileImage,
  FileJson,
  FileText,
  Loader2,
  Upload,
  X,
} from 'lucide-react';
import {
  downloadTextFile,
  exportDiagramImage,
  generateMarkdownReport,
  generateMermaid,
  parseWorkspaceJson,
  serializeWorkspaceJson,
} from '../export/diagramExporter';
import { useDiagramStore } from '../store/useDiagramStore';

export function ExportMenu() {
  const { getNodes, getEdges, getNodesBounds } = useReactFlow();
  const {
    document,
    workspaceResult,
    tabs,
    activeTabId,
    viewMode,
    filters,
    showIndirectLineage,
    showFilterJoinSubqueries,
    selectedJoinBranchId,
    importWorkspaceTabs,
  } = useDiagramStore();

  const [open, setOpen] = useState(false);
  const [exportingFormat, setExportingFormat] = useState<'png' | 'svg' | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);
  const [previewMode, setPreviewMode] = useState<'mermaid' | 'markdown' | null>(null);
  const [copied, setCopied] = useState(false);
  const menuRef = useRef<HTMLDivElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (!open) return;
    const handleMouseDown = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    };
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setOpen(false);
    };
    window.addEventListener('mousedown', handleMouseDown);
    window.addEventListener('keydown', handleKeyDown);
    return () => {
      window.removeEventListener('mousedown', handleMouseDown);
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [open]);

  const activeTab = tabs.find((t) => t.fileId === activeTabId) ?? tabs[0];
  const fileBase = (document?.objects[0]?.name ?? activeTab?.fileName ?? 'smartdiagram').replace(
    /[^a-zA-Z0-9._-]/g,
    '_'
  );

  const exportTextOptions = {
    filters,
    showIndirectLineage,
    showFilterJoinSubqueries,
    selectedJoinBranchId,
    fallbackLineage: workspaceResult?.globalLineage ?? null,
  };

  const previewText =
    document && previewMode
      ? previewMode === 'mermaid'
        ? generateMermaid(document, viewMode, exportTextOptions)
        : generateMarkdownReport(
            document,
            activeTab?.fileName ?? 'sql',
            workspaceResult,
            viewMode,
            exportTextOptions
          )
      : '';

  const handleImageExport = async (format: 'png' | 'svg') => {
    if (exportingFormat) return;
    setOpen(false);
    setExportError(null);
    setExportingFormat(format);
    try {
      await new Promise<void>((resolve) =>
        requestAnimationFrame(() => requestAnimationFrame(() => resolve()))
      );
      const nodes = getNodes();
      const edges = getEdges();
      await exportDiagramImage(format, {
        nodes,
        edges,
        nodesBounds: getNodesBounds(nodes),
        fileBaseName: `${fileBase}_${viewMode}`,
      });
    } catch (err) {
      setExportError(err instanceof Error ? err.message : 'Export failed.');
    } finally {
      setExportingFormat(null);
    }
  };

  const handleCopy = async () => {
    try {
      await navigator.clipboard.writeText(previewText);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // Ignore clipboard failures in restricted environments
    }
  };

  return (
    <>
      <div ref={menuRef} className="relative">
        <button
          type="button"
          data-testid="btn-export-menu"
          aria-expanded={open}
          aria-busy={Boolean(exportingFormat)}
          data-exporting={exportingFormat ?? ''}
          disabled={Boolean(exportingFormat)}
          onClick={() => setOpen((v) => !v)}
          className={[
            'flex items-center gap-1 px-2.5 py-1 rounded text-[11px] font-medium border transition-colors',
            exportingFormat
              ? 'bg-cyan-500/15 text-cyan-200 border-cyan-500/40 cursor-wait'
              : 'bg-slate-800 hover:bg-slate-700 text-slate-200 border-slate-700 cursor-pointer',
          ].join(' ')}
        >
          {exportingFormat ? (
            <>
              <Loader2 className="w-3.5 h-3.5 text-cyan-400 animate-spin" />
              <span>{exportingFormat === 'png' ? 'Exporting PNG…' : 'Exporting SVG…'}</span>
            </>
          ) : (
            <>
              <Download className="w-3.5 h-3.5 text-cyan-400" />
              <span>Export</span>
              <ChevronDown className="w-3 h-3 text-slate-400" />
            </>
          )}
        </button>

        {exportError && (
          <div
            data-testid="export-error"
            className="absolute right-0 mt-1.5 w-64 rounded-lg bg-rose-950/95 border border-rose-500/60 shadow-xl px-3 py-2 z-50 text-[11px] text-rose-200 flex items-start justify-between gap-2"
          >
            <span>{exportError}</span>
            <button
              type="button"
              onClick={() => setExportError(null)}
              className="text-rose-300 hover:text-white shrink-0 cursor-pointer"
              aria-label="Dismiss export error"
            >
              <X className="w-3.5 h-3.5" />
            </button>
          </div>
        )}

        {open && (
          <div
            data-testid="export-dropdown"
            className="absolute right-0 mt-1.5 w-52 rounded-lg bg-slate-900 border border-slate-700 shadow-xl py-1 z-50 text-xs"
          >
            <button
              type="button"
              data-testid="export-png"
              onClick={() => {
                void handleImageExport('png');
              }}
              className="w-full px-3 py-1.5 text-left hover:bg-slate-800 text-slate-200 flex items-center gap-2 cursor-pointer"
            >
              <FileImage className="w-3.5 h-3.5 text-emerald-400" />
              Export PNG Image
            </button>

            <button
              type="button"
              data-testid="export-svg"
              onClick={() => {
                void handleImageExport('svg');
              }}
              className="w-full px-3 py-1.5 text-left hover:bg-slate-800 text-slate-200 flex items-center gap-2 cursor-pointer"
            >
              <FileImage className="w-3.5 h-3.5 text-sky-400" />
              Export SVG Vector
            </button>

            <button
              type="button"
              data-testid="export-mermaid-preview"
              onClick={() => {
                setOpen(false);
                setPreviewMode('mermaid');
              }}
              className="w-full px-3 py-1.5 text-left hover:bg-slate-800 text-slate-200 flex items-center gap-2 cursor-pointer"
            >
              <Code2 className="w-3.5 h-3.5 text-amber-400" />
              Mermaid & Markdown…
            </button>

            <div className="my-1 border-t border-slate-800" />

            <button
              type="button"
              data-testid="export-json"
              onClick={() => {
                setOpen(false);
                downloadTextFile(
                  serializeWorkspaceJson(tabs),
                  `${fileBase}_workspace.json`,
                  'application/json'
                );
              }}
              className="w-full px-3 py-1.5 text-left hover:bg-slate-800 text-slate-200 flex items-center gap-2 cursor-pointer"
            >
              <FileJson className="w-3.5 h-3.5 text-violet-400" />
              Export Workspace (.json)
            </button>

            <button
              type="button"
              data-testid="import-json"
              onClick={() => {
                setOpen(false);
                fileInputRef.current?.click();
              }}
              className="w-full px-3 py-1.5 text-left hover:bg-slate-800 text-slate-200 flex items-center gap-2 cursor-pointer"
            >
              <Upload className="w-3.5 h-3.5 text-cyan-400" />
              Import Workspace (.json)
            </button>
          </div>
        )}
      </div>

      <input
        ref={fileInputRef}
        type="file"
        accept=".json,application/json"
        className="hidden"
        onChange={(e) => {
          const file = e.target.files?.[0];
          if (!file) return;
          void file.text().then((raw) => {
            const parsedTabs = parseWorkspaceJson(raw);
            void importWorkspaceTabs(parsedTabs);
          });
          e.target.value = '';
        }}
      />

      {previewMode && document && (
        <div className="fixed inset-0 z-50 bg-black/70 flex items-center justify-center p-4">
          <div
            data-testid="export-modal"
            className="w-full max-w-3xl max-h-[82vh] bg-slate-900 border border-slate-700 rounded-xl shadow-2xl flex flex-col overflow-hidden"
          >
            <div className="px-4 py-3 border-b border-slate-800 flex items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <FileText className="w-4 h-4 text-cyan-400" />
                <span className="text-sm font-semibold text-slate-100">
                  Export Diagram & CRUD Matrix
                </span>
                <div className="ml-3 flex items-center rounded bg-slate-950 border border-slate-700 p-0.5 text-xs">
                  <button
                    type="button"
                    data-testid="tab-mermaid"
                    onClick={() => setPreviewMode('mermaid')}
                    className={[
                      'px-2.5 py-0.5 rounded cursor-pointer',
                      previewMode === 'mermaid'
                        ? 'bg-cyan-600/30 text-cyan-200'
                        : 'text-slate-400 hover:text-slate-200',
                    ].join(' ')}
                  >
                    Mermaid (.mmd)
                  </button>
                  <button
                    type="button"
                    data-testid="tab-markdown"
                    onClick={() => setPreviewMode('markdown')}
                    className={[
                      'px-2.5 py-0.5 rounded cursor-pointer',
                      previewMode === 'markdown'
                        ? 'bg-cyan-600/30 text-cyan-200'
                        : 'text-slate-400 hover:text-slate-200',
                    ].join(' ')}
                  >
                    Markdown Report (.md)
                  </button>
                </div>
              </div>
              <button
                type="button"
                data-testid="btn-close-export-modal"
                onClick={() => setPreviewMode(null)}
                className="p-1 rounded hover:bg-slate-800 text-slate-400 cursor-pointer"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            <pre
              data-testid="export-preview-content"
              className="flex-1 overflow-auto p-4 bg-slate-950 font-mono text-xs text-slate-200 whitespace-pre-wrap break-words"
            >
              {previewText}
            </pre>

            <div className="px-4 py-2.5 border-t border-slate-800 flex items-center justify-end gap-2 bg-slate-900">
              <button
                type="button"
                onClick={() => void handleCopy()}
                className="flex items-center gap-1.5 px-3 py-1.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-200 text-xs border border-slate-700 cursor-pointer"
              >
                {copied ? <Check className="w-3.5 h-3.5 text-emerald-400" /> : <Copy className="w-3.5 h-3.5" />}
                {copied ? 'Copied' : 'Copy'}
              </button>
              <button
                type="button"
                onClick={() =>
                  downloadTextFile(
                    previewText,
                    previewMode === 'mermaid' ? `${fileBase}_${viewMode}.mmd` : `${fileBase}_${viewMode}_report.md`
                  )
                }
                className="flex items-center gap-1.5 px-3 py-1.5 rounded bg-cyan-600 hover:bg-cyan-500 text-white text-xs font-medium cursor-pointer"
              >
                <Download className="w-3.5 h-3.5" />
                Download {previewMode === 'mermaid' ? '.mmd' : '.md'}
              </button>
            </div>
          </div>
        </div>
      )}
    </>
  );
}
