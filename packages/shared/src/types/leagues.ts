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
