import axios, { AxiosInstance, AxiosError, InternalAxiosRequestConfig } from 'axios';
import { authStorage } from './storage/auth';
import type { ApiError } from '@bhmhockey/shared';

let apiInstance: AxiosInstance | null = null;

interface ApiClientConfig {
  baseURL: string;
  onAuthError?: () => void;
}

/**
 * Requests that replace the saved token while they run. Changing the password
 * ends every earlier token on the server, this device's included, and the
 * response carries the replacement.
 */
const TOKEN_ROTATING_PATHS = ['/auth/change-password'];

let tokenRotationsInFlight = 0;

/**
 * Run a request that replaces the saved token, including saving the new one.
 *
 * While it runs, the old token is already dead on the server but still the one
 * saved here, so any other request in flight comes back 401. That 401 says
 * nothing about the session the user is about to have, and must not end it.
 */
export async function withTokenRotation<T>(work: () => Promise<T>): Promise<T> {
  tokenRotationsInFlight++;
  try {
    return await work();
  } finally {
    tokenRotationsInFlight--;
  }
}

/** The bearer token a request was sent with, if any. */
function sentToken(config?: InternalAxiosRequestConfig): string | null {
  const header = config?.headers?.Authorization;
  if (typeof header !== 'string' || !header.startsWith('Bearer ')) {
    return null;
  }
  return header.slice('Bearer '.length);
}

/**
 * Does this 401 mean the saved login is dead?
 *
 * Usually yes. Not when it answers a request that was sent with a token which
 * has since been replaced (signed in again, or password changed) - deleting
 * the saved login then would throw away a good one. And not while the token
 * is being replaced, unless it is the replacing request itself that failed.
 */
async function endsSavedSession(config?: InternalAxiosRequestConfig): Promise<boolean> {
  const isRotationRequest = TOKEN_ROTATING_PATHS.some((path) => config?.url === path);
  if (tokenRotationsInFlight > 0 && !isRotationRequest) {
    return false;
  }

  const sent = sentToken(config);
  const saved = await authStorage.getToken();
  if (sent && saved && sent !== saved) {
    return false;
  }

  return true;
}

/**
 * Initialize the API client with configuration
 */
export function initializeApiClient(config: ApiClientConfig): void {
  apiInstance = axios.create({
    baseURL: config.baseURL,
    timeout: 30000,
    headers: {
      'Content-Type': 'application/json',
    },
  });

  // Request interceptor to add auth token
  apiInstance.interceptors.request.use(
    async (axiosConfig) => {
      const token = await authStorage.getToken();
      if (token) {
        axiosConfig.headers.Authorization = `Bearer ${token}`;
      }
      return axiosConfig;
    },
    (error) => Promise.reject(error)
  );

  // Response interceptor for error handling
  apiInstance.interceptors.response.use(
    (response) => response,
    async (error: AxiosError<ApiError>) => {
      // Handle 401 unauthorized: the server says the saved login is no good
      if (error.response?.status === 401 && (await endsSavedSession(error.config))) {
        await authStorage.removeToken();
        config.onAuthError?.();
      }

      // Transform error response
      const apiError: ApiError = {
        message: error.response?.data?.message || error.message || 'An error occurred',
        statusCode: error.response?.status || 500,
        errors: error.response?.data?.errors,
      };
      const code = error.response?.data?.code;
      if (typeof code === 'string') {
        apiError.code = code;
      }

      return Promise.reject(apiError);
    }
  );

  console.log('✅ API Client initialized:', config.baseURL);
}

/**
 * Get the API client instance
 */
export function getApiClient(): AxiosInstance {
  if (!apiInstance) {
    throw new Error('API client not initialized. Call initializeApiClient() first.');
  }
  return apiInstance;
}

// Export for convenience
export const apiClient = {
  get instance() {
    return getApiClient();
  },
};
