import assert from 'node:assert/strict';
import { afterEach, beforeEach, describe, it } from 'node:test';
import {
  ApiError,
  apiRequest,
  clearTokens,
  getAccessToken,
  refreshSession,
  registerSessionExpiredHandler,
  setAccessToken,
} from './apiClient.ts';

const originalFetch = globalThis.fetch;
const originalLocalStorage = globalThis.localStorage;

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('apiClient token refresh and memory storage', () => {
  beforeEach(() => {
    clearTokens();
    registerSessionExpiredHandler(null);
  });

  afterEach(() => {
    globalThis.fetch = originalFetch;
    Object.defineProperty(globalThis, 'localStorage', {
      value: originalLocalStorage,
      configurable: true,
      writable: true,
    });
    clearTokens();
    registerSessionExpiredHandler(null);
  });

  it('deduplicates concurrent 401 refreshes and retries both requests with the new token', async () => {
    setAccessToken('expired-token');
    let refreshCalls = 0;
    const seenAuthHeaders: string[] = [];

    globalThis.fetch = async (input, init) => {
      const url = String(input);
      const headers = new Headers(init?.headers);

      if (url.endsWith('/api/auth/refresh')) {
        refreshCalls += 1;
        assert.equal(init?.credentials, 'include');
        assert.equal(init?.body, '{}');
        await new Promise((resolve) => setTimeout(resolve, 15));
        return jsonResponse({
          accessToken: 'fresh-token',
          expiresAtUtc: new Date().toISOString(),
          userId: 1,
          email: 'alice@example.com',
          role: 0,
        });
      }

      const auth = headers.get('Authorization') ?? '';
      seenAuthHeaders.push(auth);
      if (auth === 'Bearer expired-token') {
        return jsonResponse({ detail: 'Token expired' }, 401);
      }

      return jsonResponse({ ok: true, url });
    };

    const [first, second] = await Promise.all([
      apiRequest<{ ok: boolean }>('/api/workflows'),
      apiRequest<{ ok: boolean }>('/api/dashboard/summary'),
    ]);

    assert.equal(first.ok, true);
    assert.equal(second.ok, true);
    assert.equal(refreshCalls, 1);
    assert.equal(getAccessToken(), 'fresh-token');
    assert.deepEqual(
      seenAuthHeaders.filter((h) => h === 'Bearer fresh-token'),
      ['Bearer fresh-token', 'Bearer fresh-token'],
    );
  });

  it('clears memory token and invokes sessionExpired handler when refresh fails', async () => {
    setAccessToken('expired-token');
    let expiredCalls = 0;
    registerSessionExpiredHandler(() => {
      expiredCalls += 1;
    });

    globalThis.fetch = async (input) => {
      const url = String(input);
      if (url.endsWith('/api/auth/refresh')) {
        return jsonResponse({ detail: 'Refresh token invalid' }, 401);
      }
      return jsonResponse({ detail: 'Unauthorized' }, 401);
    };

    await assert.rejects(
      () => apiRequest('/api/workflows'),
      (err: unknown) => err instanceof ApiError && err.status === 401,
    );

    assert.equal(getAccessToken(), null);
    assert.equal(expiredCalls, 1);
  });

  it('does not attempt token refresh on 401 from login endpoint', async () => {
    let refreshCalls = 0;
    let expiredCalls = 0;
    registerSessionExpiredHandler(() => {
      expiredCalls += 1;
    });

    globalThis.fetch = async (input) => {
      if (String(input).endsWith('/api/auth/refresh')) {
        refreshCalls += 1;
      }
      return jsonResponse({ detail: 'Invalid email or password.' }, 401);
    };

    await assert.rejects(
      () => apiRequest('/api/auth/login', { method: 'POST', body: { email: 'a@b.com', password: 'wrong' }, skipAuth: true }),
      (err: unknown) => err instanceof ApiError && err.status === 401 && err.message === 'Invalid email or password.',
    );

    assert.equal(refreshCalls, 0);
    assert.equal(expiredCalls, 0);
  });

  it('never writes tokens to localStorage', async () => {
    let localStorageWrites = 0;
    Object.defineProperty(globalThis, 'localStorage', {
      value: {
        getItem: () => null,
        setItem: () => {
          localStorageWrites += 1;
        },
        removeItem: () => {
          localStorageWrites += 1;
        },
      },
      configurable: true,
      writable: true,
    });

    globalThis.fetch = async () =>
      jsonResponse({
        accessToken: 'memory-only-token',
        expiresAtUtc: new Date().toISOString(),
        userId: 1,
        email: 'alice@example.com',
        role: 0,
      });

    setAccessToken('initial-token');
    const refreshed = await refreshSession();

    assert.equal(refreshed?.accessToken, 'memory-only-token');
    assert.equal(getAccessToken(), 'memory-only-token');
    assert.equal(localStorageWrites, 0);
  });
});
