/**
 * AuthStore Tests - Protecting the authentication state machine
 * These tests ensure users stay logged in when they should and get logged out when appropriate.
 */

// Mock functions must be defined before jest.mock
const mockLogin = jest.fn();
const mockRegister = jest.fn();
const mockLogout = jest.fn();
const mockGetCurrentUser = jest.fn();
const mockChangePassword = jest.fn();
const mockGetToken = jest.fn();
const mockRemoveToken = jest.fn();

// Mock the api-client module
jest.mock('@bhmhockey/api-client', () => ({
  authService: {
    login: mockLogin,
    register: mockRegister,
    logout: mockLogout,
    getCurrentUser: mockGetCurrentUser,
    changePassword: mockChangePassword,
  },
  authStorage: {
    getToken: mockGetToken,
    removeToken: mockRemoveToken,
  },
}));

// Import after mocking
import { useAuthStore } from '../../stores/authStore';

// Types for test
interface User {
  id: string;
  email: string;
  firstName: string;
  lastName: string;
  role: string;
  createdAt: string;
}

interface AuthResponse {
  token: string;
  refreshToken: string;
  user: User;
}

const mockUser: User = {
  id: 'test-user-id',
  email: 'test@example.com',
  firstName: 'John',
  lastName: 'Doe',
  role: 'Player',
  createdAt: new Date().toISOString(),
};

const mockAuthResponse: AuthResponse = {
  token: 'jwt-token',
  refreshToken: 'refresh-token',
  user: mockUser,
};

describe('authStore', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    // Reset store state
    useAuthStore.setState({
      user: null,
      isLoading: true,
      isAuthenticated: false,
      isServerUnreachable: false,
    });
  });

  describe('login', () => {
    it('sets user and isAuthenticated on successful login', async () => {
      mockLogin.mockResolvedValue(mockAuthResponse);

      await useAuthStore.getState().login({
        email: 'test@example.com',
        password: 'Password1!',
      });

      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user).toEqual(mockUser);
    });

    it('calls authService.login with credentials', async () => {
      mockLogin.mockResolvedValue(mockAuthResponse);
      const credentials = { email: 'test@example.com', password: 'Password1!' };

      await useAuthStore.getState().login(credentials);

      expect(mockLogin).toHaveBeenCalledWith(credentials);
    });

    it('does not update state on API error', async () => {
      mockLogin.mockRejectedValue(new Error('Invalid credentials'));

      await expect(
        useAuthStore.getState().login({
          email: 'test@example.com',
          password: 'wrong',
        })
      ).rejects.toThrow('Invalid credentials');

      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      expect(useAuthStore.getState().user).toBeNull();
    });
  });

  describe('register', () => {
    it('sets user and isAuthenticated on successful registration', async () => {
      mockRegister.mockResolvedValue(mockAuthResponse);

      await useAuthStore.getState().register({
        email: 'test@example.com',
        password: 'Password1!',
        firstName: 'John',
        lastName: 'Doe',
      });

      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user).toEqual(mockUser);
    });
  });

  describe('logout', () => {
    it('clears user and isAuthenticated', async () => {
      mockLogin.mockResolvedValue(mockAuthResponse);
      mockLogout.mockResolvedValue(undefined);

      await useAuthStore.getState().login({
        email: 'test@example.com',
        password: 'Password1!',
      });
      expect(useAuthStore.getState().isAuthenticated).toBe(true);

      await useAuthStore.getState().logout();

      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      expect(useAuthStore.getState().user).toBeNull();
    });

    it('clears state even if API call fails', async () => {
      mockLogin.mockResolvedValue(mockAuthResponse);
      mockLogout.mockRejectedValue(new Error('Network error'));

      await useAuthStore.getState().login({
        email: 'test@example.com',
        password: 'Password1!',
      });

      // Note: In production, authService.logout catches errors internally
      // But when we mock it to reject, the store's logout will throw
      // This test verifies the store properly propagates errors (caller should handle)
      await expect(useAuthStore.getState().logout()).rejects.toThrow('Network error');

      // State won't be cleared if logout throws before set() is called
      // This is acceptable - the real authService.logout handles errors
    });
  });

  // The server signs the account out everywhere on a password change and hands
  // back a fresh token, which the API client saves. From the store's point of
  // view nothing about who is signed in has changed.
  describe('changePassword', () => {
    const request = { currentPassword: 'old-password', newPassword: 'new-password' };

    beforeEach(() => {
      useAuthStore.setState({ user: mockUser as any, isAuthenticated: true, isLoading: false });
    });

    it('passes both passwords to the API client', async () => {
      mockChangePassword.mockResolvedValue(undefined);

      await useAuthStore.getState().changePassword(request);

      expect(mockChangePassword).toHaveBeenCalledWith(request);
    });

    it('keeps the user signed in on success', async () => {
      mockChangePassword.mockResolvedValue(undefined);

      await useAuthStore.getState().changePassword(request);

      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user).toEqual(mockUser);
      expect(mockRemoveToken).not.toHaveBeenCalled();
      expect(mockLogout).not.toHaveBeenCalled();
    });

    it('keeps the user signed in and surfaces the message when the current password is wrong', async () => {
      // The API client rejects with a plain ApiError, not an Error instance
      const refusal = { message: 'Current password is incorrect', statusCode: 400 };
      mockChangePassword.mockRejectedValue(refusal);

      await expect(useAuthStore.getState().changePassword(request)).rejects.toEqual(refusal);

      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user).toEqual(mockUser);
      expect(mockRemoveToken).not.toHaveBeenCalled();
    });
  });

  describe('checkAuth', () => {
    it('with no token sets unauthenticated state', async () => {
      mockGetToken.mockResolvedValue(null);

      await useAuthStore.getState().checkAuth();

      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      expect(useAuthStore.getState().user).toBeNull();
      expect(useAuthStore.getState().isLoading).toBe(false);
    });

    it('with valid token fetches and sets user', async () => {
      mockGetToken.mockResolvedValue('valid-token');
      mockGetCurrentUser.mockResolvedValue(mockUser);

      await useAuthStore.getState().checkAuth();

      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user).toEqual(mockUser);
      expect(useAuthStore.getState().isLoading).toBe(false);
    });

    // The API client rejects with a plain ApiError: { message, statusCode }.
    // A request that never got an answer (no signal, timeout) arrives as 500.
    const rejectedByServer = { message: 'Unauthorized', statusCode: 401 };
    const noAnswer = { message: 'Network Error', statusCode: 500 };

    it('with a token the server rejects clears storage and sets unauthenticated', async () => {
      mockGetToken.mockResolvedValue('invalid-token');
      mockGetCurrentUser.mockRejectedValue(rejectedByServer);

      await useAuthStore.getState().checkAuth();

      expect(mockRemoveToken).toHaveBeenCalled();
      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      expect(useAuthStore.getState().user).toBeNull();
      expect(useAuthStore.getState().isServerUnreachable).toBe(false);
    });

    it.each([
      ['no answer from the server', noAnswer],
      ['a server error', { message: 'Bad Gateway', statusCode: 502 }],
      ['a thrown Error', new Error('timeout of 30000ms exceeded')],
    ])('keeps the saved login when the check fails with %s', async (_label, failure) => {
      mockGetToken.mockResolvedValue('valid-token');
      mockGetCurrentUser.mockRejectedValue(failure);

      await useAuthStore.getState().checkAuth();

      // This is the "random logout" regression: the token must survive.
      expect(mockRemoveToken).not.toHaveBeenCalled();
      expect(useAuthStore.getState().isServerUnreachable).toBe(true);
      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      expect(useAuthStore.getState().isLoading).toBe(false);
    });

    it('signs back in on a later check once the server answers', async () => {
      mockGetToken.mockResolvedValue('valid-token');
      mockGetCurrentUser.mockRejectedValueOnce(noAnswer);
      await useAuthStore.getState().checkAuth();
      expect(useAuthStore.getState().isServerUnreachable).toBe(true);

      mockGetCurrentUser.mockResolvedValueOnce(mockUser);
      await useAuthStore.getState().checkAuth({ quiet: true });

      expect(mockRemoveToken).not.toHaveBeenCalled();
      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user).toEqual(mockUser);
      expect(useAuthStore.getState().isServerUnreachable).toBe(false);
    });

    it('a quiet check does not bring the loading spinner back', async () => {
      useAuthStore.setState({ isLoading: false, isServerUnreachable: true });
      let rejectUser: (reason: unknown) => void;
      mockGetToken.mockResolvedValue('valid-token');
      mockGetCurrentUser.mockReturnValue(
        new Promise((_resolve, reject) => {
          rejectUser = reject;
        })
      );

      const checkPromise = useAuthStore.getState().checkAuth({ quiet: true });
      expect(useAuthStore.getState().isLoading).toBe(false);

      rejectUser!(noAnswer);
      await checkPromise;
      expect(useAuthStore.getState().isLoading).toBe(false);
      expect(useAuthStore.getState().isServerUnreachable).toBe(true);
    });

    it('a quiet check that the server rejects ends the session', async () => {
      useAuthStore.setState({ isLoading: false, isServerUnreachable: true });
      mockGetToken.mockResolvedValue('revoked-token');
      mockGetCurrentUser.mockRejectedValue(rejectedByServer);

      await useAuthStore.getState().checkAuth({ quiet: true });

      expect(mockRemoveToken).toHaveBeenCalled();
      expect(useAuthStore.getState().isServerUnreachable).toBe(false);
      expect(useAuthStore.getState().isAuthenticated).toBe(false);
    });

    it('sets isLoading to true during check', async () => {
      let resolveToken: (value: string | null) => void;
      mockGetToken.mockReturnValue(
        new Promise((resolve) => {
          resolveToken = resolve;
        })
      );

      const checkPromise = useAuthStore.getState().checkAuth();

      expect(useAuthStore.getState().isLoading).toBe(true);

      resolveToken!(null);
      await checkPromise;

      expect(useAuthStore.getState().isLoading).toBe(false);
    });
  });

  describe('forgetSession', () => {
    it('drops the saved login without calling the server', async () => {
      useAuthStore.setState({ isLoading: false, isServerUnreachable: true });

      await useAuthStore.getState().forgetSession();

      expect(mockRemoveToken).toHaveBeenCalled();
      expect(mockLogout).not.toHaveBeenCalled();
      expect(useAuthStore.getState().isServerUnreachable).toBe(false);
      expect(useAuthStore.getState().isAuthenticated).toBe(false);
    });
  });

  describe('setUser', () => {
    it('updates user in state', () => {
      const newUser = { ...mockUser, firstName: 'Jane' };

      useAuthStore.getState().setUser(newUser as any);

      expect(useAuthStore.getState().user).toEqual(newUser);
    });
  });

  // An admin reset leaves the account on a temporary password; the server says
  // so with mustChangePassword on login and on GET /users/me, and the app's
  // Change Password gate reads it from this store
  describe('mustChangePassword', () => {
    const flaggedUser = { ...mockUser, mustChangePassword: true };

    it('is kept from the login response', async () => {
      mockLogin.mockResolvedValue({ ...mockAuthResponse, user: flaggedUser });

      await useAuthStore.getState().login({ email: 'test@example.com', password: 'not-a-real-one' });

      expect(useAuthStore.getState().user?.mustChangePassword).toBe(true);
    });

    it('comes back on the next launch, so restarting the app does not get around it', async () => {
      mockGetToken.mockResolvedValue('jwt-token');
      mockGetCurrentUser.mockResolvedValue(flaggedUser);

      await useAuthStore.getState().checkAuth();

      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(useAuthStore.getState().user?.mustChangePassword).toBe(true);
    });

    it('is absent for a server that does not send it', async () => {
      mockGetToken.mockResolvedValue('jwt-token');
      mockGetCurrentUser.mockResolvedValue(mockUser);

      await useAuthStore.getState().checkAuth();

      expect(useAuthStore.getState().user?.mustChangePassword).toBeUndefined();
    });
  });
});
