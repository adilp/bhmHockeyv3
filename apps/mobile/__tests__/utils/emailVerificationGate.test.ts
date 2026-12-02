import {
  VERIFY_EMAIL_ROUTE,
  isOnVerifyEmailScreen,
  mustVerifyEmailNow,
  normalizeVerificationCode,
  shouldRedirectToVerifyEmail,
} from '../../utils/emailVerificationGate';
import { routeAfterSignIn, shouldRedirectToChangePassword } from '../../utils/passwordChangeGate';

describe('emailVerificationGate', () => {
  describe('mustVerifyEmailNow', () => {
    it('holds a signed-in account the server marks unconfirmed', () => {
      expect(mustVerifyEmailNow(true, { emailVerified: false })).toBe(true);
    });

    it('does not hold a confirmed account', () => {
      expect(mustVerifyEmailNow(true, { emailVerified: true })).toBe(false);
    });

    it('does not hold an account when the server says nothing (older server, older account data)', () => {
      expect(mustVerifyEmailNow(true, {})).toBe(false);
      expect(mustVerifyEmailNow(true, null)).toBe(false);
      expect(mustVerifyEmailNow(true, undefined)).toBe(false);
    });

    it('does nothing while signed out', () => {
      expect(mustVerifyEmailNow(false, { emailVerified: false })).toBe(false);
    });
  });

  describe('shouldRedirectToVerifyEmail', () => {
    const unconfirmed = { emailVerified: false };

    it('moves an unconfirmed account off every other screen', () => {
      expect(shouldRedirectToVerifyEmail(true, unconfirmed, ['(tabs)', 'home'])).toBe(true);
      expect(shouldRedirectToVerifyEmail(true, unconfirmed, ['events', '123'])).toBe(true);
      expect(shouldRedirectToVerifyEmail(true, unconfirmed, [])).toBe(true);
    });

    it('leaves the Confirm Email screen alone', () => {
      expect(isOnVerifyEmailScreen(['verify-email'])).toBe(true);
      expect(shouldRedirectToVerifyEmail(true, unconfirmed, ['verify-email'])).toBe(false);
    });

    it('lets a forced password change go first', () => {
      const both = { emailVerified: false, mustChangePassword: true };
      expect(shouldRedirectToVerifyEmail(true, both, ['settings', 'change-password'])).toBe(false);
      expect(shouldRedirectToVerifyEmail(true, both, ['(tabs)', 'home'])).toBe(false);
      expect(shouldRedirectToChangePassword(true, both, ['(tabs)', 'home'])).toBe(true);
    });

    it('never moves a confirmed or signed-out user', () => {
      expect(shouldRedirectToVerifyEmail(true, { emailVerified: true }, ['(tabs)'])).toBe(false);
      expect(shouldRedirectToVerifyEmail(false, unconfirmed, ['(auth)', 'login'])).toBe(false);
    });
  });

  describe('routeAfterSignIn', () => {
    it('sends an unconfirmed account to Confirm Email', () => {
      expect(routeAfterSignIn({ emailVerified: false })).toBe(VERIFY_EMAIL_ROUTE);
    });

    it('sends a temporary password to Change Password first', () => {
      expect(routeAfterSignIn({ emailVerified: false, mustChangePassword: true })).toBe('/settings/change-password');
    });

    it('sends everyone else into the app', () => {
      expect(routeAfterSignIn({ emailVerified: true })).toBe('/(tabs)');
      expect(routeAfterSignIn({})).toBe('/(tabs)');
      expect(routeAfterSignIn(null)).toBe('/(tabs)');
    });
  });

  describe('normalizeVerificationCode', () => {
    it('keeps only the digits, at most six', () => {
      expect(normalizeVerificationCode('123 456')).toBe('123456');
      expect(normalizeVerificationCode('12-34-56-78')).toBe('123456');
      expect(normalizeVerificationCode('abc')).toBe('');
    });
  });
});
