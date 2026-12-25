import { ArrowRight, Plus, RefreshCw } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  EmptyState,
  ErrorAlert,
  ExecutionStatusBadge,
  LoadingState,
} from '../components/UiStates';
import { ApiError } from '../services/apiClient';
import { workflowApi } from '../services/workflowApi';
import {
  TRIGGER_TYPE_LABELS,
  formatDateTime,
  formatDuration,
  type DashboardSummaryDto,
} from '../types/api';

export function DashboardPage() {
  const [summary, setSummary] = useState<DashboardSummaryDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const loadSummary = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const data = await workflowApi.getDashboardSummary();
      setSummary(data);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to load dashboard summary.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadSummary();
  }, [loadSummary]);

  if (loading) return <LoadingState message="Loading dashboard..." />;
  if (error || !summary) {
    return <ErrorAlert message={error ?? 'No dashboard data available.'} onRetry={() => void loadSummary()} />;
  }

  return (
    <div>
      <div className="page-header">
        <div>
          <h1>Overview</h1>
          <p className="page-subtitle">Real-time metrics for workflows you have access to.</p>
        </div>
        <div className="actions-row">
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => void loadSummary()}>
            <RefreshCw size={14} />
            <span>Refresh</span>
          </button>
          <Link to="/workflows" className="btn btn-primary btn-sm">
            <Plus size={14} />
            <span>Manage Workflows</span>
          </Link>
        </div>
      </div>

      <div className="kpi-grid">
        <div className="kpi-card">
          <span className="kpi-label">Total Workflows</span>
          <span className="kpi-value">{summary.totalWorkflows}</span>
          <span className="kpi-meta">{summary.draftWorkflows} draft</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Active Workflows</span>
          <span className="kpi-value" style={{ color: 'var(--success)' }}>
            {summary.activeWorkflows}
          </span>
          <span className="kpi-meta">Eligible to execute</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Inactive Workflows</span>
          <span className="kpi-value" style={{ color: 'var(--text-muted)' }}>
            {summary.inactiveWorkflows}
          </span>
          <span className="kpi-meta">Paused schedules</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Total Executions</span>
          <span className="kpi-value">{summary.totalExecutions}</span>
          <span className="kpi-meta">{summary.runningExecutions} running</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Success</span>
          <span className="kpi-value" style={{ color: 'var(--success)' }}>
            {summary.successExecutions}
          </span>
          <span className="kpi-meta">Completed cleanly</span>
        </div>
        <div className="kpi-card">
          <span className="kpi-label">Failed</span>
          <span className="kpi-value" style={{ color: 'var(--danger)' }}>
            {summary.failedExecutions}
          </span>
          <span className="kpi-meta">{summary.cancelledExecutions} cancelled</span>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Recent Executions</h2>
          <Link to="/executions" className="btn btn-ghost btn-sm">
            <span>View all</span>
            <ArrowRight size={14} />
          </Link>
        </div>

        {summary.recentExecutions.length === 0 ? (
          <EmptyState
            title="No executions yet"
            description="Create and run an active workflow to see execution history here."
            action={
              <Link to="/workflows" className="btn btn-primary btn-sm">
                Go to Workflows
              </Link>
            }
          />
        ) : (
          <div className="table-wrap" style={{ border: 'none' }}>
            <table className="table">
              <thead>
                <tr>
                  <th>ID</th>
                  <th>Workflow</th>
                  <th>Trigger</th>
                  <th>Status</th>
                  <th>Started</th>
                  <th>Duration</th>
                  <th />
                </tr>
              </thead>
              <tbody>
                {summary.recentExecutions.map((exec) => (
                  <tr key={exec.id}>
                    <td>#{exec.id}</td>
                    <td>
                      <Link to={`/workflows/${exec.workflowId}/builder`}>{exec.workflowName}</Link>
                    </td>
                    <td>{TRIGGER_TYPE_LABELS[exec.triggerType]}</td>
                    <td>
                      <ExecutionStatusBadge status={exec.status} />
                    </td>
                    <td>{formatDateTime(exec.startedAt)}</td>
                    <td>{formatDuration(exec.startedAt, exec.completedAt)}</td>
                    <td style={{ textAlign: 'right' }}>
                      <Link to={`/executions/${exec.id}`} className="btn btn-secondary btn-sm">
                        Details
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}
