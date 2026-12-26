import {
  addDays,
  gamesLeftMessage,
  remainingGames,
  canRunTeam,
  defaultLineupPosition,
  formatLocalDate,
  formatLocalTime,
  isHexColor,
  isLocalDate,
  isLocalTime,
  nextScheduleRow,
  planSeason,
  roundRobinRounds,
  scheduleRowProblem,
  textColorOn,
  withDefaultPositionLabels,
  type ScheduleRow,
} from '../../utils/league';

const pairKey = ([a, b]: [string, string]) => [a, b].sort().join('-');

describe('roster position defaults', () => {
  it('fills every skater row LD, RD, C, LW, RW and starts again on the next line', () => {
    expect(withDefaultPositionLabels(undefined, 1, 7)).toEqual({
      1: 'LD', 2: 'RD', 3: 'C', 4: 'LW', 5: 'RW', 6: 'LD', 7: 'RD',
    });
  });

  it('keeps the labels the organizer set and never labels a goalie row', () => {
    const labels = withDefaultPositionLabels({ 3: 'LW' }, 2, 3);
    expect(labels).toEqual({ 2: 'LD', 3: 'LW', 4: 'C' });
    expect(labels[0]).toBeUndefined();
    expect(labels[1]).toBeUndefined();
  });
});

describe('team colors', () => {
  it('accepts only #RRGGBB', () => {
    expect(isHexColor('#1E88E5')).toBe(true);
    expect(isHexColor('1E88E5')).toBe(false);
    expect(isHexColor('#FFF')).toBe(false);
  });

  it('writes black on light colors and white on dark ones', () => {
    expect(textColorOn('#FBC02D')).toBe('#000000');
    expect(textColorOn('#FFFFFF')).toBe('#000000');
    expect(textColorOn('#1E88E5')).toBe('#FFFFFF');
    expect(textColorOn('#212121')).toBe('#FFFFFF');
  });
});

describe('dates and times as typed (Central)', () => {
  it('checks dates and times strictly', () => {
    expect(isLocalDate('2027-02-28')).toBe(true);
    expect(isLocalDate('2027-02-30')).toBe(false);
    expect(isLocalDate('2/28/2027')).toBe(false);
    expect(isLocalTime('14:15')).toBe(true);
    expect(isLocalTime('24:00')).toBe(false);
    expect(isLocalTime('2:15')).toBe(false);
  });

  it('adds days across months and formats the date as written', () => {
    expect(addDays('2027-02-28', 7)).toBe('2027-03-07');
    expect(addDays('2027-12-26', 7)).toBe('2028-01-02');
    expect(formatLocalDate('2027-02-28')).toBe('Sun, Feb 28');
    expect(formatLocalTime('14:15')).toBe('2:15 PM');
    expect(formatLocalTime('00:05')).toBe('12:05 AM');
    expect(formatLocalTime('12:00')).toBe('12:00 PM');
  });
});

describe('round robin', () => {
  it('three teams: one game a round, every pair once, each team off once', () => {
    const rounds = roundRobinRounds(['A', 'B', 'C']);
    expect(rounds).toHaveLength(3);
    expect(rounds.every((r) => r.length === 1)).toBe(true);
    expect(new Set(rounds.map((r) => pairKey(r[0])))).toEqual(new Set(['A-B', 'A-C', 'B-C']));
  });

  it('four teams: two games a round, every pair once, nobody twice in a round', () => {
    const rounds = roundRobinRounds(['A', 'B', 'C', 'D']);
    expect(rounds).toHaveLength(3);
    const pairs = rounds.flat().map(pairKey);
    expect(new Set(pairs).size).toBe(6);
    for (const round of rounds) {
      expect(new Set(round.flat()).size).toBe(4);
    }
  });

  it('fewer than two teams: nothing to play', () => {
    expect(roundRobinRounds(['A'])).toEqual([]);
  });
});

describe('planning a season', () => {
  it('nine games for three teams: weekly from the start, each pair three times', () => {
    const rows = planSeason({ startDate: '2027-02-28', time: '14:15', rink: 'Main', teamIds: ['A', 'B', 'C'], games: 9 });
    expect(rows).toHaveLength(9);
    expect(rows.map((r) => r.date)).toEqual([
      '2027-02-28', '2027-03-07', '2027-03-14', '2027-03-21', '2027-03-28',
      '2027-04-04', '2027-04-11', '2027-04-18', '2027-04-25',
    ]);
    const counts: Record<string, number> = {};
    rows.forEach((r) => { const k = pairKey([r.team1Id, r.team2Id]); counts[k] = (counts[k] ?? 0) + 1; });
    expect(counts).toEqual({ 'A-B': 3, 'A-C': 3, 'B-C': 3 });
    expect(new Set(rows.map((r) => r.key)).size).toBe(9);
  });

  it('four teams play two games on each date', () => {
    const rows = planSeason({ startDate: '2027-02-28', time: '14:15', rink: 'Main', teamIds: ['A', 'B', 'C', 'D'], games: 4 });
    expect(rows.map((r) => r.date)).toEqual(['2027-02-28', '2027-02-28', '2027-03-07', '2027-03-07']);
  });

  it('the next game follows the last one a week later, even after a moved date', () => {
    const rows = planSeason({ startDate: '2027-02-28', time: '14:15', rink: 'Main', teamIds: ['A', 'B', 'C'], games: 3 });
    rows[2] = { ...rows[2], date: '2027-03-21', time: '17:30' };   // moved a week for a holiday
    const next = nextScheduleRow(rows, ['A', 'B', 'C'], '2027-02-28');
    expect(next.date).toBe('2027-03-28');
    expect(next.time).toBe('17:30');
    expect(pairKey([next.team1Id, next.team2Id])).toBe(pairKey([rows[0].team1Id, rows[0].team2Id]));
  });

  it('the first game starts on the season start', () => {
    const next = nextScheduleRow([], ['A', 'B', 'C'], '2027-02-28');
    expect(next.date).toBe('2027-02-28');
    expect(next.team1Id).not.toBe(next.team2Id);
  });

  it('says what a row is missing', () => {
    const ok: ScheduleRow = { key: 'k', date: '2027-02-28', time: '14:15', rink: 'Main', team1Id: 'A', team2Id: 'B' };
    expect(scheduleRowProblem(ok)).toBeNull();
    expect(scheduleRowProblem({ ...ok, rink: '  ' })).toBe('Enter the rink');
    expect(scheduleRowProblem({ ...ok, team2Id: 'A' })).toBe('A team cannot play itself');
    expect(scheduleRowProblem({ ...ok, time: '' })).toBe('Pick a time');
    expect(scheduleRowProblem({ ...ok, team1Id: '' })).toBe('Pick both teams');
  });
});

describe('people', () => {
  it('a goalie-only player goes in as a goalie, anyone else as a skater', () => {
    expect(defaultLineupPosition({ positions: { goalie: 'Silver' } })).toBe('Goalie');
    expect(defaultLineupPosition({ positions: { goalie: 'Silver', skater: 'Bronze' } })).toBe('Skater');
    expect(defaultLineupPosition({ positions: null })).toBe('Skater');
  });

  it('the commissioner and the team captains run a team, nobody else', () => {
    const team = { captain: { userId: 'cap', firstName: 'A', lastName: 'B' }, alternateCaptain: { userId: 'alt', firstName: 'C', lastName: 'D' } };
    expect(canRunTeam({ canManage: false }, team, 'cap')).toBe(true);
    expect(canRunTeam({ canManage: false }, team, 'alt')).toBe(true);
    expect(canRunTeam({ canManage: false }, team, 'someone')).toBe(false);
    expect(canRunTeam({ canManage: true }, team, 'someone')).toBe(true);
    expect(canRunTeam({ canManage: false }, team, undefined)).toBe(false);
  });
});

describe('adding games after some are posted', () => {
  it('carries the rotation on from the games already posted', () => {
    const teams = ['A', 'B', 'C'];
    const all = planSeason({ startDate: '2027-02-28', time: '14:15', rink: 'Main', teamIds: teams, games: 3 });
    const fourth = nextScheduleRow([all[2]], teams, '2027-02-28', 2);
    expect(pairKey([fourth.team1Id, fourth.team2Id])).toBe(pairKey([all[0].team1Id, all[0].team2Id]));
    expect(fourth.date).toBe('2027-03-21');
  });
});

describe('ending a season', () => {
  const now = new Date('2027-03-01T00:00:00Z');
  const game = (startsAt: string, status: 'Published' | 'Cancelled' = 'Published', durationMinutes = 60) => ({ startsAt, status, durationMinutes });

  it('counts the games not cancelled and not over, a game in progress included', () => {
    expect(remainingGames([
      game('2027-02-21T20:15:00Z'),                 // played
      game('2027-02-28T23:30:00Z'),                 // still on until 00:30
      game('2027-03-07T19:00:00Z'),                 // ahead
      game('2027-03-14T19:00:00Z', 'Cancelled'),    // cancelled
    ], now)).toBe(2);
    expect(remainingGames([], now)).toBe(0);
  });

  it('says how many are left', () => {
    expect(gamesLeftMessage('Spring 2027', 1)).toBe('Spring 2027 still has 1 game to play. Cancel each remaining game on the schedule before ending the season.');
    expect(gamesLeftMessage('Spring 2027', 3)).toContain('3 games');
  });
});
