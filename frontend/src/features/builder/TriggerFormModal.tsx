import { X } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import { TriggerType, type TriggerResponseDto } from '../../types/api';

const CRON_PRESETS = [
  { label: 'Every minute', value: '*/1 * * * *' },
  { label: 'Hourly', value: '0 * * * *' },
  { label: 'Daily 09:00 UTC', value: '0 9 * * *' },
  { label: 'Weekdays 09:00 UTC', value: '0 9 * * 1-5' },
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

export function TriggerFormModal({
  editingTrigger,
  busy,
  serverError,
  onSave,
  onCancel,
}: {
  editingTrigger: TriggerResponseDto | null;
  busy: boolean;
  serverError: string | null;
  onSave: (payload: { triggerType: TriggerType; configJson: string }) => void;
  onCancel: () => void;
}) {
  const [triggerType, setTriggerType] = useState<TriggerType>(
    editingTrigger?.triggerType ?? TriggerType.Schedule,
  );
  const [cron, setCron] = useState(
    editingTrigger?.triggerType === TriggerType.Schedule ? readCron(editingTrigger.configJson) : '*/5 * * * *',
  );
  const [secret, setSecret] = useState('');
  const [validationError, setValidationError] = useState<string | null>(null);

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
      const trimmed = secret.trim();
      if (!trimmed) {
        setValidationError('A non-empty webhook secret is required.');
        return;
      }
      onSave({ triggerType, configJson: JSON.stringify({ secret: trimmed }) });
    }
  };

  return (
    <div className="modal-backdrop" role="dialog" aria-modal="true" aria-labelledby="trigger-modal-title">
      <div className="modal" style={{ maxWidth: 480 }}>
        <div className="modal-header">
          <h2 id="trigger-modal-title">{editingTrigger ? 'Edit Trigger' : 'Add Trigger'}</h2>
          <button type="button" className="btn btn-ghost btn-icon" onClick={onCancel} aria-label="Close">
            <X size={18} />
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
              <label htmlFor="trigger-cron">Cron Expression (5 parts, UTC)</label>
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
            <div className="form-field">
              <label htmlFor="trigger-secret">
                {editingTrigger?.triggerType === TriggerType.Webhook ? 'New Webhook Secret (replaces old secret)' : 'Webhook Secret'}
              </label>
              <input
                id="trigger-secret"
                type="password"
                className="input"
                autoComplete="new-password"
                placeholder="Enter a strong random secret"
                value={secret}
                onChange={(e) => setSecret(e.target.value)}
                disabled={busy}
              />
              <span className="field-hint">
                Stored securely as a BCrypt hash. It will not be displayed again after saving. Callers send it via the{' '}
                <code>X-Webhook-Secret</code> header.
              </span>
            </div>
          )}

          <div className="modal-footer">
            <button type="button" className="btn btn-secondary" onClick={onCancel} disabled={busy}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={busy}>
              {busy ? 'Saving...' : editingTrigger ? 'Save Trigger' : 'Add Trigger'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}
