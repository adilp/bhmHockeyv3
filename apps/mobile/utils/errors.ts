/**
 * The sentence to show the user after a failed request.
 *
 * The API client rejects with a plain `ApiError` ({ message, statusCode }),
 * not an `Error`, and never with `error.response`. When the server refused
 * the request (a 4xx answer) its message is written for the user - why a
 * password was rejected, that a game is full, how long to wait - and is shown
 * as it is.
 *
 * It is NOT shown when the request failed some other way: a server fault
 * (5xx), no connection, or a timeout. What comes back then is either the
 * server's internals or the HTTP library's own wording ("Request failed with
 * status code 500", "Network Error"), neither of which belongs on screen.
 * The caller's `fallback` is used instead.
 *
 * An error thrown inside the app (no status code) shows its own message.
 */
export function getErrorMessage(error: unknown, fallback: string): string {
  if (!error || typeof error !== 'object') {
    return fallback;
  }

  const { message, statusCode } = error as { message?: unknown; statusCode?: unknown };
  if (typeof message !== 'string' || message.trim().length === 0) {
    return fallback;
  }

  if (typeof statusCode === 'number') {
    const refusedByServer = statusCode >= 400 && statusCode < 500;
    if (!refusedByServer || isHttpLibraryWording(message)) {
      return fallback;
    }
  }

  return message;
}

function isHttpLibraryWording(message: string): boolean {
  return (
    /^Request failed with status code \d+/.test(message) ||
    /^Network Error$/i.test(message) ||
    /^timeout of \d+ms exceeded$/i.test(message)
  );
}
