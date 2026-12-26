/**
 * Signing out must leave nothing of the previous person's data in memory for
 * whoever signs in next on the same phone.
 */
jest.mock('@bhmhockey/api-client', () => ({
  authService: {},
  authStorage: {},
  eventService: {},
  organizationService: {},
  notificationService: {},
  userService: {},
  badgeService: {},
  tournamentService: {},
  gameResultService: {},
  leagueService: {},
}));

jest.mock('expo-router', () => ({ router: { push: jest.fn(), replace: jest.fn(), back: jest.fn() } }));

import { useAuthStore } from '../../stores/authStore';
import { useEventStore } from '../../stores/eventStore';
import { useNotificationStore } from '../../stores/notificationStore';
import { useOrganizationStore } from '../../stores/organizationStore';
import { useLeagueStore } from '../../stores/leagueStore';
import { clearCachedData, clearCachedDataOnSignOut } from '../../stores/clearOnSignOut';

const someGame = { id: 'event-1', name: "Someone else's game" } as any;

function fillStores() {
  useEventStore.setState({ events: [someGame], myRegistrations: [someGame], selectedEvent: someGame, error: 'old error' });
  useOrganizationStore.setState({ organizations: [{ id: 'org-1' } as any] });
  useNotificationStore.setState({ unreadCount: 4 });
  useLeagueStore.setState({ myGames: { 'event-1': { eventId: 'event-1' } as any }, myGamesLoaded: true, lineups: { 'event-1': {} as any } });
}

function expectStoresEmpty() {
  expect(useEventStore.getState().events).toEqual([]);
  expect(useEventStore.getState().myRegistrations).toEqual([]);
  expect(useEventStore.getState().selectedEvent).toBeNull();
  expect(useEventStore.getState().error).toBeNull();
  expect(useOrganizationStore.getState().organizations).toEqual([]);
  expect(useNotificationStore.getState().unreadCount).toBe(0);
  expect(useLeagueStore.getState().myGames).toEqual({});
  expect(useLeagueStore.getState().myGamesLoaded).toBe(false);
  expect(useLeagueStore.getState().lineups).toEqual({});
}

describe('cached data and signing out', () => {
  let stopWatching: () => void;

  beforeEach(() => {
    clearCachedData();
    useAuthStore.setState({ user: { id: 'user-1' } as any, isAuthenticated: true });
    stopWatching = clearCachedDataOnSignOut();
  });

  afterEach(() => stopWatching());

  it('is cleared when the session ends, however it ends', () => {
    fillStores();

    // What Log Out, account deletion and a refused login (401) all do
    useAuthStore.setState({ user: null, isAuthenticated: false });

    expectStoresEmpty();
  });

  it('keeps every store working afterwards (actions survive the reset)', () => {
    fillStores();
    useAuthStore.setState({ user: null, isAuthenticated: false });

    expect(typeof useEventStore.getState().fetchEvents).toBe('function');
    useEventStore.getState().clearError();
    expect(useEventStore.getState().error).toBeNull();
  });

  it('is left alone while the person stays signed in', () => {
    fillStores();

    // A profile save replaces the user object without ending the session
    useAuthStore.setState({ user: { id: 'user-1', firstName: 'Renamed' } as any });

    expect(useEventStore.getState().events).toEqual([someGame]);
    expect(useNotificationStore.getState().unreadCount).toBe(4);
  });
});
