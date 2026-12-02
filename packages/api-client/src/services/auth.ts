import type {
  LoginRequest,
  RegisterRequest,
  AuthResponse,
  User,
  ChangePasswordRequest,
  ChangePasswordResponse,
  ForgotPasswordRequest,
  ForgotPasswordResponse,
  PasswordResetRequest,
  ConfirmPasswordResetRequest,
  PasswordResetMessageResponse,
  EmailVerificationResponse,
} from '@bhmhockey/shared';
import { apiClient, withTokenRotation } from '../client';
import { authStorage } from '../storage/auth';

/**
 * Authentication service
 */
export const authService = {
  /**
   * Register a new user
   */
  async register(data: RegisterRequest): Promise<AuthResponse> {
    const response = await apiClient.instance.post<AuthResponse>('/auth/register', data);
    await authStorage.setToken(response.data.token);
    await authStorage.setRefreshToken(response.data.refreshToken);
    return response.data;
  },

  /**
   * Login user
   */
  async login(data: LoginRequest): Promise<AuthResponse> {
    const response = await apiClient.instance.post<AuthResponse>('/auth/login', data);
    await authStorage.setToken(response.data.token);
    await authStorage.setRefreshToken(response.data.refreshToken);
    return response.data;
  },

  /**
   * Logout user
   */
  async logout(): Promise<void> {
    try {
      await apiClient.instance.post('/auth/logout');
    } catch (error) {
      // Ignore errors on logout
      console.error('Logout error:', error);
    } finally {
      await authStorage.removeToken();
    }
  },

  /**
   * Get current user profile
   */
  async getCurrentUser(): Promise<User> {
    const response = await apiClient.instance.get<User>('/users/me');
    return response.data;
  },

  /**
   * Update push notification token
   */
  async updatePushToken(token: string): Promise<void> {
    await apiClient.instance.put('/users/me/push-token', { pushToken: token });
  },

  /**
   * Check if user is authenticated
   */
  async isAuthenticated(): Promise<boolean> {
    const token = await authStorage.getToken();
    return !!token;
  },

  /**
   * Change password for the current user.
   *
   * The server ends every earlier login token when the password changes,
   * including the one this request was sent with, and returns a fresh one.
   * Saving it here is what keeps this device signed in. (A server that
   * predates this sends no token; the saved one is then still good.)
   */
  async changePassword(data: ChangePasswordRequest): Promise<void> {
    await withTokenRotation(async () => {
      const response = await apiClient.instance.post<ChangePasswordResponse>(
        '/auth/change-password',
        data
      );
      const token = response?.data?.token;
      if (typeof token === 'string' && token.length > 0) {
        await authStorage.setToken(token);
      }
    });
  },

  /**
   * Request password reset (notifies admin)
   */
  async forgotPassword(data: ForgotPasswordRequest): Promise<ForgotPasswordResponse> {
    const response = await apiClient.instance.post<ForgotPasswordResponse>(
      '/auth/forgot-password',
      data
    );
    return response.data;
  },

  /**
   * Email a reset link and 6-digit code. Resolves with the same message whether
   * or not the address has an account.
   */
  async requestPasswordReset(data: PasswordResetRequest): Promise<PasswordResetMessageResponse> {
    const response = await apiClient.instance.post<PasswordResetMessageResponse>(
      '/auth/password-reset/request',
      data
    );
    return response.data;
  },

  /**
   * Set a new password with the link token, or the email plus code.
   * Rejects with the server's message when the token or code is invalid or expired.
   */
  async confirmPasswordReset(data: ConfirmPasswordResetRequest): Promise<PasswordResetMessageResponse> {
    const response = await apiClient.instance.post<PasswordResetMessageResponse>(
      '/auth/password-reset/confirm',
      data
    );
    return response.data;
  },

  /**
   * Email the signed-in account a fresh confirmation link and code.
   * Rejects with the server's message when asked too often.
   */
  async sendVerificationEmail(): Promise<EmailVerificationResponse> {
    const response = await apiClient.instance.post<EmailVerificationResponse>(
      '/auth/email-verification/send'
    );
    return response.data;
  },

  /**
   * Confirm the signed-in account's email address with the 6-digit code.
   * Rejects with the server's message when the code is wrong or expired.
   */
  async confirmEmail(code: string): Promise<EmailVerificationResponse> {
    const response = await apiClient.instance.post<EmailVerificationResponse>(
      '/auth/email-verification/confirm',
      { code }
    );
    return response.data;
  },
};
