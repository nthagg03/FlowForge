import type {
  ActionType,
  DashboardSummaryDto,
  ExecutionResponseDto,
  StepResponseDto,
  TriggerResponseDto,
  TriggerType,
  WorkflowResponseDto,
  WorkflowStatus,
} from '../types/api';
import { apiRequest } from './apiClient';

export const workflowApi = {
  getDashboardSummary: () => apiRequest<DashboardSummaryDto>('/api/dashboard/summary'),

  list: () => apiRequest<WorkflowResponseDto[]>('/api/workflows'),

  get: (id: number) => apiRequest<WorkflowResponseDto>(`/api/workflows/${id}`),

  create: (name: string) =>
    apiRequest<WorkflowResponseDto>('/api/workflows', {
      method: 'POST',
      body: { name },
    }),

  update: (id: number, name: string, status: WorkflowStatus) =>
    apiRequest<WorkflowResponseDto>(`/api/workflows/${id}`, {
      method: 'PUT',
      body: { name, status },
    }),

  remove: (id: number) =>
    apiRequest<void>(`/api/workflows/${id}`, {
      method: 'DELETE',
    }),

  run: (id: number) =>
    apiRequest<ExecutionResponseDto>(`/api/workflows/${id}/run`, {
      method: 'POST',
    }),

  listSteps: (workflowId: number) =>
    apiRequest<StepResponseDto[]>(`/api/workflows/${workflowId}/steps`),

  createStep: (workflowId: number, payload: { order: number; actionType: ActionType; configJson: string }) =>
    apiRequest<StepResponseDto>(`/api/workflows/${workflowId}/steps`, {
      method: 'POST',
      body: payload,
    }),

  updateStep: (
    workflowId: number,
    stepId: number,
    payload: { order: number; actionType: ActionType; configJson: string },
  ) =>
    apiRequest<StepResponseDto>(`/api/workflows/${workflowId}/steps/${stepId}`, {
      method: 'PUT',
      body: payload,
    }),

  reorderSteps: (workflowId: number, stepIds: number[]) =>
    apiRequest<StepResponseDto[]>(`/api/workflows/${workflowId}/steps/reorder`, {
      method: 'PUT',
      body: { stepIds },
    }),

  deleteStep: (workflowId: number, stepId: number) =>
    apiRequest<void>(`/api/workflows/${workflowId}/steps/${stepId}`, {
      method: 'DELETE',
    }),

  listTriggers: (workflowId: number) =>
    apiRequest<TriggerResponseDto[]>(`/api/workflows/${workflowId}/triggers`),

  createTrigger: (workflowId: number, payload: { triggerType: TriggerType; configJson: string }) =>
    apiRequest<TriggerResponseDto>(`/api/workflows/${workflowId}/triggers`, {
      method: 'POST',
      body: payload,
    }),

  updateTrigger: (
    workflowId: number,
    triggerId: number,
    payload: { triggerType: TriggerType; configJson: string },
  ) =>
    apiRequest<TriggerResponseDto>(`/api/workflows/${workflowId}/triggers/${triggerId}`, {
      method: 'PUT',
      body: payload,
    }),

  rotateWebhookSecret: (workflowId: number, triggerId: number) =>
    apiRequest<TriggerResponseDto>(`/api/workflows/${workflowId}/triggers/${triggerId}/rotate-secret`, {
      method: 'POST',
    }),

  deleteTrigger: (workflowId: number, triggerId: number) =>
    apiRequest<void>(`/api/workflows/${workflowId}/triggers/${triggerId}`, {
      method: 'DELETE',
    }),
};
