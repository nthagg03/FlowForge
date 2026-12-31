import {
  ChevronLeft,
  ChevronRight,
  Clock,
  GitBranch,
  Pencil,
  Play,
  Plus,
  Power,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import {
  ConfirmModal,
  EmptyState,
  ErrorAlert,
  LoadingState,
  WorkflowStatusBadge,
} from '../components/UiStates';
import { useToast } from '../components/useToast';
import { useAuth } from '../features/auth/useAuth';
import { ApiError } from '../services/apiClient';
import { workflowApi } from '../services/workflowApi';
import {
  WorkflowStatus,
  formatShortDate,
  type WorkflowResponseDto,
} from '../types/api';

const PAGE_SIZE = 8;

export function WorkflowsPage() {
  const { user } = useAuth();
  const { notify } = useToast();
  const navigate = useNavigate();

  const [workflows, setWorkflows] = useState<WorkflowResponseDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState<'all' | WorkflowStatus>('all');
  const [ownerScope, setOwnerScope] = useState<'all' | 'mine'>('all');
  const [page, setPage] = useState(1);

  const [createOpen, setCreateOpen] = useState(false);
  const [newName, setNewName] = useState('');
  const [renameTarget, setRenameTarget] = useState<WorkflowResponseDto | null>(null);
  const [renameValue, setRenameValue] = useState('');
  const [deleteTarget, setDeleteTarget] = useState<WorkflowResponseDto | null>(null);
  const [busyId, setBusyId] = useState<number | null>(null);
  const [modalBusy, setModalBusy] = useState(false);
  const [reloadTick, setReloadTick] = useState(0);

  const handleRefresh = () => {
    setLoading(true);
    setError(null);
    setReloadTick((n) => n + 1);
  };

  useEffect(() => {
    let active = true;
    workflowApi
      .list()
      .then((data) => {
        if (!active) return;
        setWorkflows(data);
        setError(null);
      })
      .catch((err) => {
        if (!active) return;
        setError(err instanceof ApiError ? err.message : 'Failed to load workflows.');
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [reloadTick]);

  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    return workflows.filter((wf) => {
      if (user?.isAdmin && ownerScope === 'mine' && wf.userId !== user.userId) return false;
      if (statusFilter !== 'all' && wf.status !== statusFilter) return false;
      if (query && !wf.name.toLowerCase().includes(query)) return false;
      return true;
    });
  }, [workflows, search, statusFilter, ownerScope, user]);

  const totalPages = Math.max(1, Math.ceil(filtered.length / PAGE_SIZE));
  const safePage = Math.min(page, totalPages);
  const pageItems = filtered.slice((safePage - 1) * PAGE_SIZE, safePage * PAGE_SIZE);
  const pageNumbers = Array.from({ length: totalPages }, (_, idx) => idx + 1);

  const handleCreate = async (event: FormEvent) => {
    event.preventDefault();
    const name = newName.trim();
    if (!name) {
      notify('Workflow name is required.', 'error');
      return;
    }

    setModalBusy(true);
    try {
      const created = await workflowApi.create(name);
      setWorkflows((prev) => [created, ...prev]);
      setCreateOpen(false);
      setNewName('');
      notify(`Created workflow "${created.name}".`);
      navigate(`/workflows/${created.id}/builder`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to create workflow.', 'error');
    } finally {
      setModalBusy(false);
    }
  };

  const handleRename = async (event: FormEvent) => {
    event.preventDefault();
    if (!renameTarget) return;
    const name = renameValue.trim();
    if (!name) {
      notify('Workflow name is required.', 'error');
      return;
    }

    setModalBusy(true);
    try {
      const updated = await workflowApi.update(renameTarget.id, name, renameTarget.status);
      setWorkflows((prev) => prev.map((w) => (w.id === updated.id ? updated : w)));
      setRenameTarget(null);
      notify(`Renamed workflow to "${updated.name}".`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to rename workflow.', 'error');
    } finally {
      setModalBusy(false);
    }
  };

  const handleToggleStatus = async (wf: WorkflowResponseDto) => {
    const nextStatus = wf.status === WorkflowStatus.Active ? WorkflowStatus.Inactive : WorkflowStatus.Active;
    setBusyId(wf.id);
    try {
      const updated = await workflowApi.update(wf.id, wf.name, nextStatus);
      setWorkflows((prev) => prev.map((w) => (w.id === updated.id ? updated : w)));
      notify(`Workflow "${updated.name}" is now ${nextStatus === WorkflowStatus.Active ? 'Active' : 'Inactive'}.`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to update workflow status.', 'error');
    } finally {
      setBusyId(null);
    }
  };

  const handleRun = async (wf: WorkflowResponseDto) => {
    setBusyId(wf.id);
    try {
      const execution = await workflowApi.run(wf.id);
      notify(`Workflow finished with execution #${execution.id}.`, 'info');
      navigate(`/executions/${execution.id}`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to run workflow.', 'error');
    } finally {
      setBusyId(null);
    }
  };

  const handleDelete = async () => {
    if (!deleteTarget) return;
    setModalBusy(true);
    try {
      await workflowApi.remove(deleteTarget.id);
      setWorkflows((prev) => prev.filter((w) => w.id !== deleteTarget.id));
      notify(`Deleted workflow "${deleteTarget.name}".`);
      setDeleteTarget(null);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to delete workflow.', 'error');
    } finally {
      setModalBusy(false);
    }
  };

  if (loading) return <LoadingState message="Loading workflows..." />;
  if (error) return <ErrorAlert message={error} onRetry={handleRefresh} />;

  return (
    <div>
      <div className="page-header">
        <div>
          <h1>Workflows</h1>
          <p className="page-subtitle">Manage and organize your workflows</p>
        </div>
        <button type="button" className="btn btn-primary" onClick={() => setCreateOpen(true)}>
          <Plus size={16} />
          <span>New Workflow</span>
        </button>
      </div>

      <div className="card card-flush">
        <div className="table-toolbar">
          <div className="input-icon-wrap search-grow">
            <span className="input-icon-left">
              <Search size={16} />
            </span>
            <input
              id="wf-search"
              className="input input-with-icon"
              aria-label="Search workflows"
              placeholder="Search workflows..."
              value={search}
              onChange={(e) => {
                setSearch(e.target.value);
                setPage(1);
              }}
            />
          </div>
          <select
            id="wf-status"
            className="select"
            aria-label="Filter by status"
            value={statusFilter}
            onChange={(e) => {
              const val = e.target.value;
              setStatusFilter(val === 'all' ? 'all' : (Number(val) as WorkflowStatus));
              setPage(1);
            }}
          >
            <option value="all">All Status</option>
            <option value={WorkflowStatus.Active}>Active</option>
            <option value={WorkflowStatus.Draft}>Draft</option>
            <option value={WorkflowStatus.Inactive}>Inactive</option>
          </select>
          {user?.isAdmin && (
            <select
              id="wf-scope"
              className="select"
              aria-label="Filter by owner"
              value={ownerScope}
              onChange={(e) => {
                setOwnerScope(e.target.value as 'all' | 'mine');
                setPage(1);
              }}
            >
              <option value="all">All Users</option>
              <option value="mine">My Workflows</option>
            </select>
          )}
        </div>

        {pageItems.length === 0 ? (
          <div style={{ padding: 24 }}>
            <EmptyState
              title="No workflows found"
              description={
                workflows.length === 0
                  ? 'Create your first workflow to start automating tasks.'
                  : 'Try adjusting your search or status filter.'
              }
              action={
                workflows.length === 0 ? (
                  <button type="button" className="btn btn-primary" onClick={() => setCreateOpen(true)}>
                    <Plus size={16} />
                    <span>New Workflow</span>
                  </button>
                ) : undefined
              }
            />
          </div>
        ) : (
          <>
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>Name</th>
                    <th>Status</th>
                    {user?.isAdmin && <th>Owner</th>}
                    <th>Created At</th>
                    <th style={{ textAlign: 'right' }}>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {pageItems.map((wf) => (
                    <tr key={wf.id}>
                      <td>
                        <div className="wf-name-cell">
                          <span className="wf-row-icon" aria-hidden="true">
                            <GitBranch size={16} />
                          </span>
                          <div>
                            <Link to={`/workflows/${wf.id}/builder`} className="wf-row-title">
                              {wf.name}
                            </Link>
                            <span className="field-hint">ID #{wf.id}</span>
                          </div>
                        </div>
                      </td>
                      <td>
                        <WorkflowStatusBadge status={wf.status} />
                      </td>
                      {user?.isAdmin && <td>{wf.ownerEmail ?? `User #${wf.userId}`}</td>}
                      <td>{formatShortDate(wf.createdAt)}</td>
                      <td>
                        <div className="actions-row" style={{ justifyContent: 'flex-end', gap: 4 }}>
                          <button
                            type="button"
                            className="btn btn-ghost btn-icon btn-sm"
                            disabled={busyId === wf.id || wf.status !== WorkflowStatus.Active}
                            title={wf.status === WorkflowStatus.Active ? 'Run workflow' : 'Activate workflow first'}
                            aria-label="Run workflow"
                            onClick={() => void handleRun(wf)}
                          >
                            <Play size={15} />
                          </button>
                          <Link
                            to={`/workflows/${wf.id}/builder`}
                            className="btn btn-ghost btn-icon btn-sm"
                            title="Open in Builder"
                            aria-label="Open in Builder"
                          >
                            <Pencil size={15} />
                          </Link>
                          <Link
                            to={`/workflows/${wf.id}/executions`}
                            className="btn btn-ghost btn-icon btn-sm"
                            title="View executions"
                            aria-label="View workflow executions"
                          >
                            <Clock size={15} />
                          </Link>
                          <button
                            type="button"
                            className="btn btn-ghost btn-icon btn-sm"
                            disabled={busyId === wf.id}
                            title={wf.status === WorkflowStatus.Active ? 'Deactivate' : 'Activate'}
                            aria-label={wf.status === WorkflowStatus.Active ? 'Deactivate workflow' : 'Activate workflow'}
                            onClick={() => void handleToggleStatus(wf)}
                          >
                            <Power size={15} color={wf.status === WorkflowStatus.Active ? 'var(--success)' : 'var(--text-muted)'} />
                          </button>
                          <button
                            type="button"
                            className="btn btn-ghost btn-sm"
                            style={{ fontSize: 12 }}
                            onClick={() => {
                              setRenameTarget(wf);
                              setRenameValue(wf.name);
                            }}
                          >
                            Rename
                          </button>
                          <button
                            type="button"
                            className="btn btn-ghost btn-icon btn-sm"
                            style={{ color: 'var(--danger-text)' }}
                            title="Delete"
                            aria-label="Delete workflow"
                            onClick={() => setDeleteTarget(wf)}
                          >
                            <Trash2 size={15} />
                          </button>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <div className="table-footer">
              <span>
                Showing {(safePage - 1) * PAGE_SIZE + 1}–{Math.min(safePage * PAGE_SIZE, filtered.length)} of{' '}
                {filtered.length} workflows
              </span>
              <div className="page-buttons">
                <button
                  type="button"
                  className="page-btn"
                  disabled={safePage <= 1}
                  aria-label="Previous page"
                  onClick={() => setPage((p) => Math.max(1, p - 1))}
                >
                  <ChevronLeft size={15} />
                </button>
                {pageNumbers.map((num) => (
                  <button
                    key={num}
                    type="button"
                    className={`page-btn ${num === safePage ? 'active' : ''}`}
                    onClick={() => setPage(num)}
                  >
                    {num}
                  </button>
                ))}
                <button
                  type="button"
                  className="page-btn"
                  disabled={safePage >= totalPages}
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

      {createOpen && (
        <div className="modal-backdrop" role="dialog" aria-modal="true" aria-labelledby="create-wf-title">
          <div className="modal" style={{ maxWidth: 460 }}>
            <div className="modal-header">
              <h2 id="create-wf-title">New Workflow</h2>
              <button type="button" className="btn btn-ghost btn-icon" onClick={() => setCreateOpen(false)} aria-label="Close">
                <X size={18} />
              </button>
            </div>
            <form className="form-stack" onSubmit={(e) => void handleCreate(e)}>
              <div className="form-field">
                <label htmlFor="new-wf-name">Workflow Name</label>
                <input
                  id="new-wf-name"
                  className="input"
                  maxLength={200}
                  placeholder="e.g. Daily Email Report"
                  value={newName}
                  onChange={(e) => setNewName(e.target.value)}
                  autoFocus
                  required
                />
              </div>
              <div className="modal-footer">
                <button type="button" className="btn btn-secondary" onClick={() => setCreateOpen(false)} disabled={modalBusy}>
                  Cancel
                </button>
                <button type="submit" className="btn btn-primary" disabled={modalBusy}>
                  {modalBusy ? 'Creating...' : 'Create & Open Builder'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {renameTarget && (
        <div className="modal-backdrop" role="dialog" aria-modal="true" aria-labelledby="rename-wf-title">
          <div className="modal" style={{ maxWidth: 460 }}>
            <div className="modal-header">
              <h2 id="rename-wf-title">Rename Workflow</h2>
              <button type="button" className="btn btn-ghost btn-icon" onClick={() => setRenameTarget(null)} aria-label="Close">
                <X size={18} />
              </button>
            </div>
            <form className="form-stack" onSubmit={(e) => void handleRename(e)}>
              <div className="form-field">
                <label htmlFor="rename-wf-input">New Name</label>
                <input
                  id="rename-wf-input"
                  className="input"
                  maxLength={200}
                  value={renameValue}
                  onChange={(e) => setRenameValue(e.target.value)}
                  autoFocus
                  required
                />
              </div>
              <div className="modal-footer">
                <button type="button" className="btn btn-secondary" onClick={() => setRenameTarget(null)} disabled={modalBusy}>
                  Cancel
                </button>
                <button type="submit" className="btn btn-primary" disabled={modalBusy}>
                  {modalBusy ? 'Saving...' : 'Save'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {deleteTarget && (
        <ConfirmModal
          title="Delete workflow"
          message={`Delete "${deleteTarget.name}" and all of its steps, triggers, and execution history? This cannot be undone.`}
          confirmLabel="Delete"
          danger
          busy={modalBusy}
          onConfirm={() => void handleDelete()}
          onCancel={() => setDeleteTarget(null)}
        />
      )}
    </div>
  );
}
