import type { WorkspaceFileInput, WorkspaceParseResult } from '../types/flowGraph';

export async function parseWorkspace(
  files: WorkspaceFileInput[],
  signal?: AbortSignal
): Promise<WorkspaceParseResult> {
  const response = await fetch('/api/workspace/parse', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ files }),
    signal,
  });

  if (!response.ok) {
    const errText = await response.text();
    throw new Error(errText || `Workspace parse failed (${response.status})`);
  }

  return (await response.json()) as WorkspaceParseResult;
}

export async function detectSqlDialect(sql: string): Promise<string> {
  const response = await fetch('/api/detect-dialect', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ sql }),
  });
  if (!response.ok) return 'tsql';
  const data = (await response.json()) as { dialect: string };
  return data.dialect || 'tsql';
}
