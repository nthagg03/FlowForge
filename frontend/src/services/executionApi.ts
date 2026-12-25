import type {
  ExecutionDetailDto,
  ExecutionListItemDto,
  ExecutionStatus,
  PagedResultDto,
} from '../types/api';
import { apiRequest } from './apiClient';

export interface ExecutionQuery {
  workflowId?: number;
  status?: ExecutionStatus;
  from?: string;
  to?: string;
  page?: number;
  pageSize?: number;
}

export const executionApi = {
  list: (query: ExecutionQuery = {}) => {
    const params = new URLSearchParams();
    if (query.workflowId !== undefined) params.set('workflowId', String(query.workflowId));
    if (query.status !== undefined) params.set('status', String(query.status));
    if (query.from) params.set('from', query.from);
    if (query.to) params.set('to', query.to);
    params.set('page', String(query.page ?? 1));
    params.set('pageSize', String(query.pageSize ?? 15));
    return apiRequest<PagedResultDto<ExecutionListItemDto>>(`/api/executions?${params.toString()}`);
  },

  get: (id: number) => apiRequest<ExecutionDetailDto>(`/api/executions/${id}`),

  cancel: (id: number) =>
    apiRequest<{ executionId: number; status: string }>(`/api/executions/${id}/cancel`, {
      method: 'POST',
    }),
};
