import {
  ArrowDown,
  ArrowLeft,
  ArrowUp,
  Clock,
  Copy,
  FileText,
  Globe,
  GripVertical,
  Mail,
  Pencil,
  Play,
  Plus,
  Power,
  RefreshCw,
  Trash2,
  Webhook,
  Zap,
} from 'lucide-react';
import { useCallback, useEffect, useState, type DragEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  ConfirmModal,
  ErrorAlert,
  LoadingState,
  WorkflowStatusBadge,
  useToast,
} from '../components/UiStates';
import { StepFormModal } from '../features/builder/StepFormModal';
import { TriggerFormModal } from '../features/builder/TriggerFormModal';
import { API_BASE_URL, ApiError } from '../services/apiClient';
import { workflowApi } from '../services/workflowApi';
import {
  ACTION_TYPE_LABELS,
  ActionType,
  TRIGGER_TYPE_LABELS,
  TriggerType,
  WorkflowStatus,
  type StepResponseDto,
  type TriggerResponseDto,
  type WorkflowResponseDto,
} from '../types/api';

function summarizeStep(step: StepResponseDto): string {
  try {
    const parsed = JSON.parse(step.configJson) as Record<string, unknown>;
    if (step.actionType === ActionType.WriteLog) {
      return `message: "${String(parsed.message ?? '')}"`;
    }
    if (step.actionType === ActionType.CallApi) {
      return `${String(parsed.method ?? 'GET')} ${String(parsed.url ?? '')}`;
    }
    return `to: ${String(parsed.to ?? '')} | subject: "${String(parsed.subject ?? '')}"`;
  } catch {
    return step.configJson;
  }
}

function getStepIcon(actionType: ActionType) {
  if (actionType === ActionType.CallApi) {
    return (
      <span className="node-icon node-icon-api">
        <Globe size={17} />
      </span>
    );
  }
  if (actionType === ActionType.SendEmail) {
    return (
      <span className="node-icon node-icon-email">
        <Mail size={17} />
      </span>
    );
  }
  return (
    <span className="node-icon node-icon-log">
      <FileText size={17} />
    </span>
  );
}

function getCronText(configJson: string): string {
  try {
    const parsed = JSON.parse(configJson) as { cron?: string };
    return parsed.cron ?? configJson;
  } catch {
    return configJson;
  }
}

export function WorkflowBuilderPage() {
  const { id } = useParams();
  const workflowId = Number(id);
  const navigate = useNavigate();
  const { notify } = useToast();

  const [workflow, setWorkflow] = useState<WorkflowResponseDto | null>(null);
  const [steps, setSteps] = useState<StepResponseDto[]>([]);
  const [triggers, setTriggers] = useState<TriggerResponseDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [stepModalOpen, setStepModalOpen] = useState(false);
  const [editingStep, setEditingStep] = useState<StepResponseDto | null>(null);
  const [stepModalError, setStepModalError] = useState<string | null>(null);

  const [triggerModalOpen, setTriggerModalOpen] = useState(false);
  const [editingTrigger, setEditingTrigger] = useState<TriggerResponseDto | null>(null);
  const [triggerModalError, setTriggerModalError] = useState<string | null>(null);

  const [deleteStepTarget, setDeleteStepTarget] = useState<StepResponseDto | null>(null);
  const [deleteTriggerTarget, setDeleteTriggerTarget] = useState<TriggerResponseDto | null>(null);

  const [busy, setBusy] = useState(false);
  const [reordering, setReordering] = useState(false);
  const [dragIndex, setDragIndex] = useState<number | null>(null);
  const [dragOverIndex, setDragOverIndex] = useState<number | null>(null);

  const loadAll = useCallback(async () => {
    if (!Number.isFinite(workflowId) || workflowId <= 0) {
      setError('Invalid workflow ID.');
      setLoading(false);
      return;
    }

    setLoading(true);
    setError(null);
    try {
      const [wf, wfSteps, wfTriggers] = await Promise.all([
        workflowApi.get(workflowId),
        workflowApi.listSteps(workflowId),
        workflowApi.listTriggers(workflowId),
      ]);
      setWorkflow(wf);
      setSteps([...wfSteps].sort((a, b) => a.order - b.order));
      setTriggers(wfTriggers);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to load workflow.');
    } finally {
      setLoading(false);
    }
  }, [workflowId]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const webhookBaseUrl = API_BASE_URL || window.location.origin;

  const persistReorder = async (nextSteps: StepResponseDto[]) => {
    const previous = steps;
    setSteps(nextSteps.map((s, idx) => ({ ...s, order: idx })));
    setReordering(true);
    try {
      const saved = await workflowApi.reorderSteps(
        workflowId,
        nextSteps.map((s) => s.id),
      );
      setSteps([...saved].sort((a, b) => a.order - b.order));
      notify('Step order updated.');
    } catch (err) {
      setSteps(previous);
      notify(err instanceof ApiError ? err.message : 'Failed to reorder steps. Reloaded server state.', 'error');
      void loadAll();
    } finally {
      setReordering(false);
    }
  };

  const moveStep = (fromIndex: number, toIndex: number) => {
    if (toIndex < 0 || toIndex >= steps.length || fromIndex === toIndex || reordering) return;
    const next = [...steps];
    const [moved] = next.splice(fromIndex, 1);
    next.splice(toIndex, 0, moved);
    void persistReorder(next);
  };

  const handleDragStart = (event: DragEvent<HTMLDivElement>, index: number) => {
    setDragIndex(index);
    event.dataTransfer.effectAllowed = 'move';
    event.dataTransfer.setData('text/plain', String(index));
  };

  const handleDragOver = (event: DragEvent<HTMLDivElement>, index: number) => {
    event.preventDefault();
    event.dataTransfer.dropEffect = 'move';
    if (dragOverIndex !== index) setDragOverIndex(index);
  };

  const handleDrop = (event: DragEvent<HTMLDivElement>, targetIndex: number) => {
    event.preventDefault();
    const sourceIndex = dragIndex ?? Number(event.dataTransfer.getData('text/plain'));
    setDragIndex(null);
    setDragOverIndex(null);
    if (Number.isInteger(sourceIndex) && sourceIndex !== targetIndex) {
      moveStep(sourceIndex, targetIndex);
    }
  };

  const handleSaveStep = async (payload: { actionType: ActionType; configJson: string }) => {
    setBusy(true);
    setStepModalError(null);
    try {
      if (editingStep) {
        const updated = await workflowApi.updateStep(workflowId, editingStep.id, {
          order: editingStep.order,
          actionType: payload.actionType,
          configJson: payload.configJson,
        });
        setSteps((prev) => prev.map((s) => (s.id === updated.id ? updated : s)).sort((a, b) => a.order - b.order));
        notify('Step updated.');
      } else {
        const nextOrder = steps.length === 0 ? 0 : Math.max(...steps.map((s) => s.order)) + 1;
        const created = await workflowApi.createStep(workflowId, {
          order: nextOrder,
          actionType: payload.actionType,
          configJson: payload.configJson,
        });
        setSteps((prev) => [...prev, created].sort((a, b) => a.order - b.order));
        notify('Step added.');
      }
      setStepModalOpen(false);
      setEditingStep(null);
    } catch (err) {
      setStepModalError(err instanceof ApiError ? err.message : 'Failed to save step.');
    } finally {
      setBusy(false);
    }
  };

  const handleDeleteStep = async () => {
    if (!deleteStepTarget) return;
    setBusy(true);
    try {
      await workflowApi.deleteStep(workflowId, deleteStepTarget.id);
      const remaining = steps.filter((s) => s.id !== deleteStepTarget.id);
      setSteps(remaining);
      setDeleteStepTarget(null);
      notify('Step deleted.');
      if (remaining.length > 0 && remaining.some((s, idx) => s.order !== idx)) {
        await workflowApi.reorderSteps(
          workflowId,
          remaining.map((s) => s.id),
        );
        const refreshed = await workflowApi.listSteps(workflowId);
        setSteps([...refreshed].sort((a, b) => a.order - b.order));
      }
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to delete step.', 'error');
      setDeleteStepTarget(null);
    } finally {
      setBusy(false);
    }
  };

  const handleSaveTrigger = async (payload: { triggerType: TriggerType; configJson: string }) => {
    setBusy(true);
    setTriggerModalError(null);
    try {
      if (editingTrigger) {
        const updated = await workflowApi.updateTrigger(workflowId, editingTrigger.id, payload);
        setTriggers((prev) => prev.map((t) => (t.id === updated.id ? updated : t)));
        notify('Trigger updated.');
      } else {
        const created = await workflowApi.createTrigger(workflowId, payload);
        setTriggers((prev) => [...prev, created]);
        notify('Trigger added.');
      }
      setTriggerModalOpen(false);
      setEditingTrigger(null);
    } catch (err) {
      setTriggerModalError(err instanceof ApiError ? err.message : 'Failed to save trigger.');
    } finally {
      setBusy(false);
    }
  };

  const handleDeleteTrigger = async () => {
    if (!deleteTriggerTarget) return;
    setBusy(true);
    try {
      await workflowApi.deleteTrigger(workflowId, deleteTriggerTarget.id);
      setTriggers((prev) => prev.filter((t) => t.id !== deleteTriggerTarget.id));
      notify('Trigger deleted.');
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to delete trigger.', 'error');
    } finally {
      setBusy(false);
      setDeleteTriggerTarget(null);
    }
  };

  const handleToggleStatus = async () => {
    if (!workflow) return;
    const nextStatus = workflow.status === WorkflowStatus.Active ? WorkflowStatus.Inactive : WorkflowStatus.Active;
    setBusy(true);
    try {
      const updated = await workflowApi.update(workflow.id, workflow.name, nextStatus);
      setWorkflow(updated);
      notify(`Workflow is now ${nextStatus === WorkflowStatus.Active ? 'Active' : 'Inactive'}.`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to update status.', 'error');
    } finally {
      setBusy(false);
    }
  };

  const handleRun = async () => {
    if (!workflow) return;
    setBusy(true);
    try {
      const execution = await workflowApi.run(workflow.id);
      notify(`Execution #${execution.id} finished.`, 'info');
      navigate(`/executions/${execution.id}`);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : 'Failed to run workflow.', 'error');
    } finally {
      setBusy(false);
    }
  };

  const copyWebhookUrl = async (triggerId: number) => {
    const url = `${webhookBaseUrl}/api/webhooks/${triggerId}`;
    try {
      await navigator.clipboard.writeText(url);
      notify('Webhook URL copied to clipboard.');
    } catch {
      notify('Unable to copy automatically. Please copy the URL manually.', 'info');
    }
  };

  if (loading) return <LoadingState message="Loading workflow builder..." />;
  if (error || !workflow) {
    return (
      <div className="form-stack">
        <ErrorAlert message={error ?? 'Workflow not found.'} onRetry={() => void loadAll()} />
        <Link to="/workflows" className="btn btn-secondary" style={{ alignSelf: 'flex-start' }}>
          <ArrowLeft size={14} />
          <span>Back to Workflows</span>
        </Link>
      </div>
    );
  }

  return (
    <div>
      <div className="page-header">
        <div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <Link to="/workflows" className="btn btn-ghost btn-icon btn-sm" aria-label="Back to workflows">
              <ArrowLeft size={16} />
            </Link>
            <h1>{workflow.name}</h1>
            <WorkflowStatusBadge status={workflow.status} />
          </div>
          <p className="page-subtitle">
            Sequential pipeline — drag steps or use arrows to reorder atomically.
          </p>
        </div>

        <div className="actions-row">
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => void loadAll()} disabled={busy}>
            <RefreshCw size={14} />
            <span>Reload</span>
          </button>
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => void handleToggleStatus()} disabled={busy}>
            <Power size={14} color={workflow.status === WorkflowStatus.Active ? 'var(--success)' : 'var(--text-muted)'} />
            <span>{workflow.status === WorkflowStatus.Active ? 'Deactivate' : 'Activate'}</span>
          </button>
          <button
            type="button"
            className="btn btn-primary btn-sm"
            disabled={busy || workflow.status !== WorkflowStatus.Active || steps.length === 0}
            title={
              workflow.status !== WorkflowStatus.Active
                ? 'Activate workflow before running'
                : steps.length === 0
                  ? 'Add at least one step'
                  : 'Execute workflow manually'
            }
            onClick={() => void handleRun()}
          >
            <Play size={14} />
            <span>Run Workflow</span>
          </button>
        </div>
      </div>

      {workflow.status !== WorkflowStatus.Active && (
        <div className="alert alert-warning" style={{ marginBottom: 18 }}>
          <span>
            This workflow is currently <strong>{workflow.status === WorkflowStatus.Draft ? 'Draft' : 'Inactive'}</strong>. Only{' '}
            <strong>Active</strong> workflows can execute via Manual, Webhook, or Schedule triggers.
          </span>
        </div>
      )}

      <div className="builder-pipeline">
        {/* Triggers Node */}
        <section className="pipeline-node trigger-node" aria-label="Triggers">
          <div className="node-top">
            <div className="node-identity">
              <span className="node-icon node-icon-trigger">
                <Zap size={17} />
              </span>
              <div>
                <div style={{ fontWeight: 600 }}>Triggers</div>
                <div className="field-hint">Manual run is always available when Active.</div>
              </div>
            </div>
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              onClick={() => {
                setEditingTrigger(null);
                setTriggerModalError(null);
                setTriggerModalOpen(true);
              }}
            >
              <Plus size={14} />
              <span>Add Trigger</span>
            </button>
          </div>

          {triggers.length === 0 ? (
            <div className="field-hint" style={{ marginTop: 12 }}>
              No automatic triggers configured yet. Add a Schedule (Cron) or Webhook trigger.
            </div>
          ) : (
            <div style={{ marginTop: 12 }}>
              {triggers.map((trigger) => (
                <div key={trigger.id} className="trigger-item">
                  <div className="node-top">
                    <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                      {trigger.triggerType === TriggerType.Schedule ? (
                        <Clock size={15} color="var(--info)" />
                      ) : (
                        <Webhook size={15} color="#a5b4fc" />
                      )}
                      <strong>{TRIGGER_TYPE_LABELS[trigger.triggerType]}</strong>
                      <span className="field-hint">#{trigger.id}</span>
                    </div>
                    <div className="actions-row">
                      <button
                        type="button"
                        className="btn btn-ghost btn-icon btn-sm"
                        title="Edit trigger"
                        onClick={() => {
                          setEditingTrigger(trigger);
                          setTriggerModalError(null);
                          setTriggerModalOpen(true);
                        }}
                        aria-label="Edit trigger"
                      >
                        <Pencil size={14} />
                      </button>
                      <button
                        type="button"
                        className="btn btn-danger-outline btn-icon btn-sm"
                        title="Delete trigger"
                        onClick={() => setDeleteTriggerTarget(trigger)}
                        aria-label="Delete trigger"
                      >
                        <Trash2 size={14} />
                      </button>
                    </div>
                  </div>

                  {trigger.triggerType === TriggerType.Schedule && (
                    <div className="node-summary">cron: {getCronText(trigger.configJson)} (UTC)</div>
                  )}

                  {trigger.triggerType === TriggerType.Webhook && (
                    <>
                      <div className="webhook-url-row">
                        <input
                          className="input"
                          readOnly
                          value={`${webhookBaseUrl}/api/webhooks/${trigger.id}`}
                          aria-label="Webhook URL"
                        />
                        <button
                          type="button"
                          className="btn btn-secondary btn-sm"
                          onClick={() => void copyWebhookUrl(trigger.id)}
                        >
                          <Copy size={14} />
                          <span>Copy</span>
                        </button>
                      </div>
                      <div className="field-hint" style={{ marginTop: 6 }}>
                        Secret is stored securely (BCrypt hash) and cannot be displayed again. Edit this trigger to replace the secret.
                      </div>
                    </>
                  )}
                </div>
              ))}
            </div>
          )}
        </section>

        {/* Sequential Steps */}
        {steps.map((step, index) => (
          <div key={step.id} style={{ width: '100%', display: 'flex', flexDirection: 'column', alignItems: 'center' }}>
            <div className="pipeline-connector" aria-hidden="true">
              <div className="pipeline-connector-line" />
              <ArrowDown size={14} />
            </div>

            <div
              className={`pipeline-node step-node ${dragIndex === index ? 'dragging' : ''} ${dragOverIndex === index ? 'drag-over' : ''}`}
              draggable={!reordering}
              onDragStart={(e) => handleDragStart(e, index)}
              onDragOver={(e) => handleDragOver(e, index)}
              onDragLeave={() => setDragOverIndex(null)}
              onDrop={(e) => handleDrop(e, index)}
              onDragEnd={() => {
                setDragIndex(null);
                setDragOverIndex(null);
              }}
            >
              <div className="node-top">
                <div className="node-identity">
                  <GripVertical size={16} color="var(--text-dim)" aria-hidden="true" />
                  {getStepIcon(step.actionType)}
                  <div>
                    <div style={{ fontWeight: 600 }}>
                      Step {index + 1}: {ACTION_TYPE_LABELS[step.actionType]}
                    </div>
                    <div className="field-hint">
                      Order {step.order} · ID #{step.id}
                    </div>
                  </div>
                </div>

                <div className="actions-row">
                  <button
                    type="button"
                    className="btn btn-secondary btn-icon btn-sm"
                    disabled={index === 0 || reordering}
                    onClick={() => moveStep(index, index - 1)}
                    title="Move up"
                    aria-label="Move step up"
                  >
                    <ArrowUp size={14} />
                  </button>
                  <button
                    type="button"
                    className="btn btn-secondary btn-icon btn-sm"
                    disabled={index === steps.length - 1 || reordering}
                    onClick={() => moveStep(index, index + 1)}
                    title="Move down"
                    aria-label="Move step down"
                  >
                    <ArrowDown size={14} />
                  </button>
                  <button
                    type="button"
                    className="btn btn-ghost btn-icon btn-sm"
                    onClick={() => {
                      setEditingStep(step);
                      setStepModalError(null);
                      setStepModalOpen(true);
                    }}
                    title="Edit step"
                    aria-label="Edit step"
                  >
                    <Pencil size={14} />
                  </button>
                  <button
                    type="button"
                    className="btn btn-danger-outline btn-icon btn-sm"
                    onClick={() => setDeleteStepTarget(step)}
                    title="Delete step"
                    aria-label="Delete step"
                  >
                    <Trash2 size={14} />
                  </button>
                </div>
              </div>

              <div className="node-summary">{summarizeStep(step)}</div>
            </div>
          </div>
        ))}

        {/* Add Step Footer */}
        <div className="pipeline-connector" aria-hidden="true">
          <div className="pipeline-connector-line" />
          <ArrowDown size={14} />
        </div>
        <button
          type="button"
          className="btn btn-primary"
          onClick={() => {
            setEditingStep(null);
            setStepModalError(null);
            setStepModalOpen(true);
          }}
        >
          <Plus size={16} />
          <span>Add Step</span>
        </button>
      </div>

      {stepModalOpen && (
        <StepFormModal
          editingStep={editingStep}
          busy={busy}
          serverError={stepModalError}
          onSave={(payload) => void handleSaveStep(payload)}
          onCancel={() => {
            setStepModalOpen(false);
            setEditingStep(null);
            setStepModalError(null);
          }}
        />
      )}

      {triggerModalOpen && (
        <TriggerFormModal
          editingTrigger={editingTrigger}
          busy={busy}
          serverError={triggerModalError}
          onSave={(payload) => void handleSaveTrigger(payload)}
          onCancel={() => {
            setTriggerModalOpen(false);
            setEditingTrigger(null);
            setTriggerModalError(null);
          }}
        />
      )}

      {deleteStepTarget && (
        <ConfirmModal
          title="Delete step"
          message={`Delete Step ${deleteStepTarget.order + 1} (${ACTION_TYPE_LABELS[deleteStepTarget.actionType]})? Note: steps that already have execution logs cannot be deleted (409 Conflict).`}
          confirmLabel="Delete"
          danger
          busy={busy}
          onConfirm={() => void handleDeleteStep()}
          onCancel={() => setDeleteStepTarget(null)}
        />
      )}

      {deleteTriggerTarget && (
        <ConfirmModal
          title="Delete trigger"
          message={`Delete ${TRIGGER_TYPE_LABELS[deleteTriggerTarget.triggerType]} trigger #${deleteTriggerTarget.id}?`}
          confirmLabel="Delete"
          danger
          busy={busy}
          onConfirm={() => void handleDeleteTrigger()}
          onCancel={() => setDeleteTriggerTarget(null)}
        />
      )}
    </div>
  );
}
