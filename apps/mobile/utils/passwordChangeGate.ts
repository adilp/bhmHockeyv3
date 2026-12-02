/**
 * After an app admin resets someone's password they are given a temporary one,
 * and the API marks the account `mustChangePassword` until they choose their
 * own. While that flag is set the app keeps the user on the Change Password
 * screen. The flag comes back from the server on every launch (GET /users/me),
 * so closing the app does not get around it.
 *
 * Kept out of the components so the rule is testable.
 */

export const CHANGE_PASSWORD_ROUTE = '/settings/change-password';

interface GateUser {
  mustChangePassword?: boolean;
}

/** True while this signed-in user has to choose a new password before anything else. */
export function mustChangePasswordNow(isAuthenticated: boolean, user: GateUser | null | undefined): boolean {
  return isAuthenticated && user?.mustChangePassword === true;
}

export function isOnChangePasswordScreen(segments: readonly string[]): boolean {
  return segments[0] === 'settings' && segments[1] === 'change-password';
}

/**
 * Whether the app should move the user to Change Password right now: they must
 * change it and are looking at anything else.
 */
export function shouldRedirectToChangePassword(
  isAuthenticated: boolean,
  user: GateUser | null | undefined,
  segments: readonly string[]
): boolean {
  return mustChangePasswordNow(isAuthenticated, user) && !isOnChangePasswordScreen(segments);
}

/**
 * Where to go once signed in: a forced password change first, then confirming
 * the email address (see emailVerificationGate.ts), otherwise the app.
 */
export function routeAfterSignIn(
  user: (GateUser & { emailVerified?: boolean }) | null | undefined
): '/settings/change-password' | '/verify-email' | '/(tabs)' {
  if (user?.mustChangePassword === true) {
    return CHANGE_PASSWORD_ROUTE;
  }
  return user?.emailVerified === false ? '/verify-email' : '/(tabs)';
}
