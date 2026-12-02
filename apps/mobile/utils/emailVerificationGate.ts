/**
 * A new account has to confirm its email address before it can do anything
 * but look around: the server refuses everything else (403) until then. The
 * API marks the account `emailVerified: false` on the sign-up and login
 * responses and on GET /users/me, and while it does the app keeps the user on
 * the Confirm Email screen.
 *
 * Only an explicit `false` counts. Accounts that existed before confirmation
 * was introduced, and servers that predate it, send `true` or nothing.
 *
 * Kept out of the components so the rule is testable.
 */

export const VERIFY_EMAIL_ROUTE = '/verify-email';

/** Digits in the code the confirmation email carries. */
export const VERIFICATION_CODE_LENGTH = 6;

interface GateUser {
  emailVerified?: boolean;
  mustChangePassword?: boolean;
}

/** True while this signed-in user still has to confirm their email address. */
export function mustVerifyEmailNow(isAuthenticated: boolean, user: GateUser | null | undefined): boolean {
  return isAuthenticated && user?.emailVerified === false;
}

export function isOnVerifyEmailScreen(segments: readonly string[]): boolean {
  return segments[0] === 'verify-email';
}

/**
 * Whether the app should move the user to Confirm Email right now. A forced
 * password change (admin-issued temporary password) comes first: that screen
 * is left alone.
 */
export function shouldRedirectToVerifyEmail(
  isAuthenticated: boolean,
  user: GateUser | null | undefined,
  segments: readonly string[]
): boolean {
  if (!mustVerifyEmailNow(isAuthenticated, user) || isOnVerifyEmailScreen(segments)) {
    return false;
  }
  return user?.mustChangePassword !== true;
}

/** What the user typed, reduced to the digits of a code. */
export function normalizeVerificationCode(input: string): string {
  return input.replace(/\D/g, '').slice(0, VERIFICATION_CODE_LENGTH);
}
