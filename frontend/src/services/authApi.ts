import type { AuthResponseDto, CurrentUserDto } from '../types/api';
import { apiRequest } from './apiClient';

export const authApi = {
  register: (email: string, password: string) =>
    apiRequest<AuthResponseDto>('/api/auth/register', {
      method: 'POST',
      body: { email, password },
      skipAuth: true,
    }),

  login: (email: string, password: string) =>
    apiRequest<AuthResponseDto>('/api/auth/login', {
      method: 'POST',
      body: { email, password },
      skipAuth: true,
    }),

  logout: (refreshToken: string) =>
    apiRequest<void>('/api/auth/logout', {
      method: 'POST',
      body: { refreshToken },
    }),

  me: () => apiRequest<CurrentUserDto>('/api/auth/me'),
};
