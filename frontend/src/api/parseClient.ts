import type { FlowGraphDocument, SampleSqlResponse, SqlDialectDescriptor } from '../types/flowGraph';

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

export async function fetchSampleSql(): Promise<SampleSqlResponse> {
  const response = await fetch('/api/sample');
  if (!response.ok) {
    throw new Error(`Failed to load sample (${response.status})`);
  }
  return (await response.json()) as SampleSqlResponse;
}

export async function fetchDialects(): Promise<SqlDialectDescriptor[]> {
  const response = await fetch('/api/dialects');
  if (!response.ok) {
    throw new Error(`Failed to fetch dialects (${response.status})`);
  }
  return (await response.json()) as SqlDialectDescriptor[];
}
