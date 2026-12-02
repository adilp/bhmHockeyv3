import {
  CHANGE_PASSWORD_ROUTE,
  isOnChangePasswordScreen,
  mustChangePasswordNow,
  routeAfterSignIn,
  shouldRedirectToChangePassword,
} from '../../utils/passwordChangeGate';

const flagged = { mustChangePassword: true };
const cleared = { mustChangePassword: false };
// What an API that predates the flag sends: no field at all
const legacy = {};

describe('mustChangePasswordNow', () => {
  it('is true for a signed-in user the server has flagged', () => {
    expect(mustChangePasswordNow(true, flagged)).toBe(true);
  });

  it('is false when the flag is off or absent', () => {
    expect(mustChangePasswordNow(true, cleared)).toBe(false);
    expect(mustChangePasswordNow(true, legacy)).toBe(false);
    expect(mustChangePasswordNow(true, null)).toBe(false);
    expect(mustChangePasswordNow(true, undefined)).toBe(false);
  });

  it('is false when signed out, whatever user is left in the store', () => {
    expect(mustChangePasswordNow(false, flagged)).toBe(false);
  });
});

describe('isOnChangePasswordScreen', () => {
  it('recognises the Change Password route', () => {
    expect(isOnChangePasswordScreen(['settings', 'change-password'])).toBe(true);
  });

  it.each([
    [[]],
    [['(tabs)', 'home']],
    [['settings']],
    [['settings', 'notifications']],
    [['events', 'change-password']],
    [['(auth)', 'login']],
  ])('does not match %p', (segments) => {
    expect(isOnChangePasswordScreen(segments)).toBe(false);
  });
});

describe('shouldRedirectToChangePassword', () => {
  it('redirects a flagged user from anywhere else in the app', () => {
    expect(shouldRedirectToChangePassword(true, flagged, ['(tabs)', 'home'])).toBe(true);
    expect(shouldRedirectToChangePassword(true, flagged, ['events', '[id]'])).toBe(true);
    expect(shouldRedirectToChangePassword(true, flagged, [])).toBe(true);
  });

  it('leaves a flagged user alone once they are on Change Password', () => {
    expect(shouldRedirectToChangePassword(true, flagged, ['settings', 'change-password'])).toBe(false);
  });

  it('never redirects a user without the flag', () => {
    expect(shouldRedirectToChangePassword(true, cleared, ['(tabs)', 'home'])).toBe(false);
    expect(shouldRedirectToChangePassword(true, legacy, ['(tabs)', 'home'])).toBe(false);
  });

  it('never redirects a signed-out user, so sign-out and the login screen stay reachable', () => {
    expect(shouldRedirectToChangePassword(false, flagged, ['(auth)', 'login'])).toBe(false);
    expect(shouldRedirectToChangePassword(false, null, ['(auth)', 'login'])).toBe(false);
  });
});

describe('routeAfterSignIn', () => {
  it('sends a flagged user to Change Password', () => {
    expect(routeAfterSignIn(flagged)).toBe(CHANGE_PASSWORD_ROUTE);
  });

  it('sends everyone else to the tabs', () => {
    expect(routeAfterSignIn(cleared)).toBe('/(tabs)');
    expect(routeAfterSignIn(legacy)).toBe('/(tabs)');
    expect(routeAfterSignIn(null)).toBe('/(tabs)');
  });
});
