// Organization types, league seasons, teams and captains. Mirrors
// apps/api/BHMHockey.Api/Models/DTOs/LeagueDTOs.cs by hand. Served only by new
// endpoints: no response the installed app already reads carries these.

export type OrganizationType = 'Pickup' | 'Skills' | 'League';
export type LeagueSeasonStatus = 'Current' | 'Archived';

/** GET/PUT /organizations/{id}/settings */
export interface OrganizationSettingsDto {
  organizationId: string;
  type: OrganizationType;
  /** Games in a new season, when set. A season is a number of games, not consecutive weeks. */
  seasonLengthGames: number | null;
  rollOverTeams: boolean;
  rollOverRosters: boolean;
  rollOverCaptains: boolean;
  /** The roster's position circles start as LD, RD, C, LW, RW on every line. */
  enableRosterPositions: boolean;
}

/** Leave a field out (or null) to keep its stored value. */
export interface UpdateOrganizationSettingsRequest {
  type?: OrganizationType | null;
  seasonLengthGames?: number | null;
  rollOverTeams?: boolean | null;
  rollOverRosters?: boolean | null;
  rollOverCaptains?: boolean | null;
  enableRosterPositions?: boolean | null;
}

export interface LeagueSeasonSummaryDto {
  id: string;
  name: string;
  startDate: string; // "2027-02-28"
  lengthGames: number;
  status: LeagueSeasonStatus;
  teamCount: number;
  createdAt: string;
  archivedAt: string | null;
}

export interface LeaguePersonDto {
  userId: string;
  firstName: string;
  lastName: string;
}

export interface LeagueTeamMemberDto {
  userId: string;
  firstName: string;
  lastName: string;
  positions: Record<string, string> | null;
  isCaptain: boolean;
  isAlternateCaptain: boolean;
  /** Only the commissioner and the player themself see it; null for everyone else. */
  seasonPaid: boolean | null;
}

export interface LeagueTeamDto {
  id: string;
  name: string;
  color: string; // "#RRGGBB"
  captain: LeaguePersonDto | null;
  alternateCaptain: LeaguePersonDto | null;
  members: LeagueTeamMemberDto[];
}

export interface LeagueSeasonDto {
  id: string;
  organizationId: string;
  name: string;
  startDate: string;
  lengthGames: number;
  status: LeagueSeasonStatus;
  createdAt: string;
  archivedAt: string | null;
  /** The caller is the commissioner (an admin of the organization). */
  canManage: boolean;
  myTeamId: string | null;
  teams: LeagueTeamDto[];
}

export interface CreateLeagueSeasonRequest {
  name?: string | null;
  startDate: string;
  /** Absent: the organization's seasonLengthGames. */
  lengthGames?: number | null;
  /** Required (true) when a season is current: it is archived and the new one rolls over from it. */
  endCurrentSeason: boolean;
}

export interface UpdateLeagueSeasonRequest {
  name?: string | null;
  startDate?: string | null;
  lengthGames?: number | null;
}

// ----------------------------------------------------------------- schedule
// A league game is an ordinary game (open it at /events/{eventId}); times are Central.

export interface LeagueTeamRefDto {
  id: string;
  name: string;
  color: string;
}

/** GET /league-games/mine: a league game in one of the caller's leagues. */
export interface MyLeagueGameDto {
  eventId: string;
  team1: LeagueTeamRefDto;
  team2: LeagueTeamRefDto;
  /** The team the caller plays for in this game (lineup or sub), else null. */
  myTeam: LeagueTeamRefDto | null;
}

export interface LeagueGameDto {
  eventId: string;
  seasonId: string;
  /** 1..n in date order; 0 for a cancelled game. */
  gameNumber: number;
  startsAt: string; // UTC
  localDate: string; // "2027-02-28"
  localTime: string; // "14:15"
  durationMinutes: number;
  rink: string;
  team1: LeagueTeamRefDto;
  team2: LeagueTeamRefDto;
  /** The season's teams that do not play that day. */
  bye: LeagueTeamRefDto[];
  status: 'Published' | 'Cancelled';
}

export interface ScheduleLeagueGameRequest {
  date: string; // "2027-02-28"
  time: string; // "14:15", Central
  rink: string;
  team1Id: string;
  team2Id: string;
  /** Absent: the organization's default game length, else 60. */
  durationMinutes?: number | null;
}

export interface UpdateLeagueGameRequest {
  date?: string | null;
  time?: string | null;
  rink?: string | null;
  team1Id?: string | null;
  team2Id?: string | null;
  durationMinutes?: number | null;
}

// ----------------------------------------------------------- lineups, subs
// A lineup entry is an ordinary registration on the game: team1 plays as "Black",
// team2 as "White". A pending sub is not in the lineup until approved.

export interface LeagueLineupPlayerDto {
  userId: string;
  firstName: string;
  lastName: string;
  position: 'Skater' | 'Goalie';
  /** Not on this team's roster. */
  isSub: boolean;
  /** The team a skater sub came from (the bye team), when known. */
  subFromTeam: string | null;
  order: number;
}

export interface LeagueSubRequestDto {
  id: string;
  userId: string;
  firstName: string;
  lastName: string;
  position: 'Skater' | 'Goalie';
  fromTeam: string | null;
  requestedBy: LeaguePersonDto;
  requestedAt: string;
}

export interface LeagueLineupSideDto {
  team: LeagueTeamRefDto;
  /** The caller is this team's captain or alternate, or the commissioner. */
  canEdit: boolean;
  /** The caller may approve or decline THIS side's pending subs: they captain the other team, or are the commissioner. */
  canApproveSubs: boolean;
  players: LeagueLineupPlayerDto[];
  pendingSubs: LeagueSubRequestDto[];
}

export interface LeagueLineupDto {
  eventId: string;
  seasonId: string;
  status: string;
  bye: LeagueTeamRefDto[];
  team1: LeagueLineupSideDto;
  team2: LeagueLineupSideDto;
}

export interface LineupPlayerRequest {
  userId: string;
  position: 'Skater' | 'Goalie';
}

// ------------------------------------------------------------ game reminder
// GET/PUT /users/me/game-reminder: one push a day at the person's time (Central),
// listing the games they are on the roster for, the next day's or the same day's.

export interface GameReminderSettingsDto {
  enabled: boolean;
  /** true: tomorrow's games; false: today's. */
  dayBefore: boolean;
  /** "08:00", Central */
  time: string;
}

/** Leave a field out to keep it. */
export interface UpdateGameReminderRequest {
  enabled?: boolean;
  dayBefore?: boolean;
  time?: string;
}
