import type {
  LeagueGameDto,
  LeagueSeasonDto,
  LeagueTeamDto,
  LeagueTeamMemberDto,
  ScheduleLeagueGameRequest,
} from '@bhmhockey/shared';

// ---------------------------------------------------------------- roster positions

/**
 * The order an organization's roster circles start in when its "enable roster
 * positions" setting is on: one line of LD, RD, C, LW, RW, then the next line.
 */
export const ROSTER_POSITION_ORDER = ['LD', 'RD', 'C', 'LW', 'RW'] as const;

/**
 * The labels to draw on a roster: the game's own labels, with the org default
 * filling every skater row that has none. Rows are counted the roster's way:
 * goalie rows first, then skater rows (label keys are absolute row indexes).
 */
export function withDefaultPositionLabels(
  labels: Record<number, string> | null | undefined,
  goalieRowCount: number,
  skaterRowCount: number,
): Record<number, string> {
  const result: Record<number, string> = { ...(labels ?? {}) };
  for (let i = 0; i < skaterRowCount; i++) {
    const row = goalieRowCount + i;
    if (!result[row]) result[row] = ROSTER_POSITION_ORDER[i % ROSTER_POSITION_ORDER.length];
  }
  return result;
}

// ---------------------------------------------------------------- team colors

/** Swatches offered when a team is made; any #RRGGBB is accepted. */
export const TEAM_COLOR_CHOICES = [
  '#E53935', '#FB8C00', '#FBC02D', '#43A047', '#2E7D32', '#00897B',
  '#1E88E5', '#3949AB', '#8E24AA', '#D81B60', '#6D4C41', '#546E7A',
  '#212121', '#FFFFFF',
] as const;

export function isHexColor(value: string): boolean {
  return /^#[0-9A-Fa-f]{6}$/.test(value.trim());
}

/** Black or white, whichever reads better on the team's color. */
export function textColorOn(hex: string): '#000000' | '#FFFFFF' {
  if (!isHexColor(hex)) return '#FFFFFF';
  const n = parseInt(hex.trim().slice(1), 16);
  const r = (n >> 16) & 255, g = (n >> 8) & 255, b = n & 255;
  // perceived brightness (ITU-R BT.601)
  return (r * 299 + g * 587 + b * 114) / 1000 > 150 ? '#000000' : '#FFFFFF';
}

// ---------------------------------------------------------------- dates (Central, as typed)

const DATE_RE = /^\d{4}-\d{2}-\d{2}$/;
const TIME_RE = /^([01]\d|2[0-3]):[0-5]\d$/;

export function isLocalDate(value: string): boolean {
  if (!DATE_RE.test(value)) return false;
  const d = new Date(`${value}T00:00:00Z`);
  return !isNaN(d.getTime()) && d.toISOString().slice(0, 10) === value;
}

export function isLocalTime(value: string): boolean {
  return TIME_RE.test(value);
}

/** "2027-02-28" + 7 -> "2027-03-07". Calendar arithmetic, no time zone involved. */
export function addDays(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/** "2027-02-28" -> "Sun, Feb 28" (the date as written, on any phone's time zone). */
export function formatLocalDate(date: string, withYear = false): string {
  if (!isLocalDate(date)) return date;
  return new Date(`${date}T12:00:00Z`).toLocaleDateString('en-US', {
    weekday: 'short', month: 'short', day: 'numeric', timeZone: 'UTC',
    ...(withYear ? { year: 'numeric' } : {}),
  });
}

/** "14:15" -> "2:15 PM". */
export function formatLocalTime(time: string): string {
  if (!isLocalTime(time)) return time;
  const [h, m] = time.split(':').map(Number);
  const hour = h % 12 === 0 ? 12 : h % 12;
  return `${hour}:${String(m).padStart(2, '0')} ${h < 12 ? 'AM' : 'PM'}`;
}

/** A picker's Date -> its wall-clock date and time, as the server takes them. */
export function toLocalDate(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
export function toLocalTime(d: Date): string {
  return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
}
/** The other way, for a picker's starting value. */
export function fromLocal(date: string, time = '12:00'): Date {
  const [y, mo, da] = (isLocalDate(date) ? date : toLocalDate(new Date())).split('-').map(Number);
  const [h, mi] = (isLocalTime(time) ? time : '12:00').split(':').map(Number);
  return new Date(y, mo - 1, da, h, mi, 0, 0);
}

// ---------------------------------------------------------------- schedule planning

export interface ScheduleRow {
  key: string;
  date: string;   // "2027-02-28"
  time: string;   // "14:15", Central
  rink: string;
  team1Id: string;
  team2Id: string;
}

/**
 * Round-robin rounds by the circle method: every pair of teams meets once per
 * cycle, and with an odd number of teams one team sits out each round (the bye).
 * Three teams give A-B, B-C, C-A in turn... in some order; each round is one day.
 */
export function roundRobinRounds(teamIds: string[]): Array<Array<[string, string]>> {
  if (teamIds.length < 2) return [];
  const BYE = '__bye__';
  const slots = teamIds.length % 2 === 0 ? [...teamIds] : [...teamIds, BYE];
  const n = slots.length;
  const rounds: Array<Array<[string, string]>> = [];
  for (let r = 0; r < n - 1; r++) {
    const round: Array<[string, string]> = [];
    for (let i = 0; i < n / 2; i++) {
      const a = slots[i], b = slots[n - 1 - i];
      if (a !== BYE && b !== BYE) round.push(r % 2 === 0 ? [a, b] : [b, a]);
    }
    rounds.push(round);
    // keep the first slot fixed, turn the rest one step
    slots.splice(1, 0, slots.pop()!);
  }
  return rounds;
}

let rowCounter = 0;
export function newRowKey(): string {
  rowCounter += 1;
  return `row-${Date.now()}-${rowCounter}`;
}

/**
 * The games of a whole season, one round a week from the start date, cycling
 * through the round robin. Dates are a starting point: the commissioner moves
 * any game (a holiday, a rink conflict) before posting.
 */
export function planSeason(opts: {
  startDate: string;
  time: string;
  rink: string;
  teamIds: string[];
  games: number;
}): ScheduleRow[] {
  const rounds = roundRobinRounds(opts.teamIds);
  if (rounds.length === 0 || opts.games <= 0) return [];
  const rows: ScheduleRow[] = [];
  let week = 0;
  while (rows.length < opts.games) {
    const round = rounds[week % rounds.length];
    for (const [a, b] of round) {
      if (rows.length >= opts.games) break;
      rows.push({
        key: newRowKey(), date: addDays(opts.startDate, week * 7), time: opts.time, rink: opts.rink,
        team1Id: a, team2Id: b,
      });
    }
    week += 1;
  }
  return rows;
}

/**
 * One more game after the rows so far: the next pairing in the rotation, a week
 * after the last game (or the same day, when that day's round is not finished),
 * at the last game's time and rink. `gamesBefore` counts games already posted
 * that are not in `rows`, so the rotation carries on from them.
 */
export function nextScheduleRow(rows: ScheduleRow[], teamIds: string[], startDate: string, gamesBefore = 0): ScheduleRow {
  const rounds = roundRobinRounds(teamIds);
  const flat = rounds.flatMap((round, r) => round.map((pair) => ({ pair, round: r })));
  const last = rows[rows.length - 1];
  if (flat.length === 0) {
    return { key: newRowKey(), date: last ? addDays(last.date, 7) : startDate, time: last?.time ?? '', rink: last?.rink ?? '', team1Id: '', team2Id: '' };
  }
  const k = gamesBefore + rows.length;
  const here = flat[k % flat.length];
  const before = k > 0 ? flat[(k - 1) % flat.length] : null;
  const sameDay = !!last && !!before && before.round === here.round && flat.length > rounds.length;
  return {
    key: newRowKey(),
    date: last ? (sameDay ? last.date : addDays(last.date, 7)) : startDate,
    time: last?.time ?? '',
    rink: last?.rink ?? '',
    team1Id: here.pair[0],
    team2Id: here.pair[1],
  };
}

/** What is wrong with a row, for the screen; null when it can be posted. */
export function scheduleRowProblem(row: ScheduleRow): string | null {
  if (!isLocalDate(row.date)) return 'Pick a date';
  if (!isLocalTime(row.time)) return 'Pick a time';
  if (!row.rink.trim()) return 'Enter the rink';
  if (!row.team1Id || !row.team2Id) return 'Pick both teams';
  if (row.team1Id === row.team2Id) return 'A team cannot play itself';
  return null;
}

export function toScheduleRequest(row: ScheduleRow): ScheduleLeagueGameRequest {
  return { date: row.date, time: row.time, rink: row.rink.trim(), team1Id: row.team1Id, team2Id: row.team2Id };
}

// ---------------------------------------------------------------- people

export function isGoalie(positions: Record<string, string> | null | undefined): boolean {
  return !!positions && Object.keys(positions).some((k) => k.toLowerCase() === 'goalie');
}
export function isSkater(positions: Record<string, string> | null | undefined): boolean {
  return !!positions && Object.keys(positions).some((k) => k.toLowerCase() === 'skater');
}

/** The position a player is put in a lineup as by default: Goalie only for goalie-only players. */
export function defaultLineupPosition(member: Pick<LeagueTeamMemberDto, 'positions'>): 'Skater' | 'Goalie' {
  return isGoalie(member.positions) && !isSkater(member.positions) ? 'Goalie' : 'Skater';
}

/** The commissioner, or the team's captain or alternate: may run the team's lineup and alternate. */
export function canRunTeam(season: Pick<LeagueSeasonDto, 'canManage'>, team: Pick<LeagueTeamDto, 'captain' | 'alternateCaptain'>, userId: string | undefined): boolean {
  if (season.canManage) return true;
  if (!userId) return false;
  return team.captain?.userId === userId || team.alternateCaptain?.userId === userId;
}

export function fullName(p: { firstName: string; lastName: string }): string {
  return `${p.firstName} ${p.lastName}`.trim();
}

// ---------------------------------------------------------------- ending a season

/**
 * The season's games still to be played: not cancelled and not over (start plus length
 * still ahead). A season can't end while there are any; the server says the same.
 */
export function remainingGames(games: Pick<LeagueGameDto, 'status' | 'startsAt' | 'durationMinutes'>[], now: Date = new Date()): number {
  return games.filter((g) => {
    if (g.status === 'Cancelled') return false;
    const start = new Date(g.startsAt.endsWith('Z') ? g.startsAt : `${g.startsAt}Z`).getTime();
    return start + Math.max(g.durationMinutes, 0) * 60_000 >= now.getTime();
  }).length;
}

export function gamesLeftMessage(seasonName: string, left: number): string {
  return `${seasonName} still has ${left} ${left === 1 ? 'game' : 'games'} to play. Cancel each remaining game on the schedule before ending the season.`;
}

/** The line a crashed league screen shows (LeagueErrorBoundary): the error's own message, if it has one. */
export function leagueErrorDetail(error: unknown): string {
  const message = error instanceof Error ? error.message : typeof error === 'string' ? error : '';
  return message.trim() || 'Unknown error';
}
