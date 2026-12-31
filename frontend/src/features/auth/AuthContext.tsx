import { useCallback, useEffect, useState, type ReactNode } from 'react';
import {
  clearTokens,
  getAccessToken,
  refreshSession,
  registerSessionExpiredHandler,
  setAccessToken,
} from '../../services/apiClient';
import { authApi } from '../../services/authApi';
import { UserRole, type CurrentUserDto } from '../../types/api';
import { AuthContext } from './useAuth';

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<CurrentUserDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [sessionExpiredMessage, setSessionExpiredMessage] = useState<string | null>(null);

  const handleSessionExpired = useCallback(() => {
    setUser(null);
    setSessionExpiredMessage('Your session has expired. Please sign in again.');
  }, []);

  useEffect(() => {
    registerSessionExpiredHandler(handleSessionExpired);
    return () => registerSessionExpiredHandler(null);
  }, [handleSessionExpired]);

  useEffect(() => {
    let active = true;

    async function restoreSession() {
      try {
        if (getAccessToken()) {
          const me = await authApi.me();
          if (active) setUser(me);
          return;
        }

        const refreshed = await refreshSession();
        if (!active) return;

        if (refreshed) {
          setUser({
            userId: refreshed.userId,
            email: refreshed.email,
            isAdmin: refreshed.role === UserRole.Admin,
          });
        } else {
          setUser(null);
        }
      } catch {
        clearTokens();
        if (active) setUser(null);
      } finally {
        if (active) setLoading(false);
      }
    }

    void restoreSession();
    return () => {
      active = false;
    };
  }, []);

  const login = useCallback(async (email: string, password: string) => {
    const response = await authApi.login(email, password);
    setAccessToken(response.accessToken);
    setSessionExpiredMessage(null);
    setUser({
      userId: response.userId,
      email: response.email,
      isAdmin: response.role === UserRole.Admin,
    });
  }, []);

  const register = useCallback(async (email: string, password: string) => {
    const response = await authApi.register(email, password);
    setAccessToken(response.accessToken);
    setSessionExpiredMessage(null);
    setUser({
      userId: response.userId,
      email: response.email,
      isAdmin: response.role === UserRole.Admin,
    });
  }, []);

  const logout = useCallback(async () => {
    try {
      if (getAccessToken()) {
        await authApi.logout();
      }
    } catch {
      // Clear local session even if server logout fails.
    } finally {
      clearTokens();
      setUser(null);
      setSessionExpiredMessage(null);
    }
  }, []);

  const clearSessionExpiredMessage = useCallback(() => {
    setSessionExpiredMessage(null);
  }, []);

  return (
    <AuthContext.Provider
      value={{
        user,
        loading,
        sessionExpiredMessage,
        clearSessionExpiredMessage,
        login,
        register,
        logout,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
}
