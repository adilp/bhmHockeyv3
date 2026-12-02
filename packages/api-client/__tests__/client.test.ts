/**
 * API client 401 handling.
 *
 * A 401 means "the saved login is dead": the client deletes it and the app
 * shows the login screen. That is right when the 401 is about the login that
 * is saved now, and wrong when it answers a request sent with a token that has
 * since been replaced. Deleting the saved login then throws away a good one -
 * the user sees a logout they did nothing to cause.
 */

let savedToken: string | null = null;
const mockGetItem = jest.fn(async (key: string) =>
  key === '@bhmhockey:authToken' ? savedToken : null
);
const mockSetItem = jest.fn(async (key: string, value: string) => {
  if (key === '@bhmhockey:authToken') savedToken = value;
});
const mockRemoveItem = jest.fn(async (key: string) => {
  if (key === '@bhmhockey:authToken') savedToken = null;
});

jest.mock('@react-native-async-storage/async-storage', () => ({
  setItem: mockSetItem,
  getItem: mockGetItem,
  removeItem: mockRemoveItem,
}));

// Capture the interceptors the client installs, and let tests drive requests
type Rejected = (error: unknown) => Promise<unknown>;
let onResponseError: Rejected;
const mockPost = jest.fn();

jest.mock('axios', () => ({
  create: jest.fn(() => ({
    interceptors: {
      request: { use: jest.fn() },
      response: {
        use: jest.fn((_ok: unknown, rejected: Rejected) => {
          onResponseError = rejected;
        }),
      },
    },
    post: mockPost,
  })),
}));

import { initializeApiClient } from '../src/client';
import { authService } from '../src/services/auth';

/** What axios hands the response interceptor when the server answers with an error. */
function serverError(status: number, sentWith: string | null, url = '/users/me', message = 'nope') {
  return {
    message: `Request failed with status code ${status}`,
    config: { url, headers: sentWith ? { Authorization: `Bearer ${sentWith}` } : {} },
    response: { status, data: { message } },
  };
}

describe('API client 401 handling', () => {
  const onAuthError = jest.fn();

  beforeEach(() => {
    jest.clearAllMocks();
    savedToken = null;
    initializeApiClient({ baseURL: 'http://localhost:5001/api', onAuthError });
  });

  it('ends the session when the saved token is refused', async () => {
    savedToken = 'token-a';

    await expect(onResponseError(serverError(401, 'token-a'))).rejects.toEqual({
      message: 'nope',
      statusCode: 401,
      errors: undefined,
    });

    expect(savedToken).toBeNull();
    expect(onAuthError).toHaveBeenCalledTimes(1);
  });

  it('ends the session on a 401 when nothing is saved (keeps the UI consistent)', async () => {
    await expect(onResponseError(serverError(401, 'token-a'))).rejects.toMatchObject({ statusCode: 401 });

    expect(onAuthError).toHaveBeenCalledTimes(1);
  });

  it('keeps the session when the refused token has since been replaced', async () => {
    // A request left with token-a; before its 401 came back the user signed in
    // again (or changed their password) and token-b was saved.
    savedToken = 'token-b';

    await expect(onResponseError(serverError(401, 'token-a'))).rejects.toMatchObject({ statusCode: 401 });

    expect(savedToken).toBe('token-b');
    expect(mockRemoveItem).not.toHaveBeenCalled();
    expect(onAuthError).not.toHaveBeenCalled();
  });

  it.each([400, 403, 404, 500, 503])('never ends the session on a %i', async (status) => {
    savedToken = 'token-a';

    await expect(onResponseError(serverError(status, 'token-a'))).rejects.toMatchObject({ statusCode: status });

    expect(savedToken).toBe('token-a');
    expect(onAuthError).not.toHaveBeenCalled();
  });

  it('never ends the session when the server could not be reached at all', async () => {
    savedToken = 'token-a';

    await expect(
      onResponseError({ message: 'Network Error', config: { url: '/users/me', headers: {} } })
    ).rejects.toMatchObject({ message: 'Network Error', statusCode: 500 });

    expect(savedToken).toBe('token-a');
    expect(onAuthError).not.toHaveBeenCalled();
  });

  it('passes the server\'s message through, e.g. a wrong current password (400)', async () => {
    savedToken = 'token-a';

    await expect(
      onResponseError(serverError(400, 'token-a', '/auth/change-password', 'Current password is incorrect'))
    ).rejects.toEqual({ message: 'Current password is incorrect', statusCode: 400, errors: undefined });

    expect(savedToken).toBe('token-a');
    expect(onAuthError).not.toHaveBeenCalled();
  });

  describe('while the password is being changed', () => {
    const request = { currentPassword: 'old-password', newPassword: 'new-password' };

    it('a 401 for another request does not end the session, and the new token is saved', async () => {
      savedToken = 'token-a';

      // The server has changed the password - token-a is dead - but the
      // response carrying token-b has not arrived yet.
      let finishChange!: (response: unknown) => void;
      mockPost.mockReturnValueOnce(new Promise((resolve) => { finishChange = resolve; }));
      const changing = authService.changePassword(request);

      // Meanwhile a background request that left with token-a is refused
      await expect(onResponseError(serverError(401, 'token-a', '/notifications/unread-count')))
        .rejects.toMatchObject({ statusCode: 401 });
      expect(savedToken).toBe('token-a');
      expect(onAuthError).not.toHaveBeenCalled();

      finishChange({ data: { message: 'Password changed successfully', token: 'token-b' } });
      await changing;

      expect(savedToken).toBe('token-b');
      expect(onAuthError).not.toHaveBeenCalled();
    });

    it('a 401 for the change itself does end the session', async () => {
      savedToken = 'token-a';
      mockPost.mockImplementationOnce(() =>
        // The real client rejects through the response interceptor
        onResponseError(serverError(401, 'token-a', '/auth/change-password'))
      );

      await expect(authService.changePassword(request)).rejects.toMatchObject({ statusCode: 401 });

      expect(savedToken).toBeNull();
      expect(onAuthError).toHaveBeenCalledTimes(1);
    });

    it('once the change is over, a refused saved token ends the session as usual', async () => {
      savedToken = 'token-a';
      mockPost.mockResolvedValueOnce({ data: { message: 'Password changed successfully', token: 'token-b' } });
      await authService.changePassword(request);

      await expect(onResponseError(serverError(401, 'token-b'))).rejects.toMatchObject({ statusCode: 401 });

      expect(savedToken).toBeNull();
      expect(onAuthError).toHaveBeenCalledTimes(1);
    });

    it('a failed change (wrong current password) leaves 401 handling working afterwards', async () => {
      savedToken = 'token-a';
      mockPost.mockRejectedValueOnce({ message: 'Current password is incorrect', statusCode: 400 });
      await expect(authService.changePassword(request)).rejects.toMatchObject({ statusCode: 400 });
      expect(savedToken).toBe('token-a');

      await expect(onResponseError(serverError(401, 'token-a'))).rejects.toMatchObject({ statusCode: 401 });

      expect(savedToken).toBeNull();
      expect(onAuthError).toHaveBeenCalledTimes(1);
    });
  });
});
