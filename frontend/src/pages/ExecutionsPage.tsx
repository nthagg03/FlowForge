import { ArrowLeft, ChevronLeft, ChevronRight, RefreshCw, StopCircle } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  EmptyState,
  ErrorAlert,
  ExecutionStatusBadge,
  ForbiddenState,
  LoadingState,
} from '../components/UiStates';
import { useToast } from '../components/useToast';
import { ApiError } from '../services/apiClient';
import { executionApi } from '../services/executionApi';
import { workflowApi } from '../services/workflowApi';
import {
  ExecutionStatus,
  TRIGGER_TYPE_LABELS,
  formatDateTime,
  formatDuration,
  type ExecutionListItemDto,
  type PagedResultDto,
  type WorkflowResponseDto,
} from '../types/api';

const PAGE_SIZE = 12;

export function ExecutionsPage() {
  const { id } = useParams();
  return <ExecutionsView key={id ?? 'all'} routeWorkflowId={id} />;
}

function ExecutionsView({ routeWorkflowId }: { routeWorkflowId?: string }) {
  const isScoped = routeWorkflowId !== undefined;
  const scopedWorkflowId = isScoped ? Number(routeWorkflowId) : undefined;
  const hasInvalidRouteId = isScoped && (!Number.isFinite(scopedWorkflowId) || (scopedWorkflowId ?? 0) <= 0);

  const { notify } = useToast();

  const [workflows, setWorkflows] = useState<WorkflowResponseDto[]>([]);
  const [scopedWorkflowName, setScopedWorkflowName] = useState<string | null>(null);
  const [result, setResult] = useState<PagedResultDto<ExecutionListItemDto> | null>(null);
  const [loading, setLoading] = useState(!hasInvalidRouteId);
  const [error, setError] = useState<string | null>(null);
  const [errorStatus, setErrorStatus] = useState<number | null>(null);

  const [workflowFilter, setWorkflowFilter] = useState<string>('all');
  const [statusFilter, setStatusFilter] = useState<string>('all');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [page, setPage] = useState(1);
  const [cancellingId, setCancellingId] = useState<number | null>(null);
  const [reloadTick, setReloadTick] = useState(0);

  useEffect(() => {
    if (isScoped) return;
    void workflowApi.list().then(setWorkflows).catch(() => {});
  }, [isScoped]);

  useEffect(() => {
    if (!isScoped || hasInvalidRouteId || scopedWorkflowId === undefined) return;
    let active = true;
    workflowApi
      .get(scopedWorkflowId)
      .then((wf) => {
        if (active) setScopedWorkflowName(wf.name);
      })
      .catch((err) => {
        if (!active) return;
        if (err instanceof ApiError && err.status === 403) {
          setErrorStatus(403);
          setError(err.message);
        }
      });
    return () => {
      active = false;
    };
  }, [isScoped, hasInvalidRouteId, scopedWorkflowId]);

  const buildQueryParams = useCallback(
    () => ({
      workflowId: isScoped
        ? scopedWorkflowId
        : workflowFilter === 'all'
          ? undefined
          : Number(workflowFilter),
      status: statusFilter === 'all' ? undefined : (Number(statusFilter) as ExecutionStatus),
      from: fromDate ? new Date(fromDate).toISOString() : undefined,
      to: toDate ? new Date(`${toDate}T23:59:59.999Z`).toISOString() : undefined,
      page,
      pageSize: PAGE_SIZE,
    }),
    [isScoped, scopedWorkflowId, workflowFilter, statusFilter, fromDate, toDate, page],
  );

  const fetchExecutions = useCallback(async () => {
    if (hasInvalidRouteId) return;
    try {
      const data = await executionApi.list(buildQueryParams());
      setResult(data);
      setError(null);
      setErrorStatus(null);
    } catch (err) {
      if (err instanceof ApiError) {
        setErrorStatus(err.status);
        setError(err.message);
      } else {
        setError('Failed to load executions.');
      }
    } finally {
      setLoading(false);
    }
  }, [hasInvalidRouteId, buildQueryParams]);

  const handleRefresh = () => {
    setError(null);
    setErrorStatus(null);
    setReloadTick((n) => n + 1);
  };

  useEffect(() => {
    if (hasInvalidRouteId) return;
    let active = true;
    executionApi
      .list(buildQueryParams())
      .then((data) => {
        if (!active) return;
        setResult(data);
        setError(null);
        setErrorStatus(null);
      })
      .catch((err) => {
        if (!active) return;
        if (err instanceof ApiError) {
          setErrorStatus(err.status);
          setError(err.message);
        } else {
          setError('Failed to load executions.');
        }
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [hasInvalidRouteId, buildQueryParams, reloadTick]);

  const hasRunning = result?.items.some((e) => e.status === ExecutionStatus.Running) ?? false;

  // Poll only while at least one visible execution is Running, stopping on unmount or completion.
  useEffect(() => {
    if (!hasRunning) return;
    const timer = window.setInterval(() => {
      void fetchExecutions();
    }, 3000);
    return () => window.clearInterval(timer);
  }, [hasRunning, fetchExecutions]);

  const handleCancel = async (executionId: number) => {
    setCancellingId(executionId);
    try {
      await executionApi.cancel(executionId);
      notify(`Cancellation requested for execution #${executionId}.`, 'info');
      void fetchExecutions();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Unable to cancel execution.', 'error');
      void fetchExecutions();
    } finally {
      setCancellingId(null);
    }
  };

  if (hasInvalidRouteId) {
    return (
      <div className="form-stack">
        <ErrorAlert message="Invalid workflow ID." />
        <Link to="/workflows" className="btn btn-secondary" style={{ alignSelf: 'flex-start' }}>
          <ArrowLeft size={14} />
          <span>Back to Workflows</span>
        </Link>
      </div>
    );
  }

  if (errorStatus === 403) {
    return <ForbiddenState message={error ?? undefined} backTo="/workflows" backLabel="Back to Workflows" />;
  }

  const totalPages = Math.max(1, Math.ceil((result?.totalCount ?? 0) / PAGE_SIZE));
  const pageNumbers = Array.from({ length: Math.min(totalPages, 7) }, (_, idx) => idx + 1);
  const displayWorkflowTitle = scopedWorkflowName ?? (scopedWorkflowId ? `Workflow #${scopedWorkflowId}` : '');

  return (
    <div>
      <div className="page-header">
        <div>
          {isScoped && scopedWorkflowId ? (
            <>
              <nav className="breadcrumb" aria-label="Breadcrumb">
                <Link to="/workflows">Workflows</Link>
                <ChevronRight size={13} />
                <Link to={`/workflows/${scopedWorkflowId}/builder`}>{displayWorkflowTitle}</Link>
                <ChevronRight size={13} />
                <span>Executions</span>
              </nav>
              <h1>{displayWorkflowTitle} — Executions</h1>
              <p className="page-subtitle">Paginated execution history for this workflow</p>
            </>
          ) : (
            <>
              <h1>Executions</h1>
              <p className="page-subtitle">Track the status of your workflow executions</p>
            </>
          )}
        </div>

        {isScoped && scopedWorkflowId && (
          <Link to={`/workflows/${scopedWorkflowId}/builder`} className="btn btn-secondary btn-sm">
            <ArrowLeft size={14} />
            <span>Back to Builder</span>
          </Link>
        )}
      </div>

      <div className="card card-flush">
        <div className="table-toolbar">
          {!isScoped && (
            <select
              id="exec-workflow"
              className="select"
              aria-label="Filter by workflow"
              value={workflowFilter}
              onChange={(e) => {
                setWorkflowFilter(e.target.value);
                setPage(1);
              }}
            >
              <option value="all">All Workflows</option>
              {workflows.map((wf) => (
                <option key={wf.id} value={wf.id}>
                  {wf.name}
                </option>
              ))}
            </select>
          )}

          <select
            id="exec-status"
            className="select"
            aria-label="Filter by status"
            value={statusFilter}
            onChange={(e) => {
              setStatusFilter(e.target.value);
              setPage(1);
            }}
          >
            <option value="all">All Status</option>
            <option value={ExecutionStatus.Running}>Running</option>
            <option value={ExecutionStatus.Success}>Success</option>
            <option value={ExecutionStatus.Failed}>Failed</option>
            <option value={ExecutionStatus.Cancelled}>Cancelled</option>
          </select>

          <input
            id="exec-from"
            type="date"
            className="input"
            aria-label="From date"
            title="From date"
            value={fromDate}
            onChange={(e) => {
              setFromDate(e.target.value);
              setPage(1);
            }}
          />

          <input
            id="exec-to"
            type="date"
            className="input"
            aria-label="To date"
            title="To date"
            value={toDate}
            onChange={(e) => {
              setToDate(e.target.value);
              setPage(1);
            }}
          />

          <button
            type="button"
            className="btn btn-primary btn-sm"
            style={{ marginLeft: 'auto' }}
            onClick={handleRefresh}
          >
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
        </div>

        {loading ? (
          <LoadingState message="Loading execution history..." />
        ) : error ? (
          <div style={{ padding: 20 }}>
            <ErrorAlert message={error} onRetry={handleRefresh} />
          </div>
        ) : !result || result.items.length === 0 ? (
          <div style={{ padding: 24 }}>
            <EmptyState
              title="No executions match your filters"
              description="Try clearing filters or run an active workflow."
            />
          </div>
        ) : (
          <>
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>ID</th>
                    <th>Workflow</th>
                    <th>Trigger</th>
                    <th>Status</th>
                    <th>Started At</th>
                    <th>Duration</th>
                    <th style={{ textAlign: 'right' }}>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {result.items.map((exec) => (
                    <tr key={exec.id}>
                      <td style={{ fontWeight: 600 }}>#{exec.id}</td>
                      <td>
                        <Link to={`/workflows/${exec.workflowId}/builder`} style={{ fontWeight: 500, color: 'var(--text)' }}>
                          {exec.workflowName}
                        </Link>
                      </td>
                      <td>{TRIGGER_TYPE_LABELS[exec.triggerType]}</td>
                      <td>
                        <ExecutionStatusBadge status={exec.status} />
                      </td>
                      <td>{formatDateTime(exec.startedAt)}</td>
                      <td>{formatDuration(exec.startedAt, exec.completedAt)}</td>
                      <td>
                        <div className="actions-row" style={{ justifyContent: 'flex-end' }}>
                          {exec.status === ExecutionStatus.Running && (
                            <button
                              type="button"
                              className="btn btn-danger-outline btn-sm"
                              disabled={cancellingId === exec.id}
                              onClick={() => void handleCancel(exec.id)}
                            >
                              <StopCircle size={13} />
                              <span>Cancel</span>
                            </button>
                          )}
                          <Link to={`/executions/${exec.id}`} className="btn btn-view btn-sm">
                            View
                          </Link>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <div className="table-footer">
              <span>
                Total: {result.totalCount} execution{result.totalCount === 1 ? '' : 's'}
              </span>
              <div className="page-buttons">
                <button
                  type="button"
                  className="page-btn"
                  disabled={page <= 1}
                  aria-label="Previous page"
                  onClick={() => setPage((p) => Math.max(1, p - 1))}
                >
                  <ChevronLeft size={15} />
                </button>
                {pageNumbers.map((num) => (
                  <button
                    key={num}
                    type="button"
                    className={`page-btn ${num === page ? 'active' : ''}`}
                    onClick={() => setPage(num)}
                  >
                    {num}
                  </button>
                ))}
                <button
                  type="button"
                  className="page-btn"
                  disabled={page >= totalPages}
                  aria-label="Next page"
                  onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
                >
                  <ChevronRight size={15} />
                </button>
              </div>
            </div>
          </>
        )}
      </div>
    </div>
  );
}
