import {
  AlertCircle,
  ArrowRight,
  Ban,
  CheckCircle2,
  Clock,
  GitBranch,
  Play,
  RefreshCw,
} from 'lucide-react';
import { useEffect, useState } from 'react';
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
  ExecutionStatus,
  formatDateTime,
  formatRelativeTime,
  type DashboardSummaryDto,
} from '../types/api';

function ExecutionDonut({
  success,
  failed,
  cancelled,
  running,
}: {
  success: number;
  failed: number;
  cancelled: number;
  running: number;
}) {
  const total = success + failed + cancelled + running;
  const completed = success + failed + cancelled;
  const successRate = completed > 0 ? ((success / completed) * 100).toFixed(1) : '0.0';

  const size = 172;
  const stroke = 18;
  const radius = (size - stroke) / 2;
  const circumference = 2 * Math.PI * radius;

  const segments = [
    { label: 'Success', count: success, color: '#10b981' },
    { label: 'Failed', count: failed, color: '#ef4444' },
    { label: 'Cancelled', count: cancelled, color: '#94a3b8' },
    ...(running > 0 ? [{ label: 'Running', count: running, color: '#6366f1' }] : []),
  ];

  let accumulated = 0;

  return (
    <div className="donut-layout">
      <div className="donut-wrap">
        <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`} aria-label={`Success rate ${successRate}%`}>
          <circle
            cx={size / 2}
            cy={size / 2}
            r={radius}
            fill="none"
            stroke="var(--border-soft)"
            strokeWidth={stroke}
          />
          {total > 0 &&
            segments.map((seg) => {
              if (seg.count <= 0) return null;
              const length = (seg.count / total) * circumference;
              const offset = -accumulated;
              accumulated += length;
              return (
                <circle
                  key={seg.label}
                  cx={size / 2}
                  cy={size / 2}
                  r={radius}
                  fill="none"
                  stroke={seg.color}
                  strokeWidth={stroke}
                  strokeDasharray={`${length} ${circumference}`}
                  strokeDashoffset={offset}
                  transform={`rotate(-90 ${size / 2} ${size / 2})`}
                />
              );
            })}
        </svg>
        <div className="donut-center">
          <span className="donut-rate">{total > 0 ? `${successRate}%` : '—'}</span>
          <span className="donut-caption">Success Rate</span>
        </div>
      </div>

      <div className="donut-legend">
        {segments.map((seg) => (
          <div key={seg.label} className="legend-row">
            <span className="legend-label">
              <span className="legend-dot" style={{ background: seg.color }} />
              {seg.label}
            </span>
            <span className="legend-value">{seg.count}</span>
          </div>
        ))}
      </div>
    </div>
  );
}

function getRecentIcon(status: ExecutionStatus) {
  if (status === ExecutionStatus.Success) {
    return (
      <span className="recent-status-icon is-success">
        <CheckCircle2 size={15} />
      </span>
    );
  }
  if (status === ExecutionStatus.Failed) {
    return (
      <span className="recent-status-icon is-failed">
        <AlertCircle size={15} />
      </span>
    );
  }
  if (status === ExecutionStatus.Cancelled) {
    return (
      <span className="recent-status-icon is-cancelled">
        <Ban size={15} />
      </span>
    );
  }
  return (
    <span className="recent-status-icon is-running">
      <Clock size={15} />
    </span>
  );
}

export function DashboardPage() {
  const [summary, setSummary] = useState<DashboardSummaryDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [reloadTick, setReloadTick] = useState(0);

  const handleRefresh = () => {
    setLoading(true);
    setError(null);
    setReloadTick((n) => n + 1);
  };

  useEffect(() => {
    let active = true;
    workflowApi
      .getDashboardSummary()
      .then((data) => {
        if (!active) return;
        setSummary(data);
        setError(null);
      })
      .catch((err) => {
        if (!active) return;
        setError(err instanceof ApiError ? err.message : 'Failed to load dashboard summary.');
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [reloadTick]);

  if (loading) return <LoadingState message="Loading dashboard..." />;
  if (error || !summary) {
    return <ErrorAlert message={error ?? 'No dashboard data available.'} onRetry={handleRefresh} />;
  }

  return (
    <div>
      <div className="page-header">
        <div>
          <h1>Dashboard</h1>
          <p className="page-subtitle">Overview of your workflows and executions</p>
        </div>
        <button type="button" className="btn btn-secondary btn-sm" onClick={handleRefresh}>
          <RefreshCw size={14} />
          <span>Refresh</span>
        </button>
      </div>

      <div className="kpi-grid-4">
        <div className="kpi-tinted kpi-card-lavender">
          <span className="kpi-icon-badge">
            <GitBranch size={17} />
          </span>
          <div>
            <div className="kpi-number">{summary.totalWorkflows}</div>
            <div className="kpi-name">Total Workflows</div>
          </div>
          <span className="kpi-footnote">
            {summary.draftWorkflows} draft · {summary.inactiveWorkflows} inactive
          </span>
        </div>

        <div className="kpi-tinted kpi-card-mint">
          <span className="kpi-icon-badge">
            <Play size={16} fill="currentColor" />
          </span>
          <div>
            <div className="kpi-number">{summary.activeWorkflows}</div>
            <div className="kpi-name">Active Workflows</div>
          </div>
          <span className="kpi-footnote">Ready for triggers</span>
        </div>

        <div className="kpi-tinted kpi-card-sky">
          <span className="kpi-icon-badge">
            <CheckCircle2 size={17} />
          </span>
          <div>
            <div className="kpi-number">{summary.totalExecutions}</div>
            <div className="kpi-name">Total Executions</div>
          </div>
          <span className="kpi-footnote">
            {summary.runningExecutions > 0 ? `${summary.runningExecutions} running now` : `${summary.successExecutions} succeeded`}
          </span>
        </div>

        <div className="kpi-tinted kpi-card-rose">
          <span className="kpi-icon-badge">
            <AlertCircle size={17} />
          </span>
          <div>
            <div className="kpi-number">{summary.failedExecutions}</div>
            <div className="kpi-name">Failed Executions</div>
          </div>
          <span className="kpi-footnote">{summary.cancelledExecutions} cancelled</span>
        </div>
      </div>

      <div className="dashboard-grid">
        <section className="card">
          <div className="card-header">
            <h2 className="card-title">Execution Overview</h2>
          </div>
          <ExecutionDonut
            success={summary.successExecutions}
            failed={summary.failedExecutions}
            cancelled={summary.cancelledExecutions}
            running={summary.runningExecutions}
          />
        </section>

        <section className="card">
          <div className="card-header">
            <h2 className="card-title">Recent Executions</h2>
            <Link to="/executions" className="btn btn-ghost btn-sm" style={{ color: 'var(--primary-text)' }}>
              <span>View all</span>
              <ArrowRight size={14} />
            </Link>
          </div>

          {summary.recentExecutions.length === 0 ? (
            <EmptyState
              title="No executions yet"
              description="Run an active workflow to see recent executions here."
              action={
                <Link to="/workflows" className="btn btn-primary btn-sm">
                  Go to Workflows
                </Link>
              }
            />
          ) : (
            <div className="recent-list">
              {summary.recentExecutions.slice(0, 6).map((exec) => (
                <Link key={exec.id} to={`/executions/${exec.id}`} className="recent-row">
                  {getRecentIcon(exec.status)}
                  <span className="recent-name">{exec.workflowName}</span>
                  <span className="recent-time" title={formatDateTime(exec.startedAt)}>
                    {formatRelativeTime(exec.startedAt)}
                  </span>
                  <ExecutionStatusBadge status={exec.status} />
                </Link>
              ))}
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
