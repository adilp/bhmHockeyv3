import { create } from 'zustand';
import { leagueService } from '@bhmhockey/api-client';
import type {
  CreateLeagueSeasonRequest,
  LeagueGameDto,
  LeagueLineupDto,
  LeaguePersonDto,
  LeagueSeasonDto,
  LeagueSeasonSummaryDto,
  LineupPlayerRequest,
  MyLeagueGameDto,
  OrganizationSettingsDto,
  ScheduleLeagueGameRequest,
  UpdateLeagueGameRequest,
  UpdateLeagueSeasonRequest,
  UpdateOrganizationSettingsRequest,
} from '@bhmhockey/shared';
import { getErrorMessage } from '../utils/errors';

/**
 * Organization settings (type, league switches, roster positions), league
 * seasons and teams, the schedule, and lineups with subs. Every server call
 * that changes a season, a schedule or a lineup answers with the whole thing as
 * it now stands, which simply replaces the copy held here.
 *
 * Actions return the new value, or null on failure with `error` holding the
 * server's message (show it as it is).
 */
interface LeagueState {
  settings: Record<string, OrganizationSettingsDto>;
  /** By organization: the current season, or null when the league has none. */
  currentSeason: Record<string, LeagueSeasonDto | null>;
  seasons: Record<string, LeagueSeasonDto>;
  /** By organization: its seasons as the caller may see them (past ones: commissioner and captains only). */
  seasonList: Record<string, LeagueSeasonSummaryDto[]>;
  games: Record<string, LeagueGameDto[]>;
  lineups: Record<string, LeagueLineupDto>;
  /** League games in the user's leagues, by event id: tells them apart from pickup games. */
  myGames: Record<string, MyLeagueGameDto>;
  myGamesLoaded: boolean;
  error: string | null;

  fetchSettings: (orgId: string) => Promise<OrganizationSettingsDto | null>;
  saveSettings: (orgId: string, body: UpdateOrganizationSettingsRequest) => Promise<OrganizationSettingsDto | null>;

  fetchCurrentSeason: (orgId: string) => Promise<LeagueSeasonDto | null>;
  fetchSeasons: (orgId: string) => Promise<LeagueSeasonSummaryDto[] | null>;
  fetchSeason: (seasonId: string) => Promise<LeagueSeasonDto | null>;
  createSeason: (orgId: string, body: CreateLeagueSeasonRequest) => Promise<LeagueSeasonDto | null>;
  updateSeason: (seasonId: string, body: UpdateLeagueSeasonRequest) => Promise<LeagueSeasonDto | null>;
  archiveSeason: (seasonId: string) => Promise<LeagueSeasonDto | null>;

  createTeam: (seasonId: string, name: string, color: string) => Promise<LeagueSeasonDto | null>;
  updateTeam: (teamId: string, body: { name?: string; color?: string }) => Promise<LeagueSeasonDto | null>;
  deleteTeam: (teamId: string) => Promise<LeagueSeasonDto | null>;
  addMember: (teamId: string, userId: string) => Promise<LeagueSeasonDto | null>;
  removeMember: (teamId: string, userId: string) => Promise<LeagueSeasonDto | null>;
  setCaptain: (teamId: string, userId: string | null) => Promise<LeagueSeasonDto | null>;
  setAlternateCaptain: (teamId: string, userId: string | null) => Promise<LeagueSeasonDto | null>;
  setSeasonPayment: (teamId: string, userId: string, paid: boolean) => Promise<LeagueSeasonDto | null>;

  fetchGames: (seasonId: string) => Promise<LeagueGameDto[] | null>;
  scheduleGames: (seasonId: string, games: ScheduleLeagueGameRequest[]) => Promise<LeagueGameDto[] | null>;
  updateGame: (seasonId: string, eventId: string, body: UpdateLeagueGameRequest) => Promise<LeagueGameDto[] | null>;
  cancelGame: (seasonId: string, eventId: string) => Promise<LeagueGameDto[] | null>;

  fetchMyGames: () => Promise<void>;

  fetchLineup: (eventId: string) => Promise<LeagueLineupDto | null>;
  setLineup: (eventId: string, teamId: string, players: LineupPlayerRequest[]) => Promise<LeagueLineupDto | null>;
  removeLineupPlayer: (eventId: string, teamId: string, userId: string) => Promise<LeagueLineupDto | null>;
  addSub: (eventId: string, teamId: string, userId: string, position: 'Skater' | 'Goalie') => Promise<LeagueLineupDto | null>;
  approveSub: (eventId: string, subId: string) => Promise<LeagueLineupDto | null>;
  declineSub: (eventId: string, subId: string) => Promise<LeagueLineupDto | null>;
  withdrawSub: (eventId: string, subId: string) => Promise<LeagueLineupDto | null>;
  searchGoalies: (eventId: string, query: string) => Promise<LeaguePersonDto[]>;

  clearError: () => void;
}

function isNotFound(error: unknown): boolean {
  return !!error && typeof error === 'object' && (error as { statusCode?: unknown }).statusCode === 404;
}

export const useLeagueStore = create<LeagueState>((set, get) => {
  /** Runs a call; on failure stores the message and answers null. */
  async function attempt<T>(call: () => Promise<T>, fallback: string): Promise<T | null> {
    set({ error: null });
    try {
      return await call();
    } catch (error) {
      set({ error: getErrorMessage(error, fallback) });
      return null;
    }
  }

  /** A changed season replaces the held copy, and the organization's current one when it is that. */
  function keepSeason(season: LeagueSeasonDto): void {
    set((state) => {
      const current = { ...state.currentSeason };
      if (season.status === 'Current') current[season.organizationId] = season;
      else if (current[season.organizationId]?.id === season.id) current[season.organizationId] = null;
      return { seasons: { ...state.seasons, [season.id]: season }, currentSeason: current };
    });
  }

  async function seasonCall(call: () => Promise<LeagueSeasonDto>, fallback: string): Promise<LeagueSeasonDto | null> {
    const season = await attempt(call, fallback);
    if (season) keepSeason(season);
    return season;
  }

  async function gamesCall(seasonId: string, call: () => Promise<LeagueGameDto[]>, fallback: string, refreshMine = false): Promise<LeagueGameDto[] | null> {
    const games = await attempt(call, fallback);
    if (games) {
      set((state) => ({ games: { ...state.games, [seasonId]: games } }));
      if (refreshMine) get().fetchMyGames().catch(() => {});
    }
    return games;
  }

  async function lineupCall(eventId: string, call: () => Promise<LeagueLineupDto>, fallback: string): Promise<LeagueLineupDto | null> {
    const lineup = await attempt(call, fallback);
    if (lineup) {
      set((state) => ({ lineups: { ...state.lineups, [eventId]: lineup } }));
      // the user's own team in the game may have changed (put in, taken out, approved as a sub)
      get().fetchMyGames().catch(() => {});
    }
    return lineup;
  }

  return {
    settings: {},
    currentSeason: {},
    seasons: {},
    seasonList: {},
    games: {},
    lineups: {},
    myGames: {},
    myGamesLoaded: false,
    error: null,

    fetchSettings: async (orgId) => {
      const settings = await attempt(() => leagueService.getSettings(orgId), 'Failed to load the organization settings');
      if (settings) set((state) => ({ settings: { ...state.settings, [orgId]: settings } }));
      return settings;
    },
    saveSettings: async (orgId, body) => {
      const settings = await attempt(() => leagueService.updateSettings(orgId, body), 'Failed to save the organization settings');
      if (settings) set((state) => ({ settings: { ...state.settings, [orgId]: settings } }));
      return settings;
    },

    fetchCurrentSeason: async (orgId) => {
      set({ error: null });
      try {
        const season = await leagueService.getCurrentSeason(orgId);
        keepSeason(season);
        return season;
      } catch (error) {
        if (isNotFound(error)) {
          // no current season: not a failure
          set((state) => ({ currentSeason: { ...state.currentSeason, [orgId]: null } }));
          return null;
        }
        set({ error: getErrorMessage(error, 'Failed to load the season') });
        return null;
      }
    },
    fetchSeasons: async (orgId) => {
      const list = await attempt(() => leagueService.getSeasons(orgId), 'Failed to load the seasons');
      if (list) set((state) => ({ seasonList: { ...state.seasonList, [orgId]: list } }));
      return list;
    },
    fetchSeason: (seasonId) => seasonCall(() => leagueService.getSeason(seasonId), 'Failed to load the season'),
    createSeason: async (orgId, body) => {
      const season = await seasonCall(() => leagueService.createSeason(orgId, body), 'Failed to add the season');
      if (season) get().fetchSeasons(orgId).catch(() => {});   // the old one is past now
      return season;
    },
    updateSeason: (seasonId, body) => seasonCall(() => leagueService.updateSeason(seasonId, body), 'Failed to save the season'),
    archiveSeason: async (seasonId) => {
      const season = await seasonCall(() => leagueService.archiveSeason(seasonId), 'Failed to archive the season');
      if (season) get().fetchSeasons(season.organizationId).catch(() => {});
      return season;
    },

    createTeam: (seasonId, name, color) => seasonCall(() => leagueService.createTeam(seasonId, name, color), 'Failed to add the team'),
    updateTeam: (teamId, body) => seasonCall(() => leagueService.updateTeam(teamId, body), 'Failed to save the team'),
    deleteTeam: (teamId) => seasonCall(() => leagueService.deleteTeam(teamId), 'Failed to remove the team'),
    addMember: (teamId, userId) => seasonCall(() => leagueService.addMember(teamId, userId), 'Failed to add the player'),
    removeMember: (teamId, userId) => seasonCall(() => leagueService.removeMember(teamId, userId), 'Failed to remove the player'),
    setCaptain: (teamId, userId) => seasonCall(() => leagueService.setCaptain(teamId, userId), 'Failed to set the captain'),
    setAlternateCaptain: (teamId, userId) => seasonCall(() => leagueService.setAlternateCaptain(teamId, userId), 'Failed to set the alternate captain'),
    setSeasonPayment: (teamId, userId, paid) => seasonCall(() => leagueService.setSeasonPayment(teamId, userId, paid), 'Failed to save the payment'),

    fetchGames: (seasonId) => gamesCall(seasonId, () => leagueService.getGames(seasonId), 'Failed to load the schedule'),
    scheduleGames: (seasonId, games) => gamesCall(seasonId, () => leagueService.scheduleGames(seasonId, games), 'Failed to post the schedule', true),
    updateGame: (seasonId, eventId, body) => gamesCall(seasonId, () => leagueService.updateGame(eventId, body), 'Failed to move the game'),
    cancelGame: (seasonId, eventId) => gamesCall(seasonId, () => leagueService.cancelGame(eventId), 'Failed to cancel the game'),

    fetchMyGames: async () => {
      try {
        const list = await leagueService.getMyLeagueGames();
        const myGames: Record<string, MyLeagueGameDto> = {};
        for (const g of list) myGames[g.eventId] = g;
        set({ myGames, myGamesLoaded: true });
      } catch {
        // A server without leagues (or no connection): lists show games as before.
        // Keep what was loaded; mark loaded so screens do not wait on it.
        set({ myGamesLoaded: true });
      }
    },

    fetchLineup: async (eventId) => {
      const lineup = await attempt(() => leagueService.getLineup(eventId), 'Failed to load the lineups');
      if (lineup) set((state) => ({ lineups: { ...state.lineups, [eventId]: lineup } }));
      return lineup;
    },
    setLineup: (eventId, teamId, players) => lineupCall(eventId, () => leagueService.setLineup(eventId, teamId, players), 'Failed to save the lineup'),
    removeLineupPlayer: (eventId, teamId, userId) => lineupCall(eventId, () => leagueService.removeLineupPlayer(eventId, teamId, userId), 'Failed to take the player out'),
    addSub: (eventId, teamId, userId, position) => lineupCall(eventId, () => leagueService.addSub(eventId, teamId, userId, position), 'Failed to add the sub'),
    approveSub: (eventId, subId) => lineupCall(eventId, () => leagueService.approveSub(subId), 'Failed to approve the sub'),
    declineSub: (eventId, subId) => lineupCall(eventId, () => leagueService.declineSub(subId), 'Failed to decline the sub'),
    withdrawSub: (eventId, subId) => lineupCall(eventId, () => leagueService.withdrawSub(subId), 'Failed to withdraw the sub'),
    searchGoalies: async (eventId, query) => {
      const found = await attempt(() => leagueService.searchGoalies(eventId, query), 'Failed to search for goalies');
      return found ?? [];
    },

    clearError: () => set({ error: null }),
  };
});
