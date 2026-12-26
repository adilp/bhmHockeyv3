using BHMHockey.Api.Data;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Who may look at a league's past (archived) seasons: the commissioner (any admin of the
/// organization), the captains and alternate captains of the current season, and whoever was
/// a captain or alternate in that past season. Other members see only the current season.
/// </summary>
public static class LeagueAccess
{
    public const string PastSeasonMessage = "Past seasons are open to the commissioner and the team captains";

    /// <summary>The commissioner, or a captain or alternate in the league's current season: sees every past season.</summary>
    public static async Task<bool> SeesAllPastSeasonsAsync(AppDbContext context, IOrganizationAdminService admins, Guid organizationId, Guid callerId)
    {
        if (await admins.IsUserAdminAsync(organizationId, callerId)) return true;
        return await context.LeagueTeams.AnyAsync(t =>
            t.Season.OrganizationId == organizationId && t.Season.Status == LeagueSeasonStatus.Current &&
            (t.CaptainUserId == callerId || t.AlternateCaptainUserId == callerId));
    }

    /// <summary>The current season is open to every member; a past one as described above.</summary>
    public static async Task<bool> CanSeeSeasonAsync(AppDbContext context, IOrganizationAdminService admins, LeagueSeason season, Guid callerId)
    {
        if (season.Status == LeagueSeasonStatus.Current) return true;
        if (await SeesAllPastSeasonsAsync(context, admins, season.OrganizationId, callerId)) return true;
        return await context.LeagueTeams.AnyAsync(t => t.SeasonId == season.Id &&
            (t.CaptainUserId == callerId || t.AlternateCaptainUserId == callerId));
    }
}
