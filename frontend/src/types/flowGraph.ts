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
  isFilterOnly?: boolean;
  isView?: boolean;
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
  | 'returnExit'
  | 'execCall'
  | 'triggerFire';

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
  | 'catchBlock'
  | 'expandedExec'
  | 'expandedTrigger'
  | 'expandedView';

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

export type LineageClusterKind = 'local' | 'server' | 'database';

export interface LineageCluster {
  id: string;
  name: string;
  kind: LineageClusterKind;
  tableCount: number;
}

export interface LineageTableNode {
  id: string;
  fullName: string;
  tableName: string;
  server: string | null;
  database: string | null;
  schema: string | null;
  clusterId: string;
  operations: TableOperation[];
  referenceCount: number;
  isTempTable: boolean;
  isVirtualTriggerTable: boolean;
  selfOperations?: TableOperation[];
  isView?: boolean;
}

export type LineageEdgeKind = 'direct' | 'variableData' | 'conditionGuard';

export interface LineageEdge {
  id: string;
  sourceTableId: string;
  targetTableId: string;
  operation: TableOperation;
  stepCount: number;
  sourceNodeIds: string[];
  lineNumbers: number[];
  edgeKind?: LineageEdgeKind;
  viaVariables?: string[] | null;
}

export interface DataLineageGraph {
  clusters: LineageCluster[];
  tables: LineageTableNode[];
  edges: LineageEdge[];
}

export type JoinEdgeKind = 'inner' | 'left' | 'right' | 'full' | 'cross';

export interface JoinColumnPair {
  leftColumn: string;
  rightColumn: string;
  line: number;
}

export interface SelectedColumnInfo {
  outputName: string;
  expression: string;
  sourceTable: string | null;
  sourceColumn: string | null;
  line: number;
  sourceColumns?: string[] | null;
  isComputed?: boolean;
}

export interface TableSelectedColumn {
  sourceColumn: string;
  outputName: string | null;
  isComputed?: boolean;
}

export interface JoinBranchSummary {
  id: string;
  label: string;
  startLine: number;
  tableCount: number;
  edgeCount: number;
  statementKind?: string | null;
  targetTable?: string | null;
  nodeId?: string | null;
}

export interface ViewProjectionSummary {
  viewName: string;
  columns: SelectedColumnInfo[];
  startLine: number;
  operationKind?: string | null;
  branchId?: string | null;
  targetTableName?: string | null;
}

export interface JoinTableNode {
  id: string;
  fullName: string;
  tableName: string;
  server: string | null;
  database: string | null;
  schema: string | null;
  aliases: string[];
  joinColumns: string[];
  isView: boolean;
  selectedColumns?: string[] | null;
  isFilterOnly?: boolean;
  selectedColumnMappings?: TableSelectedColumn[] | null;
  branchIds?: string[] | null;
  dmlOperations?: string[] | null;
}

export interface JoinGraphEdge {
  id: string;
  sourceTableId: string;
  targetTableId: string;
  joinKind: JoinEdgeKind;
  isOracleOuterPlus: boolean;
  columnPairs: JoinColumnPair[];
  lineNumbers: number[];
  isFilterSubquery?: boolean;
  branchIds?: string[] | null;
}

export interface JoinGraph {
  tables: JoinTableNode[];
  edges: JoinGraphEdge[];
  projections?: ViewProjectionSummary[] | null;
  branches?: JoinBranchSummary[] | null;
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
  lineage: DataLineageGraph | null;
  joinGraph?: JoinGraph | null;
}

export interface SqlDialectDescriptor {
  id: string;
  name: string;
  available: boolean;
}

export type CrossObjectLinkKind = 'execCall' | 'triggerFire' | 'viewRef';

export interface WorkspaceFileInput {
  fileId: string;
  fileName: string;
  dialect: string;
  sql: string;
}

export interface CrossObjectLink {
  linkId: string;
  kind: CrossObjectLinkKind;
  sourceFileId: string;
  sourceNodeId: string;
  targetFileId: string;
  targetObjectId: string;
  targetObjectName: string;
  triggerTable: string | null;
  triggerEvents: string[] | null;
}

export interface WorkspaceFileResult {
  fileId: string;
  fileName: string;
  dialect: string;
  document: FlowGraphDocument;
}

export interface WorkspaceParseResult {
  files: WorkspaceFileResult[];
  links: CrossObjectLink[];
  globalLineage: DataLineageGraph;
}
