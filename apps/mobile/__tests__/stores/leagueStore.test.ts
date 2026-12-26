/**
 * LeagueStore: every change answers with the whole season / schedule / lineup,
 * which replaces the held copy; a refusal leaves the copy and keeps the server's reason.
 */
const mockLeague = {
  getSettings: jest.fn(),
  updateSettings: jest.fn(),
  getCurrentSeason: jest.fn(),
  getSeasons: jest.fn(),
  createSeason: jest.fn(),
  archiveSeason: jest.fn(),
  addMember: jest.fn(),
  getGames: jest.fn(),
  scheduleGames: jest.fn(),
  getMyLeagueGames: jest.fn(),
  getLineup: jest.fn(),
  addSub: jest.fn(),
  searchGoalies: jest.fn(),
};

jest.mock('@bhmhockey/api-client', () => ({ leagueService: mockLeague }));

import { useLeagueStore } from '../../stores/leagueStore';

const season = (over: Record<string, unknown> = {}) => ({
  id: 's1', organizationId: 'org1', name: 'Spring 2027', startDate: '2027-02-28', lengthGames: 9,
  status: 'Current', createdAt: '', archivedAt: null, canManage: true, myTeamId: null, teams: [], ...over,
});

const refused = (message: string, statusCode = 400) => ({ message, statusCode });

describe('leagueStore', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    useLeagueStore.setState(useLeagueStore.getInitialState(), true);
    mockLeague.getMyLeagueGames.mockResolvedValue([]);
  });

  it('a league with no current season is not an error', async () => {
    mockLeague.getCurrentSeason.mockRejectedValue(refused('Not found', 404));
    expect(await useLeagueStore.getState().fetchCurrentSeason('org1')).toBeNull();
    expect(useLeagueStore.getState().currentSeason.org1).toBeNull();
    expect(useLeagueStore.getState().error).toBeNull();
  });

  it('a changed season replaces the held one, and archiving clears the current one', async () => {
    mockLeague.getCurrentSeason.mockResolvedValue(season());
    await useLeagueStore.getState().fetchCurrentSeason('org1');
    mockLeague.addMember.mockResolvedValue(season({ teams: [{ id: 't1', name: 'Bolts' }] }));
    await useLeagueStore.getState().addMember('t1', 'u1');
    expect(useLeagueStore.getState().currentSeason.org1!.teams).toHaveLength(1);
    expect(useLeagueStore.getState().seasons.s1.teams).toHaveLength(1);

    mockLeague.archiveSeason.mockResolvedValue(season({ status: 'Archived' }));
    await useLeagueStore.getState().archiveSeason('s1');
    expect(useLeagueStore.getState().currentSeason.org1).toBeNull();
    expect(useLeagueStore.getState().seasons.s1.status).toBe('Archived');
  });

  it('a refusal keeps the season and the server message', async () => {
    mockLeague.getCurrentSeason.mockResolvedValue(season());
    await useLeagueStore.getState().fetchCurrentSeason('org1');
    mockLeague.addMember.mockRejectedValue(refused('Pat is already on Comets this season'));
    expect(await useLeagueStore.getState().addMember('t1', 'u1')).toBeNull();
    expect(useLeagueStore.getState().error).toBe('Pat is already on Comets this season');
    expect(useLeagueStore.getState().currentSeason.org1!.id).toBe('s1');
  });

  it('a server fault shows the fallback, not its own text', async () => {
    mockLeague.scheduleGames.mockRejectedValue(refused('System.NullReferenceException', 500));
    expect(await useLeagueStore.getState().scheduleGames('s1', [])).toBeNull();
    expect(useLeagueStore.getState().error).toBe('Failed to post the schedule');
  });

  it('posting a schedule keeps it and refreshes which games are league games', async () => {
    const games = [{ eventId: 'e1', seasonId: 's1' }];
    mockLeague.scheduleGames.mockResolvedValue(games);
    mockLeague.getMyLeagueGames.mockResolvedValue([{ eventId: 'e1', team1: {}, team2: {}, myTeam: null }]);
    await useLeagueStore.getState().scheduleGames('s1', []);
    expect(useLeagueStore.getState().games.s1).toEqual(games);
    await new Promise((r) => setImmediate(r));
    expect(useLeagueStore.getState().myGames.e1).toBeDefined();
  });

  it('league game lookup: loaded even when the server has no such route', async () => {
    mockLeague.getMyLeagueGames.mockRejectedValue(refused('Not found', 404));
    await useLeagueStore.getState().fetchMyGames();
    expect(useLeagueStore.getState().myGamesLoaded).toBe(true);
    expect(useLeagueStore.getState().myGames).toEqual({});
  });

  it('adding a sub replaces the lineup; a goalie search failure answers an empty list', async () => {
    const lineup = { eventId: 'e1', team1: { players: [{ userId: 'g1' }] } };
    mockLeague.addSub.mockResolvedValue(lineup);
    await useLeagueStore.getState().addSub('e1', 't1', 'g1', 'Goalie');
    expect(useLeagueStore.getState().lineups.e1).toEqual(lineup);

    mockLeague.searchGoalies.mockRejectedValue(refused('Only the captains of the two teams or the commissioner can look for a goalie sub', 403));
    expect(await useLeagueStore.getState().searchGoalies('e1', 'gi')).toEqual([]);
    expect(useLeagueStore.getState().error).toBe('Only the captains of the two teams or the commissioner can look for a goalie sub');
  });

  it('archiving a season refreshes the season list, where past seasons appear for those allowed', async () => {
    mockLeague.archiveSeason.mockResolvedValue(season({ status: 'Archived' }));
    mockLeague.getSeasons.mockResolvedValue([{ id: 's1', status: 'Archived' }]);
    await useLeagueStore.getState().archiveSeason('s1');
    await new Promise((r) => setImmediate(r));
    expect(mockLeague.getSeasons).toHaveBeenCalledWith('org1');
    expect(useLeagueStore.getState().seasonList.org1).toEqual([{ id: 's1', status: 'Archived' }]);
  });
});
