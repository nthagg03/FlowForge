import { AlertCircle, CheckCircle2, Info, ShieldAlert, X } from 'lucide-react';
import { createContext, useCallback, useContext, useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import {
  EXECUTION_STATUS_LABELS,
  ExecutionStatus,
  WORKFLOW_STATUS_LABELS,
  WorkflowStatus,
} from '../types/api';

export function LoadingState({ message = 'Loading...' }: { message?: string }) {
  return (
    <div className="center-state">
      <div className="spinner" aria-hidden="true" />
      <span>{message}</span>
    </div>
  );
}

export function EmptyState({
  title,
  description,
  action,
}: {
  title: string;
  description?: string;
  action?: ReactNode;
}) {
  return (
    <div className="center-state card">
      <strong style={{ color: 'var(--text)', fontSize: 15 }}>{title}</strong>
      {description && <span>{description}</span>}
      {action && <div style={{ marginTop: 8 }}>{action}</div>}
    </div>
  );
}

export function ErrorAlert({ message, onRetry }: { message: string; onRetry?: () => void }) {
  return (
    <div className="alert alert-danger" role="alert" style={{ justifyContent: 'space-between', alignItems: 'center' }}>
      <span style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
        <AlertCircle size={16} />
        <span>{message}</span>
      </span>
      {onRetry && (
        <button type="button" className="btn btn-sm btn-secondary" onClick={onRetry}>
          Retry
        </button>
      )}
    </div>
  );
}

export function ForbiddenState({
  message = 'You do not have permission to view this resource.',
  backTo = '/workflows',
  backLabel = 'Back to Workflows',
}: {
  message?: string;
  backTo?: string;
  backLabel?: string;
}) {
  return (
    <div className="center-state card" style={{ maxWidth: 520, margin: '40px auto' }}>
      <span
        style={{
          width: 48,
          height: 48,
          borderRadius: 999,
          display: 'grid',
          placeItems: 'center',
          background: 'var(--danger-bg)',
          color: 'var(--danger-text)',
        }}
        aria-hidden="true"
      >
        <ShieldAlert size={24} />
      </span>
      <h2 style={{ margin: '4px 0 0', fontSize: 18, color: 'var(--text)' }}>403 — Access Denied</h2>
      <span>{message}</span>
      <div className="actions-row" style={{ marginTop: 10 }}>
        <Link to={backTo} className="btn btn-primary btn-sm">
          {backLabel}
        </Link>
        <Link to="/" className="btn btn-secondary btn-sm">
          Dashboard
        </Link>
      </div>
    </div>
  );
}

export function WorkflowStatusBadge({ status }: { status: WorkflowStatus }) {
  const cls =
    status === WorkflowStatus.Active
      ? 'badge-success'
      : status === WorkflowStatus.Inactive
        ? 'badge-neutral'
        : 'badge-warning';
  return <span className={`badge ${cls}`}>{WORKFLOW_STATUS_LABELS[status] ?? 'Unknown'}</span>;
}

export function ExecutionStatusBadge({ status }: { status: ExecutionStatus }) {
  const cls =
    status === ExecutionStatus.Success
      ? 'badge-success'
      : status === ExecutionStatus.Failed
        ? 'badge-danger'
        : status === ExecutionStatus.Cancelled
          ? 'badge-neutral'
          : 'badge-info';
  return (
    <span className={`badge ${cls}`}>
      {status === ExecutionStatus.Running && <span className="spinner spinner-sm" aria-hidden="true" />}
      {EXECUTION_STATUS_LABELS[status] ?? 'Unknown'}
    </span>
  );
}

export function ConfirmModal({
  title,
  message,
  confirmLabel = 'Confirm',
  danger = false,
  busy = false,
  onConfirm,
  onCancel,
}: {
  title: string;
  message: string;
  confirmLabel?: string;
  danger?: boolean;
  busy?: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  return (
    <div className="modal-backdrop" role="dialog" aria-modal="true" aria-labelledby="confirm-title">
      <div className="modal" style={{ maxWidth: 440 }}>
        <div className="modal-header">
          <h2 id="confirm-title">{title}</h2>
          <button type="button" className="btn btn-ghost btn-icon" onClick={onCancel} aria-label="Close">
            <X size={18} />
          </button>
        </div>
        <p style={{ margin: 0, color: 'var(--text-muted)' }}>{message}</p>
        <div className="modal-footer">
          <button type="button" className="btn btn-secondary" onClick={onCancel} disabled={busy}>
            Cancel
          </button>
          <button
            type="button"
            className={`btn ${danger ? 'btn-danger' : 'btn-primary'}`}
            onClick={onConfirm}
            disabled={busy}
          >
            {busy ? 'Working...' : confirmLabel}
          </button>
        </div>
      </div>
    </div>
  );
}

interface ToastItem {
  id: number;
  kind: 'success' | 'error' | 'info';
  message: string;
}

interface ToastContextValue {
  notify: (message: string, kind?: ToastItem['kind']) => void;
}

const ToastContext = createContext<ToastContextValue | null>(null);

export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<ToastItem[]>([]);

  const dismiss = useCallback((id: number) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  const notify = useCallback((message: string, kind: ToastItem['kind'] = 'success') => {
    const id = Date.now() + Math.floor(Math.random() * 1000);
    setToasts((prev) => [...prev, { id, kind, message }]);
    window.setTimeout(() => dismiss(id), 4500);
  }, [dismiss]);

  return (
    <ToastContext.Provider value={{ notify }}>
      {children}
      <div className="toast-container" aria-live="polite">
        {toasts.map((toast) => (
          <div key={toast.id} className={`toast toast-${toast.kind}`}>
            {toast.kind === 'success' && <CheckCircle2 size={16} color="var(--success)" />}
            {toast.kind === 'error' && <AlertCircle size={16} color="var(--danger)" />}
            {toast.kind === 'info' && <Info size={16} color="var(--info)" />}
            <span style={{ flex: 1 }}>{toast.message}</span>
            <button
              type="button"
              className="btn btn-ghost btn-icon"
              onClick={() => dismiss(toast.id)}
              aria-label="Dismiss notification"
            >
              <X size={14} />
            </button>
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}

export function useToast(): ToastContextValue {
  const ctx = useContext(ToastContext);
  if (!ctx) throw new Error('useToast must be used within ToastProvider');
  return ctx;
}
