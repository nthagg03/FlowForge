import {
  AlertCircle,
  ArrowLeft,
  Ban,
  CheckCircle2,
  ChevronRight,
  Clock,
  Copy,
  GitBranch,
  Play,
  StopCircle,
  Timer,
} from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  ConfirmModal,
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
  ACTION_TYPE_LABELS,
  ExecutionStatus,
  TRIGGER_TYPE_LABELS,
  formatDateTime,
  formatDuration,
  type ExecutionDetailDto,
} from '../types/api';

type DetailTab = 'overview' | 'logs' | 'raw';

function getTimelineDot(status: ExecutionStatus) {
  if (status === ExecutionStatus.Success) {
    return (
      <span className="timeline-dot is-success">
        <CheckCircle2 size={13} />
      </span>
    );
  }
  if (status === ExecutionStatus.Failed) {
    return (
      <span className="timeline-dot is-failed">
        <AlertCircle size={13} />
      </span>
    );
  }
  if (status === ExecutionStatus.Cancelled) {
    return (
      <span className="timeline-dot is-cancelled">
        <Ban size={13} />
      </span>
    );
  }
  return (
    <span className="timeline-dot is-running">
      <Clock size={13} />
    </span>
  );
}

export function ExecutionDetailPage() {
  const { id } = useParams();
  return <ExecutionDetailView key={id ?? ''} rawId={id} />;
}

function ExecutionDetailView({ rawId }: { rawId?: string }) {
  const executionId = Number(rawId);
  const isValidId = Number.isFinite(executionId) && executionId > 0;
  const navigate = useNavigate();
  const { notify } = useToast();

  const [execution, setExecution] = useState<ExecutionDetailDto | null>(null);
  const [workflowName, setWorkflowName] = useState<string | null>(null);
  const [tab, setTab] = useState<DetailTab>('overview');
  const [loading, setLoading] = useState(isValidId);
  const [error, setError] = useState<string | null>(null);
  const [errorStatus, setErrorStatus] = useState<number | null>(null);
  const [busy, setBusy] = useState(false);
  const [rerunOpen, setRerunOpen] = useState(false);
  const [reloadTick, setReloadTick] = useState(0);

  const loadDetail = useCallback(async () => {
    if (!isValidId) return;
    try {
      const data = await executionApi.get(executionId);
      setExecution(data);
      setError(null);
      setErrorStatus(null);
      workflowApi
        .get(data.workflowId)
        .then((wf) => setWorkflowName(wf.name))
        .catch(() => setWorkflowName(`Workflow #${data.workflowId}`));
    } catch (err) {
      if (err instanceof ApiError) {
        setErrorStatus(err.status);
        setError(err.message);
      } else {
        setError('Failed to load execution detail.');
      }
    } finally {
      setLoading(false);
    }
  }, [isValidId, executionId]);

  const handleReload = () => {
    setLoading(true);
    setError(null);
    setErrorStatus(null);
    setReloadTick((n) => n + 1);
  };

  useEffect(() => {
    if (!isValidId) return;
    let active = true;
    executionApi
      .get(executionId)
      .then((data) => {
        if (!active) return;
        setExecution(data);
        setError(null);
        setErrorStatus(null);
        workflowApi
          .get(data.workflowId)
          .then((wf) => {
            if (active) setWorkflowName(wf.name);
          })
          .catch(() => {
            if (active) setWorkflowName(`Workflow #${data.workflowId}`);
          });
      })
      .catch((err) => {
        if (!active) return;
        if (err instanceof ApiError) {
          setErrorStatus(err.status);
          setError(err.message);
        } else {
          setError('Failed to load execution detail.');
        }
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [isValidId, executionId, reloadTick]);

  const isRunning = execution?.status === ExecutionStatus.Running;

  // Poll every 2s strictly while Running; stop immediately on terminal status or unmount.
  useEffect(() => {
    if (!isRunning) return;
    const timer = window.setInterval(() => {
      void loadDetail();
    }, 2000);
    return () => window.clearInterval(timer);
  }, [isRunning, loadDetail]);

  const handleCancel = async () => {
    if (!execution) return;
    setBusy(true);
    try {
      await executionApi.cancel(execution.id);
      notify('Cancellation requested.', 'info');
      await loadDetail();
    } catch (err) {
      if (err instanceof ApiError) {
        if (err.status === 409) {
          notify(`Cannot cancel: ${err.message}`, 'info');
        } else if (err.status === 403) {
          notify('You do not have permission to cancel this execution.', 'error');
        } else {
          notify(err.message, 'error');
        }
      } else {
        notify('Unable to cancel execution.', 'error');
      }
      await loadDetail();
    } finally {
      setBusy(false);
    }
  };

  const handleRerun = async () => {
    if (!execution) return;
    setBusy(true);
    try {
      const next = await workflowApi.run(execution.workflowId);
      setRerunOpen(false);
      notify(`Started new execution #${next.id}.`, 'info');
      navigate(`/executions/${next.id}`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to re-run workflow.', 'error');
      setRerunOpen(false);
    } finally {
      setBusy(false);
    }
  };

  const copyRawJson = async () => {
    if (!execution) return;
    try {
      await navigator.clipboard.writeText(JSON.stringify(execution, null, 2));
      notify('Raw execution JSON copied.');
    } catch {
      notify('Unable to copy automatically.', 'info');
    }
  };

  if (!isValidId) {
    return (
      <div className="form-stack">
        <ErrorAlert message="Invalid execution ID." />
        <Link to="/executions" className="btn btn-secondary" style={{ alignSelf: 'flex-start' }}>
          <ArrowLeft size={14} />
          <span>Back to Executions</span>
        </Link>
      </div>
    );
  }
  if (loading) return <LoadingState message="Loading execution details..." />;
  if (errorStatus === 403) {
    return <ForbiddenState message={error ?? undefined} backTo="/executions" backLabel="Back to Executions" />;
  }
  if (error || !execution) {
    return (
      <div className="form-stack">
        <ErrorAlert message={error ?? 'Execution not found.'} onRetry={handleReload} />
        <Link to="/executions" className="btn btn-secondary" style={{ alignSelf: 'flex-start' }}>
          <ArrowLeft size={14} />
          <span>Back to Executions</span>
        </Link>
      </div>
    );
  }

  const displayWorkflowName = execution.workflowName ?? workflowName ?? `Workflow #${execution.workflowId}`;

  return (
    <div>
      <div className="page-header" style={{ marginBottom: 14 }}>
        <div>
          <nav className="breadcrumb" aria-label="Breadcrumb">
            <Link to="/executions">Executions</Link>
            <ChevronRight size={13} />
            <span>#{execution.id}</span>
          </nav>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <h1>Execution #{execution.id}</h1>
            <ExecutionStatusBadge status={execution.status} />
          </div>
        </div>

        <div className="actions-row">
          {isRunning ? (
            <button type="button" className="btn btn-danger btn-sm" onClick={() => void handleCancel()} disabled={busy}>
              <StopCircle size={14} />
              <span>Cancel Execution</span>
            </button>
          ) : (
            <button type="button" className="btn btn-view btn-sm" onClick={() => setRerunOpen(true)} disabled={busy}>
              <Play size={14} />
              <span>Run Again</span>
            </button>
          )}
          <Link to="/executions" className="btn btn-secondary btn-sm">
            <ArrowLeft size={14} />
            <span>Back</span>
          </Link>
        </div>
      </div>

      <div className="detail-tabs" role="tablist" aria-label="Execution detail tabs">
        <button
          type="button"
          role="tab"
          aria-selected={tab === 'overview'}
          className={`detail-tab ${tab === 'overview' ? 'active' : ''}`}
          onClick={() => setTab('overview')}
        >
          Overview
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={tab === 'logs'}
          className={`detail-tab ${tab === 'logs' ? 'active' : ''}`}
          onClick={() => setTab('logs')}
        >
          Step Logs ({execution.stepLogs.length})
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={tab === 'raw'}
          className={`detail-tab ${tab === 'raw' ? 'active' : ''}`}
          onClick={() => setTab('raw')}
        >
          Raw Output
        </button>
      </div>

      {tab === 'overview' && (
        <section className="card">
          <div className="detail-overview-grid">
            <div className="meta-list">
              <div className="meta-item">
                <span className="meta-icon">
                  <GitBranch size={15} />
                </span>
                <div>
                  <div className="meta-label">Workflow</div>
                  <Link to={`/workflows/${execution.workflowId}/builder`} className="meta-value">
                    {displayWorkflowName}
                  </Link>
                </div>
              </div>

              <div className="meta-item">
                <span className="meta-icon">
                  <Play size={14} />
                </span>
                <div>
                  <div className="meta-label">Trigger</div>
                  <div className="meta-value">{TRIGGER_TYPE_LABELS[execution.triggerType]}</div>
                </div>
              </div>

              <div className="meta-item">
                <span className="meta-icon">
                  <Clock size={15} />
                </span>
                <div>
                  <div className="meta-label">Started At</div>
                  <div className="meta-value">{formatDateTime(execution.startedAt)}</div>
                </div>
              </div>

              <div className="meta-item">
                <span className="meta-icon">
                  <CheckCircle2 size={15} />
                </span>
                <div>
                  <div className="meta-label">Completed At</div>
                  <div className="meta-value">{formatDateTime(execution.completedAt)}</div>
                </div>
              </div>

              <div className="meta-item">
                <span className="meta-icon">
                  <Timer size={15} />
                </span>
                <div>
                  <div className="meta-label">Duration</div>
                  <div className="meta-value">{formatDuration(execution.startedAt, execution.completedAt)}</div>
                </div>
              </div>
            </div>

            <div>
              <div className="card-header">
                <h2 className="card-title">Steps</h2>
                {execution.status === ExecutionStatus.Success && (
                  <span className="badge badge-success">All steps completed successfully</span>
                )}
                {execution.status === ExecutionStatus.Failed && (
                  <span className="badge badge-danger">{execution.failureReason ?? 'Execution stopped on failure'}</span>
                )}
                {execution.status === ExecutionStatus.Cancelled && (
                  <span className="badge badge-neutral">{execution.failureReason ?? 'Execution was cancelled'}</span>
                )}
                {isRunning && <span className="field-hint">Auto-refreshing every 2s...</span>}
              </div>

              {execution.stepLogs.length === 0 ? (
                <EmptyState
                  title="No step logs recorded"
                  description="This execution has not recorded any step activity yet."
                />
              ) : (
                <div className="step-timeline">
                  {execution.stepLogs.map((log) => (
                    <div key={log.id} className="timeline-item">
                      <div className="timeline-rail">
                        {getTimelineDot(log.status)}
                        <div className="timeline-line" />
                      </div>
                      <div className="timeline-content">
                        <div className="timeline-title">
                          <span>
                            Step {log.order + 1} – {ACTION_TYPE_LABELS[log.actionType]}
                          </span>
                          <ExecutionStatusBadge status={log.status} />
                        </div>
                        <div className="timeline-sub">
                          {formatDuration(log.startedAt, log.completedAt)} · {log.attemptCount} attempt
                          {log.attemptCount === 1 ? '' : 's'}
                        </div>
                        {log.errorMessage && (
                          <div className="alert alert-danger" style={{ marginTop: 8, padding: '8px 11px' }}>
                            {log.errorMessage}
                          </div>
                        )}
                        {log.output && !log.errorMessage && (
                          <div className="timeline-sub" style={{ marginTop: 4, fontFamily: 'ui-monospace, monospace' }}>
                            {log.output.length > 140 ? `${log.output.slice(0, 140)}…` : log.output}
                          </div>
                        )}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </div>
        </section>
      )}

      {tab === 'logs' && (
        <section className="card">
          <div className="card-header">
            <h2 className="card-title">Step Execution Logs</h2>
            {isRunning && <span className="field-hint">Auto-refreshing every 2s...</span>}
          </div>

          {execution.stepLogs.length === 0 ? (
            <EmptyState title="No step logs recorded" description="No step activity has been persisted yet." />
          ) : (
            <div className="form-stack">
              {execution.stepLogs.map((log) => (
                <div key={log.id} className="log-card">
                  <div className="canvas-node-head" style={{ flexWrap: 'wrap' }}>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
                      <strong>
                        Step {log.order + 1}: {ACTION_TYPE_LABELS[log.actionType]}
                      </strong>
                      <ExecutionStatusBadge status={log.status} />
                      <span className="field-hint">Attempts: {log.attemptCount}</span>
                    </div>
                    <span className="field-hint">
                      {formatDateTime(log.startedAt)} · {formatDuration(log.startedAt, log.completedAt)}
                    </span>
                  </div>

                  {log.errorMessage && (
                    <div className="alert alert-danger" style={{ marginTop: 10 }}>
                      {log.errorMessage}
                    </div>
                  )}

                  {log.output && (
                    <div style={{ marginTop: 10 }}>
                      <div className="field-hint" style={{ marginBottom: 4 }}>
                        Output (sanitized, max 2000 chars):
                      </div>
                      <pre className="mono-box">{log.output}</pre>
                    </div>
                  )}

                  {log.outputJson && (
                    <div style={{ marginTop: 10 }}>
                      <div className="field-hint" style={{ marginBottom: 4 }}>
                        Structured Output JSON (max 4000 chars):
                      </div>
                      <pre className="mono-box">{log.outputJson}</pre>
                    </div>
                  )}
                </div>
              ))}
            </div>
          )}
        </section>
      )}

      {tab === 'raw' && (
        <section className="card">
          <div className="card-header">
            <h2 className="card-title">Raw Execution Payload</h2>
            <button type="button" className="btn btn-secondary btn-sm" onClick={() => void copyRawJson()}>
              <Copy size={14} />
              <span>Copy JSON</span>
            </button>
          </div>
          <pre className="mono-box" style={{ maxHeight: 520 }}>
            {JSON.stringify(execution, null, 2)}
          </pre>
        </section>
      )}

      {rerunOpen && (
        <ConfirmModal
          title="Re-run workflow?"
          message="Re-running executes all steps from the beginning and may produce duplicate side effects (such as sending another email or calling an external API again). Do you want to continue?"
          confirmLabel="Run Again"
          busy={busy}
          onConfirm={() => void handleRerun()}
          onCancel={() => setRerunOpen(false)}
        />
      )}
    </div>
  );
}
