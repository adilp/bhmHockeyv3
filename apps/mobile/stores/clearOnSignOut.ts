import { useAuthStore } from './authStore';
import { useCelebrationStore } from './celebrationStore';
import { useEventStore } from './eventStore';
import { useGameResultStore } from './gameResultStore';
import { useGameReminderStore } from './gameReminderStore';
import { useLeagueStore } from './leagueStore';
import { useNotificationStore } from './notificationStore';
import { useOrganizationStore } from './organizationStore';
import { useTournamentStore } from './tournamentStore';
import { useTournamentTeamStore } from './tournamentTeamStore';
import { useWaiverStore } from './waiverStore';

/**
 * Every store that holds what the signed-in person was looking at: games,
 * rosters, organizations, notifications, results. None of it may still be on
 * screen, or in memory, for whoever signs in next on the same phone.
 */
const resets: Array<() => void> = [
  resetOf(useEventStore),
  resetOf(useOrganizationStore),
  resetOf(useNotificationStore),
  resetOf(useCelebrationStore),
  resetOf(useWaiverStore),
  resetOf(useGameResultStore),
  resetOf(useLeagueStore),
  resetOf(useGameReminderStore),
  resetOf(useTournamentStore),
  resetOf(useTournamentTeamStore),
];

/** The initial state includes the store's actions, so replacing the state is safe. */
function resetOf<T>(store: { getInitialState: () => T; setState: (state: T, replace: true) => void }): () => void {
  return () => store.setState(store.getInitialState(), true);
}

/** Puts every data store back to how it starts when the app is opened. */
export function clearCachedData(): void {
  for (const reset of resets) {
    reset();
  }
}

/**
 * Clears the cached data the moment the session ends, however it ends: Log
 * Out, account deletion, "Sign out" on the can't-connect screen, or the
 * server refusing the saved login (a 401). Returns the unsubscribe function.
 */
export function clearCachedDataOnSignOut(): () => void {
  return useAuthStore.subscribe((state, previous) => {
    if (previous.isAuthenticated && !state.isAuthenticated) {
      clearCachedData();
    }
  });
}
