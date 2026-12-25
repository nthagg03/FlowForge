import { ArrowLeft, Play, RefreshCw, StopCircle } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  ConfirmModal,
  EmptyState,
  ErrorAlert,
  ExecutionStatusBadge,
  LoadingState,
  useToast,
} from '../components/UiStates';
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

export function ExecutionDetailPage() {
  const { id } = useParams();
  const executionId = Number(id);
  const navigate = useNavigate();
  const { notify } = useToast();

  const [execution, setExecution] = useState<ExecutionDetailDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [rerunOpen, setRerunOpen] = useState(false);

  const loadDetail = useCallback(async () => {
    if (!Number.isFinite(executionId) || executionId <= 0) {
      setError('Invalid execution ID.');
      setLoading(false);
      return;
    }

    setError(null);
    try {
      const data = await executionApi.get(executionId);
      setExecution(data);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to load execution detail.');
    } finally {
      setLoading(false);
    }
  }, [executionId]);

  useEffect(() => {
    setLoading(true);
    void loadDetail();
  }, [loadDetail]);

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

  if (loading) return <LoadingState message="Loading execution details..." />;
  if (error || !execution) {
    return (
      <div className="form-stack">
        <ErrorAlert message={error ?? 'Execution not found.'} onRetry={() => void loadDetail()} />
        <Link to="/executions" className="btn btn-secondary" style={{ alignSelf: 'flex-start' }}>
          <ArrowLeft size={14} />
          <span>Back to Executions</span>
        </Link>
      </div>
    );
  }

  return (
    <div>
      <div className="page-header">
        <div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <Link to="/executions" className="btn btn-ghost btn-icon btn-sm" aria-label="Back to executions">
              <ArrowLeft size={16} />
            </Link>
            <h1>Execution #{execution.id}</h1>
            <ExecutionStatusBadge status={execution.status} />
          </div>
          <p className="page-subtitle">
            Workflow:{' '}
            <Link to={`/workflows/${execution.workflowId}/builder`}>#{execution.workflowId}</Link> · Trigger:{' '}
            {TRIGGER_TYPE_LABELS[execution.triggerType]}
          </p>
        </div>

        <div className="actions-row">
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => void loadDetail()}>
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
          {isRunning ? (
            <button type="button" className="btn btn-danger btn-sm" onClick={() => void handleCancel()} disabled={busy}>
              <StopCircle size={14} />
              <span>Cancel Execution</span>
            </button>
          ) : (
            <button type="button" className="btn btn-primary btn-sm" onClick={() => setRerunOpen(true)} disabled={busy}>
              <Play size={14} />
              <span>Re-run Workflow</span>
            </button>
          )}
        </div>
      </div>

      <div className="kpi-grid">
        <div className="kpi-card">
          <span className="kpi-label">Started At</span>
          <span style={{ fontSize: 15, fontWeight: 600 }}>{formatDateTime(execution.startedAt)}</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Completed At</span>
          <span style={{ fontSize: 15, fontWeight: 600 }}>{formatDateTime(execution.completedAt)}</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Duration</span>
          <span style={{ fontSize: 15, fontWeight: 600 }}>{formatDuration(execution.startedAt, execution.completedAt)}</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Steps Recorded</span>
          <span style={{ fontSize: 22, fontWeight: 700 }}>{execution.stepLogs.length}</span>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Step Execution Logs</h2>
          {isRunning && <span className="field-hint">Auto-refreshing every 2s...</span>}
        </div>

        {execution.stepLogs.length === 0 ? (
          <EmptyState
            title="No step logs recorded"
            description="This execution has not recorded any step activity yet."
          />
        ) : (
          <div className="form-stack">
            {execution.stepLogs.map((log) => (
              <div key={log.id} className="trigger-item">
                <div className="node-top">
                  <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
                    <strong>
                      Step {log.order + 1}: {ACTION_TYPE_LABELS[log.actionType]}
                    </strong>
                    <ExecutionStatusBadge status={log.status} />
                    <span className="field-hint">Attempts: {log.attemptCount}</span>
                  </div>
                  <span className="field-hint">
                    {formatDuration(log.startedAt, log.completedAt)}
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
                      Output (sanitized, truncated to 2000 chars):
                    </div>
                    <pre className="mono-box">{log.output}</pre>
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </div>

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
