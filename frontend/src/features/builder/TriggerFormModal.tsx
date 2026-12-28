import { Copy, KeyRound, RefreshCw, Trash2, X } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import { TriggerType, type TriggerResponseDto } from '../../types/api';

const CRON_PRESETS = [
  { label: 'Every min', value: '*/1 * * * *' },
  { label: 'Hourly', value: '0 * * * *' },
  { label: 'Daily 09:00', value: '0 9 * * *' },
  { label: 'Weekdays 09:00', value: '0 9 * * 1-5' },
];

function isValidFivePartCron(cron: string): boolean {
  const parts = cron.trim().split(/\s+/);
  if (parts.length !== 5) return false;
  const ranges: [number, number][] = [
    [0, 59],
    [0, 23],
    [1, 31],
    [1, 12],
    [0, 7],
  ];
  return parts.every((field, idx) => {
    const [min, max] = ranges[idx];
    return field.split(',').every((seg) => {
      if (!seg) return false;
      const stepParts = seg.split('/');
      if (stepParts.length > 2) return false;
      if (stepParts.length === 2) {
        const step = Number(stepParts[1]);
        if (!Number.isInteger(step) || step < 1 || step > max) return false;
      }
      const range = stepParts[0];
      if (range === '*') return true;
      const bounds = range.split('-');
      if (bounds.length === 1) {
        const v = Number(bounds[0]);
        return /^\d+$/.test(bounds[0]) && v >= min && v <= max;
      }
      if (bounds.length === 2) {
        const a = Number(bounds[0]);
        const b = Number(bounds[1]);
        return /^\d+$/.test(bounds[0]) && /^\d+$/.test(bounds[1]) && a >= min && b <= max && a <= b;
      }
      return false;
    });
  });
}

function readCron(configJson: string | undefined): string {
  if (!configJson) return '*/5 * * * *';
  try {
    const parsed = JSON.parse(configJson) as { cron?: string };
    return parsed.cron ?? '*/5 * * * *';
  } catch {
    return '*/5 * * * *';
  }
}

export function TriggerInspectorForm({
  editingTrigger,
  initialTriggerType = TriggerType.Schedule,
  webhookBaseUrl,
  revealedSecret,
  onCopyWebhookUrl,
  onCopySecret,
  onRotateSecret,
  busy,
  serverError,
  onSave,
  onCancel,
  onDelete,
}: {
  editingTrigger: TriggerResponseDto | null;
  initialTriggerType?: TriggerType;
  webhookBaseUrl: string;
  revealedSecret?: string | null;
  onCopyWebhookUrl: (triggerId: number) => void;
  onCopySecret?: (secret: string) => void;
  onRotateSecret?: () => void;
  busy: boolean;
  serverError: string | null;
  onSave: (payload: { triggerType: TriggerType; configJson: string }) => void;
  onCancel: () => void;
  onDelete?: () => void;
}) {
  const [triggerType, setTriggerType] = useState<TriggerType>(
    editingTrigger?.triggerType ?? initialTriggerType,
  );
  const [cron, setCron] = useState(
    editingTrigger?.triggerType === TriggerType.Schedule ? readCron(editingTrigger.configJson) : '*/5 * * * *',
  );
  const [validationError, setValidationError] = useState<string | null>(null);

  const isExistingWebhook = editingTrigger?.triggerType === TriggerType.Webhook;
  const isUnchangedWebhook = isExistingWebhook && triggerType === TriggerType.Webhook;

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    setValidationError(null);

    if (triggerType === TriggerType.Schedule) {
      const trimmed = cron.trim();
      if (!isValidFivePartCron(trimmed)) {
        setValidationError('Enter a valid 5-part cron expression (minute hour day month weekday).');
        return;
      }
      onSave({ triggerType, configJson: JSON.stringify({ cron: trimmed }) });
      return;
    }

    if (triggerType === TriggerType.Webhook) {
      // Server generates a 32-byte random secret on create or type change; regular PUT preserves existing secret.
      onSave({ triggerType, configJson: '{}' });
    }
  };

  return (
    <div>
      <div className="inspector-header">
        <h2>{editingTrigger ? `Trigger #${editingTrigger.id}` : 'New Trigger'}</h2>
        <button type="button" className="btn btn-ghost btn-icon btn-sm" onClick={onCancel} aria-label="Close inspector">
          <X size={16} />
        </button>
      </div>

      <form className="form-stack" onSubmit={handleSubmit} noValidate>
        {(validationError || serverError) && (
          <div className="alert alert-danger" role="alert">
            {validationError ?? serverError}
          </div>
        )}

        <div className="form-field">
          <label htmlFor="trigger-type">Trigger Type</label>
          <select
            id="trigger-type"
            className="select"
            value={triggerType}
            onChange={(e) => {
              setTriggerType(Number(e.target.value) as TriggerType);
              setValidationError(null);
            }}
            disabled={busy}
          >
            <option value={TriggerType.Schedule}>Schedule (Cron, UTC)</option>
            <option value={TriggerType.Webhook}>Webhook (HTTP POST)</option>
          </select>
        </div>

        {triggerType === TriggerType.Schedule && (
          <div className="form-field">
            <label htmlFor="trigger-cron">
              Cron Expression (UTC)<span className="required-star">*</span>
            </label>
            <input
              id="trigger-cron"
              className="input"
              placeholder="*/5 * * * *"
              value={cron}
              onChange={(e) => setCron(e.target.value)}
              disabled={busy}
            />
            <div className="preset-row">
              {CRON_PRESETS.map((preset) => (
                <button
                  key={preset.value}
                  type="button"
                  className="btn btn-secondary btn-sm"
                  style={{ padding: '4px 8px', fontSize: 11.5 }}
                  onClick={() => setCron(preset.value)}
                >
                  {preset.label}
                </button>
              ))}
            </div>
            {cron.trim() && !isValidFivePartCron(cron) && (
              <span className="field-error">Invalid 5-part cron syntax.</span>
            )}
          </div>
        )}

        {triggerType === TriggerType.Webhook && (
          <>
            {isExistingWebhook && (
              <div className="form-field">
                <label>Webhook URL</label>
                <div className="canvas-webhook-copy" style={{ marginTop: 0 }}>
                  <input
                    className="input"
                    readOnly
                    value={`${webhookBaseUrl}/api/webhooks/${editingTrigger.id}`}
                    aria-label="Webhook URL"
                  />
                  <button
                    type="button"
                    className="btn btn-secondary btn-icon btn-sm"
                    onClick={() => onCopyWebhookUrl(editingTrigger.id)}
                    title="Copy webhook URL"
                    aria-label="Copy webhook URL"
                  >
                    <Copy size={14} />
                  </button>
                </div>
              </div>
            )}

            {revealedSecret && (
              <div className="alert alert-warning" role="status" style={{ flexDirection: 'column', gap: 8 }}>
                <span style={{ display: 'flex', alignItems: 'center', gap: 6, fontWeight: 600 }}>
                  <KeyRound size={15} />
                  Copy this secret now — it cannot be viewed again.
                </span>
                <div className="canvas-webhook-copy" style={{ marginTop: 0, width: '100%' }}>
                  <input
                    className="input"
                    readOnly
                    value={revealedSecret}
                    aria-label="Generated webhook secret"
                  />
                  {onCopySecret && (
                    <button
                      type="button"
                      className="btn btn-secondary btn-icon btn-sm"
                      onClick={() => onCopySecret(revealedSecret)}
                      title="Copy webhook secret"
                      aria-label="Copy webhook secret"
                    >
                      <Copy size={14} />
                    </button>
                  )}
                </div>
              </div>
            )}

            <div className="alert alert-info" style={{ fontSize: 12.5 }}>
              <span>
                {isExistingWebhook
                  ? 'Updating this trigger preserves the current secret. Use Rotate Secret to generate a new 256-bit secret and immediately invalidate the old one.'
                  : 'FlowForge automatically generates a 256-bit secret on the server and shows it once after saving. Pass it via the X-Webhook-Secret header.'}
              </span>
            </div>
          </>
        )}

        <div className="inspector-footer">
          {editingTrigger && onDelete ? (
            <button type="button" className="btn btn-danger-outline btn-sm" onClick={onDelete} disabled={busy}>
              <Trash2 size={14} />
              <span>Delete</span>
            </button>
          ) : (
            <button type="button" className="btn btn-secondary btn-sm" onClick={onCancel} disabled={busy}>
              Cancel
            </button>
          )}
          {isUnchangedWebhook && onRotateSecret ? (
            <button type="button" className="btn btn-primary btn-sm" onClick={onRotateSecret} disabled={busy}>
              <RefreshCw size={14} />
              <span>{busy ? 'Rotating...' : 'Rotate Secret'}</span>
            </button>
          ) : (
            <button type="submit" className="btn btn-primary btn-sm" disabled={busy}>
              {busy
                ? 'Saving...'
                : triggerType === TriggerType.Webhook
                  ? editingTrigger
                    ? 'Save & Generate Secret'
                    : 'Create Webhook'
                  : editingTrigger
                    ? 'Save Trigger'
                    : 'Add Trigger'}
            </button>
          )}
        </div>
      </form>
    </div>
  );
}
