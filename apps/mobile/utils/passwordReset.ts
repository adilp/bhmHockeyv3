/**
 * Validation for new passwords (sign-up, change password, email reset) and the
 * reset code. Kept out of the components so the rules are testable and match
 * the API (minimum 8 characters, 6-digit code).
 *
 * The API has more rules than length - it refuses very common passwords and
 * ones built from your name or email - and says which in its error message, so
 * every screen must show the server's message (getResetErrorMessage).
 */

export const RESET_CODE_LENGTH = 6;
export const MIN_PASSWORD_LENGTH = 8;

/** Shown under or inside new-password fields. */
export const PASSWORD_HINT = `At least ${MIN_PASSWORD_LENGTH} characters. Avoid common passwords and your own name.`;

/**
 * Digits only, capped at the code length - so a code pasted as "123 456" or
 * "123-456" from an email still works.
 */
export function normalizeResetCode(input: string): string {
  return input.replace(/\D/g, '').slice(0, RESET_CODE_LENGTH);
}

export function isValidEmail(email: string): boolean {
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email.trim());
}

export interface MissingResetEmailHelp {
  text: string;
  /** Whether to show a way to the Sign Up screen under the text. */
  offerSignUp: boolean;
}

export const RESET_EMAIL_CHECK_SPAM = 'No email after a few minutes? Check your spam or junk folder.';
export const RESET_EMAIL_MAYBE_NO_ACCOUNT =
  'There may be no account for this address - check the spelling, or sign up.';

/**
 * What to tell someone on the "enter your code" step whose email has not
 * arrived.
 *
 * The server answers a reset request the same way for every address, so the
 * app cannot know whether an account exists: the usual reasons are a spam
 * folder or an address with no account (a typo, or a different one used at
 * sign-up), and that person needs a way to Sign Up from here.
 *
 * `emailAlreadySent` is the other way in: sign-up with a deleted account's
 * address has already emailed the code, so an account certainly exists and
 * pointing at Sign Up would send the person round in a circle.
 */
export function getMissingResetEmailHelp(emailAlreadySent: boolean): MissingResetEmailHelp {
  if (emailAlreadySent) {
    return { text: RESET_EMAIL_CHECK_SPAM, offerSignUp: false };
  }
  return { text: `${RESET_EMAIL_CHECK_SPAM} ${RESET_EMAIL_MAYBE_NO_ACCOUNT}`, offerSignUp: true };
}

/**
 * The first problem with a new password, or null when it's acceptable.
 */
export function validateNewPassword(password: string, confirmPassword: string): string | null {
  if (password.length < MIN_PASSWORD_LENGTH) {
    return `Password must be at least ${MIN_PASSWORD_LENGTH} characters`;
  }
  if (password !== confirmPassword) {
    return 'Passwords do not match';
  }
  return null;
}

/**
 * The API client rejects with a plain ApiError object, not an Error, so read
 * its message directly and fall back when there isn't one.
 */
export function getResetErrorMessage(error: unknown, fallback: string): string {
  const message = (error as { message?: unknown } | null)?.message;
  return typeof message === 'string' && message.trim().length > 0 ? message : fallback;
}
