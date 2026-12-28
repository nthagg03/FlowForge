export const WorkflowStatus = {
  Draft: 0,
  Active: 1,
  Inactive: 2,
} as const;
export type WorkflowStatus = (typeof WorkflowStatus)[keyof typeof WorkflowStatus];

export const ActionType = {
  SendEmail: 0,
  CallApi: 1,
  WriteLog: 2,
} as const;
export type ActionType = (typeof ActionType)[keyof typeof ActionType];

export const TriggerType = {
  Schedule: 0,
  Webhook: 1,
  Manual: 2,
} as const;
export type TriggerType = (typeof TriggerType)[keyof typeof TriggerType];

export const ExecutionStatus = {
  Running: 0,
  Success: 1,
  Failed: 2,
  Cancelled: 3,
} as const;
export type ExecutionStatus = (typeof ExecutionStatus)[keyof typeof ExecutionStatus];

export const UserRole = {
  User: 0,
  Admin: 1,
} as const;
export type UserRole = (typeof UserRole)[keyof typeof UserRole];

export const WORKFLOW_STATUS_LABELS: Record<WorkflowStatus, string> = {
  [WorkflowStatus.Draft]: 'Draft',
  [WorkflowStatus.Active]: 'Active',
  [WorkflowStatus.Inactive]: 'Inactive',
};

export const ACTION_TYPE_LABELS: Record<ActionType, string> = {
  [ActionType.SendEmail]: 'Send Email',
  [ActionType.CallApi]: 'Call API',
  [ActionType.WriteLog]: 'Write Log',
};

export const TRIGGER_TYPE_LABELS: Record<TriggerType, string> = {
  [TriggerType.Schedule]: 'Schedule',
  [TriggerType.Webhook]: 'Webhook',
  [TriggerType.Manual]: 'Manual',
};

export const EXECUTION_STATUS_LABELS: Record<ExecutionStatus, string> = {
  [ExecutionStatus.Running]: 'Running',
  [ExecutionStatus.Success]: 'Success',
  [ExecutionStatus.Failed]: 'Failed',
  [ExecutionStatus.Cancelled]: 'Cancelled',
};

export interface AuthResponseDto {
  accessToken: string;
  expiresAtUtc: string;
  refreshToken: string | null;
  userId: number;
  email: string;
  role: UserRole;
}

export interface CurrentUserDto {
  userId: number;
  email: string;
  isAdmin: boolean;
}

export interface WorkflowResponseDto {
  id: number;
  name: string;
  status: WorkflowStatus;
  userId: number;
  ownerEmail: string | null;
  createdAt: string;
}

export interface StepResponseDto {
  id: number;
  workflowId: number;
  order: number;
  actionType: ActionType;
  configJson: string;
}

export interface TriggerResponseDto {
  id: number;
  workflowId: number;
  triggerType: TriggerType;
  configJson: string;
  webhookSecret?: string | null;
}

export interface ExecutionResponseDto {
  id: number;
  workflowId: number;
  triggerType: TriggerType;
  status: ExecutionStatus;
  startedAt: string;
  completedAt: string | null;
}

export interface ExecutionListItemDto extends ExecutionResponseDto {
  workflowName: string;
}

export interface StepExecutionLogResponseDto {
  id: number;
  stepId: number;
  order: number;
  actionType: ActionType;
  status: ExecutionStatus;
  output: string | null;
  outputJson?: string | null;
  errorMessage: string | null;
  attemptCount: number;
  startedAt: string;
  completedAt: string | null;
}

export interface ExecutionDetailDto extends ExecutionResponseDto {
  workflowName?: string | null;
  failureReason?: string | null;
  stepLogs: StepExecutionLogResponseDto[];
}

export interface PagedResultDto<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export interface DashboardSummaryDto {
  totalWorkflows: number;
  activeWorkflows: number;
  inactiveWorkflows: number;
  draftWorkflows: number;
  totalExecutions: number;
  runningExecutions: number;
  successExecutions: number;
  failedExecutions: number;
  cancelledExecutions: number;
  recentExecutions: ExecutionListItemDto[];
}

export interface WriteLogConfig {
  message: string;
}

export interface CallApiConfig {
  url: string;
  method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';
  headers?: Record<string, string>;
  body?: string;
}

export interface SendEmailConfig {
  to: string;
  subject: string;
  body: string;
}

export interface ScheduleTriggerConfig {
  cron: string;
}

export interface WebhookTriggerConfig {
  secret: string;
}

export function formatDateTime(value: string | null | undefined): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  return date.toLocaleString();
}

export function formatShortDate(value: string | null | undefined): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  return date.toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
}

export function formatRelativeTime(value: string | null | undefined): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  const diffSec = Math.round((Date.now() - date.getTime()) / 1000);
  if (diffSec < 60) return 'Just now';
  const diffMin = Math.floor(diffSec / 60);
  if (diffMin < 60) return `${diffMin} minute${diffMin === 1 ? '' : 's'} ago`;
  const diffHours = Math.floor(diffMin / 60);
  if (diffHours < 24) return `${diffHours} hour${diffHours === 1 ? '' : 's'} ago`;
  const diffDays = Math.floor(diffHours / 24);
  if (diffDays < 7) return `${diffDays} day${diffDays === 1 ? '' : 's'} ago`;
  return formatShortDate(value);
}

export function formatDuration(startedAt: string, completedAt: string | null): string {
  if (!completedAt) return 'Running...';
  const start = new Date(startedAt).getTime();
  const end = new Date(completedAt).getTime();
  if (Number.isNaN(start) || Number.isNaN(end) || end < start) return '—';
  const ms = end - start;
  if (ms < 1000) return `${ms}ms`;
  const secs = ms / 1000;
  if (secs < 60) return `${secs.toFixed(1)}s`;
  const mins = Math.floor(secs / 60);
  const rem = Math.round(secs % 60);
  return `${mins}m ${rem}s`;
}
