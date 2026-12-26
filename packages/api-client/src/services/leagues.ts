import type {
  CreateLeagueSeasonRequest,
  LeagueGameDto,
  LeagueLineupDto,
  LeaguePersonDto,
  MyLeagueGameDto,
  LineupPlayerRequest,
  ScheduleLeagueGameRequest,
  UpdateLeagueGameRequest,
  LeagueSeasonDto,
  LeagueSeasonSummaryDto,
  OrganizationSettingsDto,
  UpdateLeagueSeasonRequest,
  UpdateOrganizationSettingsRequest,
} from '@bhmhockey/shared';
import { apiClient } from '../client';

/**
 * Organization types and settings, league seasons, teams and captains. Every
 * call that changes a season answers with the whole season as it now stands.
 * A refusal is a 400 { message } (show it), 403 (not allowed) or 404.
 */
export const leagueService = {
  async getSettings(orgId: string): Promise<OrganizationSettingsDto> {
    return (await apiClient.instance.get(`/organizations/${orgId}/settings`)).data;
  },
  async updateSettings(orgId: string, body: UpdateOrganizationSettingsRequest): Promise<OrganizationSettingsDto> {
    return (await apiClient.instance.put(`/organizations/${orgId}/settings`, body)).data;
  },

  async getSeasons(orgId: string): Promise<LeagueSeasonSummaryDto[]> {
    return (await apiClient.instance.get(`/organizations/${orgId}/seasons`)).data;
  },
  /** Rejects with a 404 when the league has no current season. */
  async getCurrentSeason(orgId: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.get(`/organizations/${orgId}/seasons/current`)).data;
  },
  async getSeason(seasonId: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.get(`/seasons/${seasonId}`)).data;
  },
  async createSeason(orgId: string, body: CreateLeagueSeasonRequest): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.post(`/organizations/${orgId}/seasons`, body)).data;
  },
  async updateSeason(seasonId: string, body: UpdateLeagueSeasonRequest): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.put(`/seasons/${seasonId}`, body)).data;
  },
  async archiveSeason(seasonId: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.post(`/seasons/${seasonId}/archive`)).data;
  },

  async createTeam(seasonId: string, name: string, color: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.post(`/seasons/${seasonId}/teams`, { name, color })).data;
  },
  async updateTeam(teamId: string, body: { name?: string; color?: string }): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.put(`/league-teams/${teamId}`, body)).data;
  },
  async deleteTeam(teamId: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.delete(`/league-teams/${teamId}`)).data;
  },
  async addMember(teamId: string, userId: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.post(`/league-teams/${teamId}/members`, { userId })).data;
  },
  async removeMember(teamId: string, userId: string): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.delete(`/league-teams/${teamId}/members/${userId}`)).data;
  },
  /** userId null clears the captain. Commissioner only. */
  async setCaptain(teamId: string, userId: string | null): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.put(`/league-teams/${teamId}/captain`, { userId })).data;
  },
  /** userId null clears the alternate. The team's captains or the commissioner. */
  async setAlternateCaptain(teamId: string, userId: string | null): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.put(`/league-teams/${teamId}/alternate-captain`, { userId })).data;
  },
  async setSeasonPayment(teamId: string, userId: string, paid: boolean): Promise<LeagueSeasonDto> {
    return (await apiClient.instance.put(`/league-teams/${teamId}/members/${userId}/season-payment`, { paid })).data;
  },

  /** A season's games in date order, with each day's bye teams. */
  async getGames(seasonId: string): Promise<LeagueGameDto[]> {
    return (await apiClient.instance.get(`/seasons/${seasonId}/games`)).data;
  },
  /** The whole season at once, or one game later (a list of one). Answers with the whole schedule. */
  async scheduleGames(seasonId: string, games: ScheduleLeagueGameRequest[]): Promise<LeagueGameDto[]> {
    return (await apiClient.instance.post(`/seasons/${seasonId}/games`, { games })).data;
  },
  async updateGame(eventId: string, body: UpdateLeagueGameRequest): Promise<LeagueGameDto[]> {
    return (await apiClient.instance.put(`/league-games/${eventId}`, body)).data;
  },
  async cancelGame(eventId: string): Promise<LeagueGameDto[]> {
    return (await apiClient.instance.post(`/league-games/${eventId}/cancel`)).data;
  },
  /** Every league game in the caller's leagues, with the caller's team: tells league games apart in game lists. */
  async getMyLeagueGames(): Promise<MyLeagueGameDto[]> {
    return (await apiClient.instance.get('/league-games/mine')).data;
  },

  /** Both teams' lineups for a league game, with pending subs and the day's bye teams. */
  async getLineup(eventId: string): Promise<LeagueLineupDto> {
    return (await apiClient.instance.get(`/league-games/${eventId}/lineup`)).data;
  },
  /** A team's own players for the game, in order (its captains or the commissioner). Subs stay. */
  async setLineup(eventId: string, teamId: string, players: LineupPlayerRequest[]): Promise<LeagueLineupDto> {
    return (await apiClient.instance.put(`/league-games/${eventId}/lineup/${teamId}`, { players })).data;
  },
  async removeLineupPlayer(eventId: string, teamId: string, userId: string): Promise<LeagueLineupDto> {
    return (await apiClient.instance.delete(`/league-games/${eventId}/lineup/${teamId}/players/${userId}`)).data;
  },
  /** A goalie (any goalie) goes straight in; a skater must come from the bye team and waits for the other captain. */
  async addSub(eventId: string, teamId: string, userId: string, position: 'Skater' | 'Goalie'): Promise<LeagueLineupDto> {
    return (await apiClient.instance.post(`/league-games/${eventId}/lineup/${teamId}/subs`, { userId, position })).data;
  },
  /** Goalies a captain can sub in, by name (two letters or more). Names only. */
  async searchGoalies(eventId: string, query: string): Promise<LeaguePersonDto[]> {
    return (await apiClient.instance.get(`/league-games/${eventId}/goalies`, { params: { query } })).data;
  },
  async approveSub(subId: string): Promise<LeagueLineupDto> {
    return (await apiClient.instance.post(`/league-subs/${subId}/approve`)).data;
  },
  async declineSub(subId: string): Promise<LeagueLineupDto> {
    return (await apiClient.instance.post(`/league-subs/${subId}/decline`)).data;
  },
  async withdrawSub(subId: string): Promise<LeagueLineupDto> {
    return (await apiClient.instance.post(`/league-subs/${subId}/withdraw`)).data;
  },
};
