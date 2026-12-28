import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useState,
  type ReactNode,
} from 'react';
import {
  clearTokens,
  getAccessToken,
  getRefreshToken,
  registerSessionExpiredHandler,
  setTokens,
} from '../../services/apiClient';
import { authApi } from '../../services/authApi';
import { UserRole, type CurrentUserDto } from '../../types/api';

interface AuthContextValue {
  user: CurrentUserDto | null;
  loading: boolean;
  sessionExpiredMessage: string | null;
  clearSessionExpiredMessage: () => void;
  login: (email: string, password: string) => Promise<void>;
  register: (email: string, password: string) => Promise<void>;
  logout: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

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
      if (!getAccessToken() && !getRefreshToken()) {
        if (active) setLoading(false);
        return;
      }

      try {
        const me = await authApi.me();
        if (active) setUser(me);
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
    setTokens(response.accessToken, response.refreshToken);
    setSessionExpiredMessage(null);
    setUser({
      userId: response.userId,
      email: response.email,
      isAdmin: response.role === UserRole.Admin,
    });
  }, []);

  const register = useCallback(async (email: string, password: string) => {
    const response = await authApi.register(email, password);
    setTokens(response.accessToken, response.refreshToken);
    setSessionExpiredMessage(null);
    setUser({
      userId: response.userId,
      email: response.email,
      isAdmin: response.role === UserRole.Admin,
    });
  }, []);

  const logout = useCallback(async () => {
    const refreshToken = getRefreshToken();
    try {
      if (refreshToken && getAccessToken()) {
        await authApi.logout(refreshToken);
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

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used within AuthProvider');
  return ctx;
}
