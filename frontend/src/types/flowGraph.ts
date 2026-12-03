export interface SourceSpan {
  startLine: number;
  startColumn: number;
  endLine: number;
  endColumn: number;
  startOffset: number;
  length: number;
}

export type TableOperation = 'read' | 'insert' | 'update' | 'delete' | 'merge';

export interface TableReference {
  server: string | null;
  database: string | null;
  schema: string | null;
  tableName: string;
  fullName: string;
  alias: string | null;
  operation: TableOperation;
  isTempTable: boolean;
  isCte: boolean;
  isVirtualTriggerTable: boolean;
}

export interface TableSummary {
  fullName: string;
  server: string | null;
  database: string | null;
  schema: string | null;
  tableName: string;
  operations: TableOperation[];
  referenceCount: number;
  isTempTable: boolean;
  isVirtualTriggerTable: boolean;
}

export type FlowNodeKind =
  | 'start'
  | 'end'
  | 'triggerEntry'
  | 'insert'
  | 'update'
  | 'delete'
  | 'select'
  | 'merge'
  | 'ifCondition'
  | 'whileCondition'
  | 'exec'
  | 'declare'
  | 'set'
  | 'print'
  | 'waitfor'
  | 'return'
  | 'throw'
  | 'transaction'
  | 'cursor'
  | 'ddl'
  | 'commentedBlock'
  | 'other';

export interface NodeDetails {
  conditionSummary: string | null;
  joins: string[];
  whereSummary: string | null;
  execTarget: string | null;
  isDynamicSql: boolean;
  triggerTable: string | null;
  triggerEvents: string[] | null;
}

export interface FlowNode {
  id: string;
  kind: FlowNodeKind;
  label: string;
  subtitle: string | null;
  parentGroupId: string | null;
  targetTable: TableReference | null;
  tables: TableReference[];
  sqlSnippet: string;
  leadingComment: string | null;
  details: NodeDetails | null;
  span: SourceSpan;
  isNoise: boolean;
}

export type FlowEdgeKind =
  | 'sequential'
  | 'trueBranch'
  | 'falseBranch'
  | 'loopBack'
  | 'breakExit'
  | 'catchBranch'
  | 'returnExit';

export interface FlowEdge {
  id: string;
  source: string;
  target: string;
  kind: FlowEdgeKind;
  label: string | null;
}

export type FlowGroupKind =
  | 'procedure'
  | 'trigger'
  | 'function'
  | 'batch'
  | 'ifTrue'
  | 'ifFalse'
  | 'whileLoop'
  | 'tryBlock'
  | 'catchBlock';

export interface FlowGroup {
  id: string;
  kind: FlowGroupKind;
  title: string;
  subtitle: string | null;
  parentGroupId: string | null;
  span: SourceSpan;
  statementCount: number;
}

export type DiagnosticSeverity = 'info' | 'warning' | 'error';

export interface DiagnosticItem {
  severity: DiagnosticSeverity;
  message: string;
  line: number;
  column: number;
  code: number | null;
}

export interface SqlObjectSummary {
  id: string;
  kind: string;
  name: string;
  targetTable: string | null;
  triggerEvents: string[] | null;
  span: SourceSpan;
}

export interface CommentedBlockInfo {
  id: string;
  preview: string;
  lineCount: number;
  span: SourceSpan;
}

export interface ParseMetrics {
  parseTimeMs: number;
  totalLines: number;
  nodeCount: number;
  edgeCount: number;
  groupCount: number;
  tableCount: number;
  commentedBlockCount: number;
}

export interface FlowGraphDocument {
  dialect: string;
  objects: SqlObjectSummary[];
  nodes: FlowNode[];
  edges: FlowEdge[];
  groups: FlowGroup[];
  tables: TableSummary[];
  commentedBlocks: CommentedBlockInfo[];
  diagnostics: DiagnosticItem[];
  metrics: ParseMetrics;
}

export interface SqlDialectDescriptor {
  id: string;
  name: string;
  available: boolean;
}

export interface SampleSqlResponse {
  name: string;
  dialect: string;
  sql: string;
}
