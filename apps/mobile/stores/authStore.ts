import { create } from 'zustand';
import { authService, authStorage } from '@bhmhockey/api-client';
import type { User, LoginRequest, RegisterRequest, ChangePasswordRequest } from '@bhmhockey/shared';

interface AuthState {
  user: User | null;
  isLoading: boolean;
  isAuthenticated: boolean;
  /**
   * A saved login exists but the server could not be reached to confirm it.
   * The login is kept; the launch screen offers a retry instead of the login form.
   */
  isServerUnreachable: boolean;

  // Actions
  login: (credentials: LoginRequest) => Promise<void>;
  register: (data: RegisterRequest) => Promise<void>;
  logout: () => Promise<void>;
  /**
   * Changes the password. Every other device is signed out; this one stays
   * signed in on the fresh token the server returns (saved by the API client).
   * Rejects with the server's `ApiError` (e.g. wrong current password).
   */
  changePassword: (data: ChangePasswordRequest) => Promise<void>;
  /** `quiet` re-checks without switching the launch screen back to its spinner. */
  checkAuth: (options?: { quiet?: boolean }) => Promise<void>;
  /** Drop the saved login without calling the server (which may be unreachable). */
  forgetSession: () => Promise<void>;
  setUser: (user: User) => void;
}

/**
 * True only when the server itself said the saved login is no good. The API
 * client rejects with a plain `ApiError`; a timeout, no signal, or a server
 * error all arrive with some other status and must NOT end the session.
 */
function isSessionRejected(error: unknown): boolean {
  return (
    typeof error === 'object' &&
    error !== null &&
    (error as { statusCode?: unknown }).statusCode === 401
  );
}

export const useAuthStore = create<AuthState>((set) => ({
  user: null,
  isLoading: true,
  isAuthenticated: false,
  isServerUnreachable: false,

  login: async (credentials: LoginRequest) => {
    const response = await authService.login(credentials);
    set({
      user: response.user,
      isAuthenticated: true,
      isServerUnreachable: false
    });
  },

  register: async (data: RegisterRequest) => {
    const response = await authService.register(data);
    set({
      user: response.user,
      isAuthenticated: true,
      isServerUnreachable: false
    });
  },

  logout: async () => {
    await authService.logout();
    set({
      user: null,
      isAuthenticated: false,
      isServerUnreachable: false
    });
  },

  changePassword: async (data: ChangePasswordRequest) => {
    // Deliberately no state change: the user and their signed-in status are
    // the same before and after, only the saved token is swapped underneath.
    await authService.changePassword(data);
  },

  checkAuth: async (options) => {
    if (!options?.quiet) {
      set({ isLoading: true });
    }
    const token = await authStorage.getToken();

    if (!token) {
      set({ isAuthenticated: false, user: null, isLoading: false, isServerUnreachable: false });
      return;
    }

    try {
      // Verify token is valid by fetching current user
      const user = await authService.getCurrentUser();
      set({
        user,
        isAuthenticated: true,
        isLoading: false,
        isServerUnreachable: false
      });
    } catch (error) {
      if (isSessionRejected(error)) {
        // The server refused the token, so it really is invalid: clear it
        await authStorage.removeToken();
        set({
          user: null,
          isAuthenticated: false,
          isLoading: false,
          isServerUnreachable: false
        });
        return;
      }

      // Anything else (no signal, timeout, server restarting) says nothing
      // about the token. Deleting it here logged people out for good whenever
      // the app was opened at a bad moment, so keep it and let them retry.
      set({
        user: null,
        isAuthenticated: false,
        isLoading: false,
        isServerUnreachable: true
      });
    }
  },

  forgetSession: async () => {
    await authStorage.removeToken();
    set({
      user: null,
      isAuthenticated: false,
      isLoading: false,
      isServerUnreachable: false
    });
  },

  setUser: (user: User) => {
    set({ user });
  },
}));
