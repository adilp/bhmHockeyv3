import {
  MIN_PASSWORD_LENGTH,
  PASSWORD_HINT,
  getMissingResetEmailHelp,
  getResetErrorMessage,
  isValidEmail,
  normalizeResetCode,
  validateNewPassword,
} from '../../utils/passwordReset';

describe('normalizeResetCode', () => {
  it('keeps a plain 6-digit code', () => {
    expect(normalizeResetCode('482913')).toBe('482913');
  });

  it('strips spaces and dashes from a pasted code', () => {
    expect(normalizeResetCode('482 913')).toBe('482913');
    expect(normalizeResetCode('482-913')).toBe('482913');
  });

  it('caps at six digits', () => {
    expect(normalizeResetCode('48291377')).toBe('482913');
  });

  it('drops non-digits entirely', () => {
    expect(normalizeResetCode('abc')).toBe('');
  });
});

describe('isValidEmail', () => {
  it('accepts a normal address, ignoring surrounding space', () => {
    expect(isValidEmail('  britt@example.com ')).toBe(true);
  });

  it.each(['', 'britt', 'britt@', '@example.com', 'britt@example', 'brit t@example.com'])(
    'rejects %p',
    (value) => {
      expect(isValidEmail(value)).toBe(false);
    }
  );
});

describe('validateNewPassword', () => {
  it('matches the API minimum of 8', () => {
    expect(MIN_PASSWORD_LENGTH).toBe(8);
  });

  it('accepts a long-enough matching password', () => {
    expect(validateNewPassword('rink-side-42', 'rink-side-42')).toBeNull();
  });

  it('accepts a password of exactly the minimum length', () => {
    const exact = 'x'.repeat(MIN_PASSWORD_LENGTH);
    expect(validateNewPassword(exact, exact)).toBeNull();
  });

  it('rejects a password shorter than the API minimum', () => {
    const short = 'x'.repeat(MIN_PASSWORD_LENGTH - 1);
    expect(validateNewPassword(short, short)).toMatch(/at least 8/);
  });

  it('rejects a mismatch', () => {
    expect(validateNewPassword('rink-side-42', 'rink-side-43')).toBe('Passwords do not match');
  });

  it('has a hint that states the minimum', () => {
    expect(PASSWORD_HINT).toContain(`${MIN_PASSWORD_LENGTH} characters`);
  });

  it('reports length before mismatch', () => {
    expect(validateNewPassword('abc', 'xyz')).toMatch(/at least/);
  });
});

describe('getMissingResetEmailHelp', () => {
  it('after Forgot Password, says the address may have no account and offers Sign Up', () => {
    const help = getMissingResetEmailHelp(false);

    expect(help.offerSignUp).toBe(true);
    expect(help.text).toMatch(/spam/i);
    expect(help.text).toMatch(/no account/i);
    expect(help.text).toMatch(/spelling/i);
    expect(help.text).toMatch(/sign up/i);
  });

  it('when the email came from sign-up (a deleted account), only mentions the spam folder', () => {
    const help = getMissingResetEmailHelp(true);

    expect(help.offerSignUp).toBe(false);
    expect(help.text).toMatch(/spam/i);
    expect(help.text).not.toMatch(/no account/i);
    expect(help.text).not.toMatch(/sign up/i);
  });
});

describe('getResetErrorMessage', () => {
  it('reads the message off an ApiError-shaped object', () => {
    expect(getResetErrorMessage({ message: 'This reset link or code is invalid', statusCode: 400 }, 'fallback'))
      .toBe('This reset link or code is invalid');
  });

  it('shows a password-rule rejection and a slow-down answer as the server worded them', () => {
    expect(getResetErrorMessage({ message: 'Password must be at least 8 characters.', statusCode: 400 }, 'fallback'))
      .toBe('Password must be at least 8 characters.');
    expect(getResetErrorMessage({ message: 'Too many attempts. Try again in 2 minutes.', statusCode: 429 }, 'fallback'))
      .toBe('Too many attempts. Try again in 2 minutes.');
  });

  it('falls back when there is no usable message', () => {
    expect(getResetErrorMessage(null, 'fallback')).toBe('fallback');
    expect(getResetErrorMessage({ message: '  ' }, 'fallback')).toBe('fallback');
    expect(getResetErrorMessage({ statusCode: 500 }, 'fallback')).toBe('fallback');
  });
});
