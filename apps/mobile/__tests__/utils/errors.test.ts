import { getErrorMessage } from '../../utils/errors';

describe('getErrorMessage', () => {
  it('shows what the server said when it refused the request', () => {
    for (const statusCode of [400, 403, 404, 409, 429]) {
      expect(getErrorMessage({ message: 'This game is full', statusCode }, 'Fallback')).toBe('This game is full');
    }
  });

  it('never shows a server fault, a dropped connection or a timeout', () => {
    expect(getErrorMessage({ message: 'Npgsql.PostgresException: relation "Users"...', statusCode: 500 }, 'Fallback')).toBe('Fallback');
    expect(getErrorMessage({ message: 'Bad gateway', statusCode: 502 }, 'Fallback')).toBe('Fallback');
    // What the API client builds when there was no response at all
    expect(getErrorMessage({ message: 'Network Error', statusCode: 500 }, 'Fallback')).toBe('Fallback');
    expect(getErrorMessage({ message: 'timeout of 30000ms exceeded', statusCode: 500 }, 'Fallback')).toBe('Fallback');
  });

  it("does not show the HTTP library's own wording for a refusal with no message", () => {
    expect(getErrorMessage({ message: 'Request failed with status code 404', statusCode: 404 }, 'Fallback')).toBe('Fallback');
  });

  it('falls back when there is nothing usable', () => {
    expect(getErrorMessage(null, 'Fallback')).toBe('Fallback');
    expect(getErrorMessage(undefined, 'Fallback')).toBe('Fallback');
    expect(getErrorMessage('boom', 'Fallback')).toBe('Fallback');
    expect(getErrorMessage({ message: '   ', statusCode: 400 }, 'Fallback')).toBe('Fallback');
    expect(getErrorMessage({ statusCode: 400 }, 'Fallback')).toBe('Fallback');
  });

  it('never reads error.response, which the API client does not provide', () => {
    const axiosShaped = { response: { data: { message: 'From the old shape' } } };
    expect(getErrorMessage(axiosShaped, 'Fallback')).toBe('Fallback');
  });

  it('shows the message of an error raised inside the app', () => {
    expect(getErrorMessage(new Error('Pick a position first'), 'Fallback')).toBe('Pick a position first');
  });
});
