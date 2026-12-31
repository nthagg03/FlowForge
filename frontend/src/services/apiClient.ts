import type { AuthResponseDto } from '../types/api';

const RAW_BASE_URL = (import.meta.env?.VITE_API_BASE_URL as string | undefined) ?? '';
export const API_BASE_URL = RAW_BASE_URL.replace(/\/+$/, '');

// Keep the short-lived access token in JS memory only; refresh tokens live in an HttpOnly cookie.
let inMemoryAccessToken: string | null = null;

export class ApiError extends Error {
  status: number;
  fieldErrors?: Record<string, string[]>;

  constructor(status: number, message: string, fieldErrors?: Record<string, string[]>) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.fieldErrors = fieldErrors;
  }
}

export function getAccessToken(): string | null {
  return inMemoryAccessToken;
}

export function setAccessToken(accessToken: string): void {
  inMemoryAccessToken = accessToken;
}

export function clearTokens(): void {
  inMemoryAccessToken = null;
}

type SessionExpiredListener = () => void;
let onSessionExpired: SessionExpiredListener | null = null;

export function registerSessionExpiredHandler(handler: SessionExpiredListener | null): void {
  onSessionExpired = handler;
}

let refreshPromise: Promise<AuthResponseDto | null> | null = null;

export async function refreshSession(): Promise<AuthResponseDto | null> {
  if (refreshPromise) return refreshPromise;

  refreshPromise = (async () => {
    try {
      const response = await fetch(`${API_BASE_URL}/api/auth/refresh`, {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: '{}',
      });

      if (!response.ok) {
        clearTokens();
        return null;
      }

      const data = (await response.json()) as AuthResponseDto;
      setAccessToken(data.accessToken);
      return data;
    } catch {
      return null;
    } finally {
      refreshPromise = null;
    }
  })();

  return refreshPromise;
}

interface ProblemDetailsBody {
  detail?: string;
  title?: string;
  errors?: Record<string, string[]>;
}

async function parseError(response: Response): Promise<ApiError> {
  let message = `Request failed with status ${response.status}.`;
  let fieldErrors: Record<string, string[]> | undefined;

  try {
    const contentType = response.headers.get('content-type') ?? '';
    if (contentType.includes('json')) {
      const body = (await response.json()) as ProblemDetailsBody;
      if (body.errors && Object.keys(body.errors).length > 0) {
        fieldErrors = body.errors;
        const firstMessages = Object.values(body.errors).flat();
        message = firstMessages.join(' ');
      } else if (body.detail) {
        message = body.detail;
      } else if (body.title) {
        message = body.title;
      }
    } else {
      const text = (await response.text()).trim();
      if (text) message = text;
    }
  } catch {
    // Keep default status message when body cannot be parsed.
  }

  return new ApiError(response.status, message, fieldErrors);
}

const SKIP_REFRESH_PATHS = ['/api/auth/login', '/api/auth/register', '/api/auth/refresh'];

export interface RequestOptions extends Omit<RequestInit, 'body'> {
  body?: unknown;
  skipAuth?: boolean;
}

export async function apiRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const { body, skipAuth = false, headers: customHeaders, ...rest } = options;

  const headers = new Headers(customHeaders);
  if (body !== undefined && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  if (!skipAuth) {
    const token = getAccessToken();
    if (token) {
      headers.set('Authorization', `Bearer ${token}`);
    }
  }

  const doFetch = (reqHeaders: Headers) =>
    fetch(`${API_BASE_URL}${path}`, {
      ...rest,
      credentials: 'include',
      headers: reqHeaders,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    });

  let response: Response;
  try {
    response = await doFetch(headers);
  } catch {
    throw new ApiError(0, 'Unable to reach the FlowForge API. Please check that the backend is running.');
  }

  const shouldAttemptRefresh =
    response.status === 401 &&
    !skipAuth &&
    !SKIP_REFRESH_PATHS.some((p) => path.startsWith(p));

  if (shouldAttemptRefresh) {
    const refreshed = await refreshSession();
    if (refreshed?.accessToken) {
      const retryHeaders = new Headers(headers);
      retryHeaders.set('Authorization', `Bearer ${refreshed.accessToken}`);
      try {
        response = await doFetch(retryHeaders);
      } catch {
        throw new ApiError(0, 'Unable to reach the FlowForge API. Please check that the backend is running.');
      }
    } else {
      clearTokens();
      onSessionExpired?.();
      throw new ApiError(401, 'Your session has expired. Please sign in again.');
    }
  }

  if (!response.ok) {
    if (response.status === 401 && !skipAuth && !SKIP_REFRESH_PATHS.some((p) => path.startsWith(p))) {
      clearTokens();
      onSessionExpired?.();
    }
    throw await parseError(response);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  const contentType = response.headers.get('content-type') ?? '';
  if (contentType.includes('json')) {
    return (await response.json()) as T;
  }

  return (await response.text()) as T;
}
