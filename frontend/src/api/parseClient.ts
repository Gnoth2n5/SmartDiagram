import type {
  FlowGraphDocument,
  SampleSqlResponse,
  SampleWorkspaceResponse,
  SqlDialectDescriptor,
  WorkspaceFileInput,
  WorkspaceParseResult,
} from '../types/flowGraph';

export async function parseSql(
  sql: string,
  dialect = 'tsql',
  signal?: AbortSignal
): Promise<FlowGraphDocument> {
  const response = await fetch('/api/parse', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ sql, dialect, includeCommentedBlocks: true }),
    signal,
  });

  if (!response.ok) {
    const errText = await response.text();
    throw new Error(errText || `Parse failed (${response.status})`);
  }

  return (await response.json()) as FlowGraphDocument;
}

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

export async function fetchSampleSql(): Promise<SampleSqlResponse> {
  const response = await fetch('/api/sample');
  if (!response.ok) {
    throw new Error(`Failed to load sample (${response.status})`);
  }
  return (await response.json()) as SampleSqlResponse;
}

export async function fetchSampleWorkspace(): Promise<SampleWorkspaceResponse> {
  const response = await fetch('/api/sample-workspace');
  if (!response.ok) {
    throw new Error(`Failed to load sample workspace (${response.status})`);
  }
  return (await response.json()) as SampleWorkspaceResponse;
}

export async function fetchDialects(): Promise<SqlDialectDescriptor[]> {
  const response = await fetch('/api/dialects');
  if (!response.ok) {
    throw new Error(`Failed to fetch dialects (${response.status})`);
  }
  return (await response.json()) as SqlDialectDescriptor[];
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
