import { Plus, Trash2, X } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import {
  ActionType,
  type CallApiConfig,
  type SendEmailConfig,
  type StepResponseDto,
  type WriteLogConfig,
} from '../../types/api';

const FORBIDDEN_HEADERS = new Set(['host', 'content-length', 'transfer-encoding', 'connection']);

interface HeaderRow {
  key: string;
  value: string;
}

function parseJsonSafe<T>(raw: string | undefined): Partial<T> {
  if (!raw) return {};
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? (parsed as Partial<T>) : {};
  } catch {
    return {};
  }
}

export function StepFormModal({
  editingStep,
  busy,
  serverError,
  onSave,
  onCancel,
}: {
  editingStep: StepResponseDto | null;
  busy: boolean;
  serverError: string | null;
  onSave: (payload: { actionType: ActionType; configJson: string }) => void;
  onCancel: () => void;
}) {
  const initialType = editingStep?.actionType ?? ActionType.WriteLog;
  const initialLog = initialType === ActionType.WriteLog ? parseJsonSafe<WriteLogConfig>(editingStep?.configJson) : {};
  const initialApi = initialType === ActionType.CallApi ? parseJsonSafe<CallApiConfig>(editingStep?.configJson) : {};
  const initialEmail = initialType === ActionType.SendEmail ? parseJsonSafe<SendEmailConfig>(editingStep?.configJson) : {};

  const [actionType, setActionType] = useState<ActionType>(initialType);
  const [logMessage, setLogMessage] = useState(initialLog.message ?? '');

  const [apiUrl, setApiUrl] = useState(initialApi.url ?? '');
  const [apiMethod, setApiMethod] = useState<CallApiConfig['method']>(initialApi.method ?? 'GET');
  const [apiHeaders, setApiHeaders] = useState<HeaderRow[]>(() =>
    initialApi.headers
      ? Object.entries(initialApi.headers).map(([key, value]) => ({ key, value: String(value) }))
      : [],
  );
  const [apiBody, setApiBody] = useState(initialApi.body ?? '');

  const [emailTo, setEmailTo] = useState(initialEmail.to ?? '');
  const [emailSubject, setEmailSubject] = useState(initialEmail.subject ?? '');
  const [emailBody, setEmailBody] = useState(initialEmail.body ?? '');

  const [validationError, setValidationError] = useState<string | null>(null);

  const hasRedactedHeader = apiHeaders.some((h) => h.value === '***');
  const hasRedactedBody = apiBody === '***';

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    setValidationError(null);

    if (actionType === ActionType.WriteLog) {
      if (!logMessage.trim()) {
        setValidationError('Message is required for WriteLog.');
        return;
      }
      onSave({
        actionType,
        configJson: JSON.stringify({ message: logMessage }),
      });
      return;
    }

    if (actionType === ActionType.CallApi) {
      const trimmedUrl = apiUrl.trim();
      if (!trimmedUrl) {
        setValidationError('URL is required for CallApi.');
        return;
      }
      if (trimmedUrl.length > 2048) {
        setValidationError('URL must be at most 2048 characters.');
        return;
      }
      try {
        const parsed = new URL(trimmedUrl);
        if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
          setValidationError('URL must use http:// or https://.');
          return;
        }
        if (parsed.username || parsed.password) {
          setValidationError('URL must not contain user credentials.');
          return;
        }
      } catch {
        setValidationError('Please enter a valid absolute URL.');
        return;
      }

      const headersObj: Record<string, string> = {};
      const nonEmptyHeaders = apiHeaders.filter((h) => h.key.trim() !== '' || h.value !== '');
      if (nonEmptyHeaders.length > 20) {
        setValidationError('At most 20 headers are allowed.');
        return;
      }
      for (const row of nonEmptyHeaders) {
        const key = row.key.trim();
        if (!key) {
          setValidationError('Header name cannot be empty.');
          return;
        }
        if (FORBIDDEN_HEADERS.has(key.toLowerCase())) {
          setValidationError(`Header "${key}" is not allowed.`);
          return;
        }
        headersObj[key] = row.value;
      }

      const payload: CallApiConfig = { url: trimmedUrl, method: apiMethod };
      if (Object.keys(headersObj).length > 0) {
        payload.headers = headersObj;
      }
      if (apiBody !== '') {
        payload.body = apiBody;
      }

      onSave({ actionType, configJson: JSON.stringify(payload) });
      return;
    }

    if (!emailTo.trim() || !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(emailTo.trim())) {
      setValidationError('A valid recipient email address is required.');
      return;
    }
    if (!emailSubject.trim()) {
      setValidationError('Email subject is required.');
      return;
    }
    if (!emailBody.trim()) {
      setValidationError('Email body is required.');
      return;
    }

    onSave({
      actionType,
      configJson: JSON.stringify({
        to: emailTo.trim(),
        subject: emailSubject,
        body: emailBody,
      }),
    });
  };

  return (
    <div className="modal-backdrop" role="dialog" aria-modal="true" aria-labelledby="step-modal-title">
      <div className="modal">
        <div className="modal-header">
          <h2 id="step-modal-title">{editingStep ? `Edit Step ${editingStep.order + 1}` : 'Add Step'}</h2>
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
            <label htmlFor="step-action-type">Action Type</label>
            <select
              id="step-action-type"
              className="select"
              value={actionType}
              onChange={(e) => {
                setActionType(Number(e.target.value) as ActionType);
                setValidationError(null);
              }}
              disabled={busy}
            >
              <option value={ActionType.WriteLog}>WriteLog — Record a message</option>
              <option value={ActionType.CallApi}>CallApi — Send an HTTP request</option>
              <option value={ActionType.SendEmail}>SendEmail — Send via SMTP</option>
            </select>
          </div>

          {actionType === ActionType.WriteLog && (
            <div className="form-field">
              <label htmlFor="log-message">Message</label>
              <textarea
                id="log-message"
                className="textarea"
                placeholder="Workflow started..."
                value={logMessage}
                onChange={(e) => setLogMessage(e.target.value)}
                disabled={busy}
              />
            </div>
          )}

          {actionType === ActionType.CallApi && (
            <>
              <div className="form-grid-2">
                <div className="form-field">
                  <label htmlFor="api-method">HTTP Method</label>
                  <select
                    id="api-method"
                    className="select"
                    value={apiMethod}
                    onChange={(e) => setApiMethod(e.target.value as CallApiConfig['method'])}
                    disabled={busy}
                  >
                    <option value="GET">GET</option>
                    <option value="POST">POST</option>
                    <option value="PUT">PUT</option>
                    <option value="PATCH">PATCH</option>
                    <option value="DELETE">DELETE</option>
                  </select>
                </div>
                <div className="form-field">
                  <label htmlFor="api-url">URL</label>
                  <input
                    id="api-url"
                    className="input"
                    placeholder="https://api.example.com/hook"
                    value={apiUrl}
                    onChange={(e) => setApiUrl(e.target.value)}
                    disabled={busy}
                  />
                </div>
              </div>

              <div className="form-field">
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                  <label>Headers (optional, max 20)</label>
                  <button
                    type="button"
                    className="btn btn-secondary btn-sm"
                    onClick={() => setApiHeaders((prev) => [...prev, { key: '', value: '' }])}
                    disabled={busy || apiHeaders.length >= 20}
                  >
                    <Plus size={13} />
                    <span>Add Header</span>
                  </button>
                </div>
                {apiHeaders.length > 0 && (
                  <div className="headers-editor">
                    {apiHeaders.map((row, idx) => (
                      <div key={idx} className="header-row">
                        <input
                          className="input"
                          placeholder="Header name"
                          value={row.key}
                          onChange={(e) =>
                            setApiHeaders((prev) =>
                              prev.map((item, i) => (i === idx ? { ...item, key: e.target.value } : item)),
                            )
                          }
                          disabled={busy}
                        />
                        <input
                          className="input"
                          placeholder="Value"
                          value={row.value}
                          onChange={(e) =>
                            setApiHeaders((prev) =>
                              prev.map((item, i) => (i === idx ? { ...item, value: e.target.value } : item)),
                            )
                          }
                          disabled={busy}
                        />
                        <button
                          type="button"
                          className="btn btn-danger-outline btn-icon btn-sm"
                          onClick={() => setApiHeaders((prev) => prev.filter((_, i) => i !== idx))}
                          disabled={busy}
                          aria-label="Remove header"
                        >
                          <Trash2 size={14} />
                        </button>
                      </div>
                    ))}
                  </div>
                )}
                {hasRedactedHeader && (
                  <span className="field-hint">
                    Values shown as <code>***</code> are stored securely. Leave them unchanged to preserve existing secrets.
                  </span>
                )}
                <span className="field-hint">
                  Forbidden headers: Host, Content-Length, Transfer-Encoding, Connection. Internal/private IPs are blocked by SSRF protection.
                </span>
              </div>

              <div className="form-field">
                <label htmlFor="api-body">Request Body (optional, max 64 KB)</label>
                <textarea
                  id="api-body"
                  className="textarea"
                  placeholder='{"event":"ping"}'
                  value={apiBody}
                  onChange={(e) => setApiBody(e.target.value)}
                  disabled={busy}
                />
                {hasRedactedBody && (
                  <span className="field-hint">
                    Keeping <code>***</code> preserves the encrypted request body stored in the database.
                  </span>
                )}
              </div>
            </>
          )}

          {actionType === ActionType.SendEmail && (
            <>
              <div className="form-field">
                <label htmlFor="email-to">Recipient (To)</label>
                <input
                  id="email-to"
                  type="email"
                  className="input"
                  placeholder="alerts@example.com"
                  value={emailTo}
                  onChange={(e) => setEmailTo(e.target.value)}
                  disabled={busy}
                />
              </div>
              <div className="form-field">
                <label htmlFor="email-subject">Subject</label>
                <input
                  id="email-subject"
                  className="input"
                  placeholder="FlowForge Notification"
                  value={emailSubject}
                  onChange={(e) => setEmailSubject(e.target.value)}
                  disabled={busy}
                />
              </div>
              <div className="form-field">
                <label htmlFor="email-body">Body</label>
                <textarea
                  id="email-body"
                  className="textarea"
                  placeholder="Workflow completed successfully."
                  value={emailBody}
                  onChange={(e) => setEmailBody(e.target.value)}
                  disabled={busy}
                />
              </div>
            </>
          )}

          <div className="modal-footer">
            <button type="button" className="btn btn-secondary" onClick={onCancel} disabled={busy}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={busy}>
              {busy ? 'Saving...' : editingStep ? 'Save Step' : 'Add Step'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}
