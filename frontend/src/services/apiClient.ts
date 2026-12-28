const ACCESS_TOKEN_KEY = 'flowforge_access_token';
const REFRESH_TOKEN_KEY = 'flowforge_refresh_token';

const RAW_BASE_URL = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? '';
export const API_BASE_URL = RAW_BASE_URL.replace(/\/+$/, '');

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
  return localStorage.getItem(ACCESS_TOKEN_KEY);
}

export function getRefreshToken(): string | null {
  return localStorage.getItem(REFRESH_TOKEN_KEY);
}

export function setTokens(accessToken: string, refreshToken?: string | null): void {
  localStorage.setItem(ACCESS_TOKEN_KEY, accessToken);
  if (refreshToken) {
    localStorage.setItem(REFRESH_TOKEN_KEY, refreshToken);
  }
}

export function clearTokens(): void {
  localStorage.removeItem(ACCESS_TOKEN_KEY);
  localStorage.removeItem(REFRESH_TOKEN_KEY);
}

type SessionExpiredListener = () => void;
let onSessionExpired: SessionExpiredListener | null = null;

export function registerSessionExpiredHandler(handler: SessionExpiredListener | null): void {
  onSessionExpired = handler;
}

let refreshPromise: Promise<string | null> | null = null;

async function refreshAccessToken(): Promise<string | null> {
  if (refreshPromise) return refreshPromise;

  const refreshToken = getRefreshToken();
  if (!refreshToken) return null;

  refreshPromise = (async () => {
    try {
      const response = await fetch(`${API_BASE_URL}/api/auth/refresh`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refreshToken }),
      });

      if (!response.ok) {
        clearTokens();
        return null;
      }

      const data = (await response.json()) as {
        accessToken: string;
        refreshToken?: string | null;
      };
      setTokens(data.accessToken, data.refreshToken);
      return data.accessToken;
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
    !SKIP_REFRESH_PATHS.some((p) => path.startsWith(p)) &&
    Boolean(getRefreshToken());

  if (shouldAttemptRefresh) {
    const nextToken = await refreshAccessToken();
    if (nextToken) {
      const retryHeaders = new Headers(headers);
      retryHeaders.set('Authorization', `Bearer ${nextToken}`);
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
