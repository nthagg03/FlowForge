import {
  ArrowDown,
  ArrowLeft,
  ArrowUp,
  ChevronRight,
  Clock,
  Copy,
  FileText,
  Globe,
  GripVertical,
  Mail,
  MousePointerClick,
  Play,
  Plus,
  Power,
  RefreshCw,
  Webhook,
} from 'lucide-react';
import { useCallback, useEffect, useState, type DragEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  ConfirmModal,
  ErrorAlert,
  ForbiddenState,
  LoadingState,
  WorkflowStatusBadge,
} from '../components/UiStates';
import { useToast } from '../components/useToast';
import { StepInspectorForm } from '../features/builder/StepFormModal';
import { TriggerInspectorForm } from '../features/builder/TriggerFormModal';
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

type InspectorSelection =
  | { kind: 'none' }
  | { kind: 'new-step'; actionType: ActionType }
  | { kind: 'edit-step'; stepId: number }
  | { kind: 'new-trigger'; triggerType: TriggerType }
  | { kind: 'edit-trigger'; triggerId: number };

function summarizeStep(step: StepResponseDto): string {
  try {
    const parsed = JSON.parse(step.configJson) as Record<string, unknown>;
    if (step.actionType === ActionType.WriteLog) {
      return String(parsed.message ?? 'Record log entry');
    }
    if (step.actionType === ActionType.CallApi) {
      return `${String(parsed.method ?? 'GET')} ${String(parsed.url ?? '')}`;
    }
    return String(parsed.subject ?? parsed.to ?? 'Send email');
  } catch {
    return step.configJson;
  }
}

function getStepClass(actionType: ActionType): string {
  if (actionType === ActionType.CallApi) return 'is-api';
  if (actionType === ActionType.SendEmail) return 'is-email';
  return 'is-log';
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
  return <WorkflowBuilderView key={id ?? ''} rawId={id} />;
}

function WorkflowBuilderView({ rawId }: { rawId?: string }) {
  const workflowId = Number(rawId);
  const isValidId = Number.isFinite(workflowId) && workflowId > 0;
  const navigate = useNavigate();
  const { notify } = useToast();

  const [workflow, setWorkflow] = useState<WorkflowResponseDto | null>(null);
  const [steps, setSteps] = useState<StepResponseDto[]>([]);
  const [triggers, setTriggers] = useState<TriggerResponseDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [errorStatus, setErrorStatus] = useState<number | null>(null);

  const [selection, setSelection] = useState<InspectorSelection>({ kind: 'none' });
  const [inspectorError, setInspectorError] = useState<string | null>(null);
  const [revealedWebhookSecret, setRevealedWebhookSecret] = useState<{ triggerId: number; secret: string } | null>(null);

  const [deleteStepTarget, setDeleteStepTarget] = useState<StepResponseDto | null>(null);
  const [deleteTriggerTarget, setDeleteTriggerTarget] = useState<TriggerResponseDto | null>(null);

  const [busy, setBusy] = useState(false);
  const [reordering, setReordering] = useState(false);
  const [dragIndex, setDragIndex] = useState<number | null>(null);
  const [dragOverIndex, setDragOverIndex] = useState<number | null>(null);
  const [reloadTick, setReloadTick] = useState(0);

  const loadAll = useCallback(async () => {
    if (!isValidId) return;

    try {
      const [wf, wfSteps, wfTriggers] = await Promise.all([
        workflowApi.get(workflowId),
        workflowApi.listSteps(workflowId),
        workflowApi.listTriggers(workflowId),
      ]);
      setWorkflow(wf);
      setSteps([...wfSteps].sort((a, b) => a.order - b.order));
      setTriggers(wfTriggers);
      setError(null);
      setErrorStatus(null);
    } catch (err) {
      if (err instanceof ApiError) {
        setErrorStatus(err.status);
        setError(err.message);
      } else {
        setError('Failed to load workflow.');
      }
    } finally {
      setLoading(false);
    }
  }, [isValidId, workflowId]);

  const handleReload = () => {
    setLoading(true);
    setError(null);
    setErrorStatus(null);
    setReloadTick((n) => n + 1);
  };

  useEffect(() => {
    if (!isValidId) return;
    let active = true;

    Promise.all([
      workflowApi.get(workflowId),
      workflowApi.listSteps(workflowId),
      workflowApi.listTriggers(workflowId),
    ])
      .then(([wf, wfSteps, wfTriggers]) => {
        if (!active) return;
        setWorkflow(wf);
        setSteps([...wfSteps].sort((a, b) => a.order - b.order));
        setTriggers(wfTriggers);
        setError(null);
        setErrorStatus(null);
      })
      .catch((err) => {
        if (!active) return;
        if (err instanceof ApiError) {
          setErrorStatus(err.status);
          setError(err.message);
        } else {
          setError('Failed to load workflow.');
        }
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [isValidId, workflowId, reloadTick]);

  const webhookBaseUrl = API_BASE_URL || window.location.origin;

  const editingStep =
    selection.kind === 'edit-step' ? steps.find((s) => s.id === selection.stepId) ?? null : null;
  const editingTrigger =
    selection.kind === 'edit-trigger' ? triggers.find((t) => t.id === selection.triggerId) ?? null : null;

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
    setInspectorError(null);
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
        setSelection({ kind: 'edit-step', stepId: created.id });
        notify('Step added.');
      }
    } catch (err) {
      setInspectorError(err instanceof ApiError ? err.message : 'Failed to save step.');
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
      if (selection.kind === 'edit-step' && selection.stepId === deleteStepTarget.id) {
        setSelection({ kind: 'none' });
      }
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
    setInspectorError(null);
    try {
      if (editingTrigger) {
        const updated = await workflowApi.updateTrigger(workflowId, editingTrigger.id, payload);
        setTriggers((prev) => prev.map((t) => (t.id === updated.id ? updated : t)));
        setRevealedWebhookSecret(
          updated.webhookSecret ? { triggerId: updated.id, secret: updated.webhookSecret } : null,
        );
        notify(updated.webhookSecret ? 'New webhook secret generated. Copy it now.' : 'Trigger updated.');
      } else {
        const created = await workflowApi.createTrigger(workflowId, payload);
        setTriggers((prev) => [...prev, created]);
        setRevealedWebhookSecret(
          created.webhookSecret ? { triggerId: created.id, secret: created.webhookSecret } : null,
        );
        setSelection({ kind: 'edit-trigger', triggerId: created.id });
        notify(created.webhookSecret ? 'Webhook created. Copy the secret now.' : 'Trigger added.');
      }
    } catch (err) {
      setInspectorError(err instanceof ApiError ? err.message : 'Failed to save trigger.');
    } finally {
      setBusy(false);
    }
  };

  const handleRotateWebhookSecret = async (triggerId: number) => {
    setBusy(true);
    setInspectorError(null);
    try {
      const updated = await workflowApi.rotateWebhookSecret(workflowId, triggerId);
      setTriggers((prev) => prev.map((t) => (t.id === updated.id ? updated : t)));
      setRevealedWebhookSecret(
        updated.webhookSecret ? { triggerId: updated.id, secret: updated.webhookSecret } : null,
      );
      notify('Webhook secret rotated. Copy it now.');
    } catch (err) {
      setInspectorError(err instanceof ApiError ? err.message : 'Failed to rotate webhook secret.');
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
      if (revealedWebhookSecret?.triggerId === deleteTriggerTarget.id) {
        setRevealedWebhookSecret(null);
      }
      if (selection.kind === 'edit-trigger' && selection.triggerId === deleteTriggerTarget.id) {
        setSelection({ kind: 'none' });
      }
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

  const copyWebhookSecret = async (secret: string) => {
    try {
      await navigator.clipboard.writeText(secret);
      notify('Webhook secret copied to clipboard.');
    } catch {
      notify('Unable to copy automatically. Please copy the secret manually.', 'info');
    }
  };

  if (!isValidId) {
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
  if (loading) return <LoadingState message="Loading workflow studio..." />;
  if (errorStatus === 403) {
    return <ForbiddenState message={error ?? undefined} backTo="/workflows" backLabel="Back to Workflows" />;
  }
  if (error || !workflow) {
    return (
      <div className="form-stack">
        <ErrorAlert message={error ?? 'Workflow not found.'} onRetry={handleReload} />
        <Link to="/workflows" className="btn btn-secondary" style={{ alignSelf: 'flex-start' }}>
          <ArrowLeft size={14} />
          <span>Back to Workflows</span>
        </Link>
      </div>
    );
  }

  return (
    <div>
      <div className="page-header" style={{ marginBottom: 16 }}>
        <div>
          <nav className="breadcrumb" aria-label="Breadcrumb">
            <Link to="/workflows">Workflows</Link>
            <ChevronRight size={13} />
            <span>{workflow.name}</span>
          </nav>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <h1>{workflow.name}</h1>
            <WorkflowStatusBadge status={workflow.status} />
          </div>
        </div>

        <div className="actions-row">
          <Link to={`/workflows/${workflow.id}/executions`} className="btn btn-secondary btn-sm">
            <Clock size={14} />
            <span>Executions</span>
          </Link>
          <button
            type="button"
            className="btn btn-secondary btn-sm"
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
            <span>Run Test</span>
          </button>
          <button type="button" className="btn btn-secondary btn-sm" onClick={handleReload} disabled={busy}>
            <RefreshCw size={14} />
            <span>Reload</span>
          </button>
          <button type="button" className="btn btn-primary btn-sm" onClick={() => void handleToggleStatus()} disabled={busy}>
            <Power size={14} />
            <span>{workflow.status === WorkflowStatus.Active ? 'Deactivate' : 'Activate'}</span>
          </button>
        </div>
      </div>

      {workflow.status !== WorkflowStatus.Active && (
        <div className="alert alert-warning" style={{ marginBottom: 16 }}>
          <span>
            This workflow is currently <strong>{workflow.status === WorkflowStatus.Draft ? 'Draft' : 'Inactive'}</strong>. Only{' '}
            <strong>Active</strong> workflows can execute via Manual, Webhook, or Schedule triggers.
          </span>
        </div>
      )}

      <div className="builder-studio">
        {/* Left Palette */}
        <aside className="builder-palette" aria-label="Node palette">
          <div className="palette-section">
            <h2 className="palette-heading">Triggers</h2>
            <div className="palette-list">
              <button
                type="button"
                className="palette-item"
                onClick={() => {
                  setInspectorError(null);
                  setSelection({ kind: 'new-trigger', triggerType: TriggerType.Schedule });
                }}
              >
                <span className="node-icon node-icon-schedule">
                  <Clock size={16} />
                </span>
                <span>
                  <span className="palette-item-title">Schedule</span>
                  <span className="palette-item-desc">Run on a cron schedule</span>
                </span>
              </button>

              <button
                type="button"
                className="palette-item"
                onClick={() => {
                  setInspectorError(null);
                  setSelection({ kind: 'new-trigger', triggerType: TriggerType.Webhook });
                }}
              >
                <span className="node-icon node-icon-webhook">
                  <Webhook size={16} />
                </span>
                <span>
                  <span className="palette-item-title">Webhook</span>
                  <span className="palette-item-desc">Receive external requests</span>
                </span>
              </button>
            </div>
          </div>

          <div className="palette-section">
            <h2 className="palette-heading">Actions</h2>
            <div className="palette-list">
              <button
                type="button"
                className="palette-item"
                onClick={() => {
                  setInspectorError(null);
                  setSelection({ kind: 'new-step', actionType: ActionType.WriteLog });
                }}
              >
                <span className="node-icon node-icon-log">
                  <FileText size={16} />
                </span>
                <span>
                  <span className="palette-item-title">Write Log</span>
                  <span className="palette-item-desc">Record a log message</span>
                </span>
              </button>

              <button
                type="button"
                className="palette-item"
                onClick={() => {
                  setInspectorError(null);
                  setSelection({ kind: 'new-step', actionType: ActionType.CallApi });
                }}
              >
                <span className="node-icon node-icon-api">
                  <Globe size={16} />
                </span>
                <span>
                  <span className="palette-item-title">Call API</span>
                  <span className="palette-item-desc">Make an HTTP request</span>
                </span>
              </button>

              <button
                type="button"
                className="palette-item"
                onClick={() => {
                  setInspectorError(null);
                  setSelection({ kind: 'new-step', actionType: ActionType.SendEmail });
                }}
              >
                <span className="node-icon node-icon-email">
                  <Mail size={16} />
                </span>
                <span>
                  <span className="palette-item-title">Send Email</span>
                  <span className="palette-item-desc">Send via SMTP</span>
                </span>
              </button>
            </div>
          </div>
        </aside>

        {/* Center Dotted Canvas */}
        <section className="builder-canvas" aria-label="Workflow pipeline canvas">
          {triggers.length === 0 ? (
            <button
              type="button"
              className="canvas-node"
              style={{ borderStyle: 'dashed', textAlign: 'left' }}
              onClick={() => {
                setInspectorError(null);
                setSelection({ kind: 'new-trigger', triggerType: TriggerType.Schedule });
              }}
            >
              <div className="canvas-node-head">
                <div className="canvas-node-left">
                  <span className="node-icon node-icon-schedule">
                    <Plus size={16} />
                  </span>
                  <div>
                    <div className="canvas-node-title">Add Trigger (optional)</div>
                    <div className="canvas-node-sub">Manual run works when Active</div>
                  </div>
                </div>
              </div>
            </button>
          ) : (
            <div style={{ width: '100%', display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 10 }}>
              {triggers.map((trigger) => {
                const isSelected = selection.kind === 'edit-trigger' && selection.triggerId === trigger.id;
                const isSchedule = trigger.triggerType === TriggerType.Schedule;
                return (
                  <div
                    key={trigger.id}
                    className={`canvas-node ${isSchedule ? 'is-schedule' : 'is-webhook'} ${isSelected ? 'is-selected' : ''}`}
                    onClick={() => {
                      setInspectorError(null);
                      setSelection({ kind: 'edit-trigger', triggerId: trigger.id });
                    }}
                  >
                    <div className="canvas-node-head">
                      <div className="canvas-node-left">
                        <span className={`node-icon ${isSchedule ? 'node-icon-schedule' : 'node-icon-webhook'}`}>
                          {isSchedule ? <Clock size={16} /> : <Webhook size={16} />}
                        </span>
                        <div style={{ minWidth: 0 }}>
                          <div className="canvas-node-title">{TRIGGER_TYPE_LABELS[trigger.triggerType]} Trigger</div>
                          <div className="canvas-node-sub">
                            {isSchedule ? `(${getCronText(trigger.configJson)})` : `POST /api/webhooks/${trigger.id}`}
                          </div>
                        </div>
                      </div>
                      {!isSchedule && (
                        <button
                          type="button"
                          className="btn btn-secondary btn-icon btn-sm"
                          title="Copy webhook URL"
                          aria-label="Copy webhook URL"
                          onClick={(e) => {
                            e.stopPropagation();
                            void copyWebhookUrl(trigger.id);
                          }}
                        >
                          <Copy size={13} />
                        </button>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          )}

          {steps.map((step, index) => {
            const isSelected = selection.kind === 'edit-step' && selection.stepId === step.id;
            return (
              <div key={step.id} style={{ width: '100%', display: 'flex', flexDirection: 'column', alignItems: 'center' }}>
                <div className="canvas-connector" aria-hidden="true">
                  <div className="canvas-connector-line" />
                  <ArrowDown size={13} />
                </div>

                <div
                  className={`canvas-node ${getStepClass(step.actionType)} ${isSelected ? 'is-selected' : ''} ${dragIndex === index ? 'dragging' : ''} ${dragOverIndex === index ? 'drag-over' : ''}`}
                  draggable={!reordering}
                  onDragStart={(e) => handleDragStart(e, index)}
                  onDragOver={(e) => handleDragOver(e, index)}
                  onDragLeave={() => setDragOverIndex(null)}
                  onDrop={(e) => handleDrop(e, index)}
                  onDragEnd={() => {
                    setDragIndex(null);
                    setDragOverIndex(null);
                  }}
                  onClick={() => {
                    setInspectorError(null);
                    setSelection({ kind: 'edit-step', stepId: step.id });
                  }}
                >
                  <div className="canvas-node-head">
                    <div className="canvas-node-left">
                      <GripVertical size={14} color="var(--text-dim)" aria-hidden="true" style={{ flexShrink: 0 }} />
                      {getStepIcon(step.actionType)}
                      <div style={{ minWidth: 0 }}>
                        <div className="canvas-node-title">{ACTION_TYPE_LABELS[step.actionType]}</div>
                        <div className="canvas-node-sub" title={summarizeStep(step)}>
                          {summarizeStep(step)}
                        </div>
                      </div>
                    </div>

                    <div className="canvas-node-actions">
                      <button
                        type="button"
                        className="btn btn-ghost btn-icon btn-sm"
                        style={{ padding: 4 }}
                        disabled={index === 0 || reordering}
                        title="Move up"
                        aria-label="Move step up"
                        onClick={(e) => {
                          e.stopPropagation();
                          moveStep(index, index - 1);
                        }}
                      >
                        <ArrowUp size={13} />
                      </button>
                      <button
                        type="button"
                        className="btn btn-ghost btn-icon btn-sm"
                        style={{ padding: 4 }}
                        disabled={index === steps.length - 1 || reordering}
                        title="Move down"
                        aria-label="Move step down"
                        onClick={(e) => {
                          e.stopPropagation();
                          moveStep(index, index + 1);
                        }}
                      >
                        <ArrowDown size={13} />
                      </button>
                    </div>
                  </div>
                </div>
              </div>
            );
          })}

          <div className="canvas-connector" aria-hidden="true">
            <div className="canvas-connector-line" />
            <ArrowDown size={13} />
          </div>
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            onClick={() => {
              setInspectorError(null);
              setSelection({ kind: 'new-step', actionType: ActionType.CallApi });
            }}
          >
            <Plus size={14} />
            <span>Add Step</span>
          </button>
        </section>

        {/* Right Inspector */}
        <aside className="builder-inspector" aria-label="Node configuration">
          {selection.kind === 'new-step' && (
            <StepInspectorForm
              key={`new-step-${selection.actionType}`}
              editingStep={null}
              initialActionType={selection.actionType}
              busy={busy}
              serverError={inspectorError}
              onSave={(payload) => void handleSaveStep(payload)}
              onCancel={() => {
                setSelection({ kind: 'none' });
                setInspectorError(null);
              }}
            />
          )}

          {selection.kind === 'edit-step' && editingStep && (
            <StepInspectorForm
              key={`edit-step-${editingStep.id}-${editingStep.order}`}
              editingStep={editingStep}
              busy={busy}
              serverError={inspectorError}
              onSave={(payload) => void handleSaveStep(payload)}
              onCancel={() => {
                setSelection({ kind: 'none' });
                setInspectorError(null);
              }}
              onDelete={() => setDeleteStepTarget(editingStep)}
            />
          )}

          {selection.kind === 'new-trigger' && (
            <TriggerInspectorForm
              key={`new-trigger-${selection.triggerType}`}
              editingTrigger={null}
              initialTriggerType={selection.triggerType}
              webhookBaseUrl={webhookBaseUrl}
              onCopyWebhookUrl={(tid) => void copyWebhookUrl(tid)}
              busy={busy}
              serverError={inspectorError}
              onSave={(payload) => void handleSaveTrigger(payload)}
              onCancel={() => {
                setSelection({ kind: 'none' });
                setInspectorError(null);
              }}
            />
          )}

          {selection.kind === 'edit-trigger' && editingTrigger && (
            <TriggerInspectorForm
              key={`edit-trigger-${editingTrigger.id}`}
              editingTrigger={editingTrigger}
              webhookBaseUrl={webhookBaseUrl}
              revealedSecret={
                revealedWebhookSecret?.triggerId === editingTrigger.id ? revealedWebhookSecret.secret : null
              }
              onCopyWebhookUrl={(tid) => void copyWebhookUrl(tid)}
              onCopySecret={(secret) => void copyWebhookSecret(secret)}
              onRotateSecret={() => void handleRotateWebhookSecret(editingTrigger.id)}
              busy={busy}
              serverError={inspectorError}
              onSave={(payload) => void handleSaveTrigger(payload)}
              onCancel={() => {
                setSelection({ kind: 'none' });
                setInspectorError(null);
                setRevealedWebhookSecret(null);
              }}
              onDelete={() => setDeleteTriggerTarget(editingTrigger)}
            />
          )}

          {(selection.kind === 'none' ||
            (selection.kind === 'edit-step' && !editingStep) ||
            (selection.kind === 'edit-trigger' && !editingTrigger)) && (
            <div className="center-state" style={{ padding: '44px 12px' }}>
              <span className="node-icon node-icon-webhook">
                <MousePointerClick size={18} />
              </span>
              <strong style={{ color: 'var(--text)', fontSize: 14 }}>Configuration Inspector</strong>
              <span style={{ fontSize: 12.5 }}>
                Select a trigger or step on the canvas to edit it, or pick a node from the left palette to add one.
              </span>
            </div>
          )}
        </aside>
      </div>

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
