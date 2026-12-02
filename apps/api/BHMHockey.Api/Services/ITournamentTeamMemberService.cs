using BHMHockey.Api.Models.DTOs;

namespace BHMHockey.Api.Services;

/// <summary>
/// Service for managing tournament team members with invitation workflow (TRN-011).
/// Supports organizer-driven team building with Pending/Accepted/Declined statuses.
/// </summary>
public interface ITournamentTeamMemberService
{
    /// <summary>
    /// Adds a player to a team with Pending status (requires admin).
    /// </summary>
    /// <param name="tournamentId">Tournament ID</param>
    /// <param name="teamId">Team ID</param>
    /// <param name="userId">User ID to add</param>
    /// <param name="adminUserId">Admin performing the action</param>
    /// <returns>Created team member DTO</returns>
    /// <exception cref="UnauthorizedAccessException">If user is not tournament admin</exception>
    /// <exception cref="InvalidOperationException">If team is full or player already on another team</exception>
    Task<TournamentTeamMemberDto> AddPlayerAsync(Guid tournamentId, Guid teamId, Guid userId, Guid adminUserId);

    /// <summary>
    /// Removes a player from a team by setting LeftAt (soft delete, requires admin).
    /// </summary>
    /// <param name="tournamentId">Tournament ID</param>
    /// <param name="teamId">Team ID</param>
    /// <param name="userId">User ID to remove</param>
    /// <param name="adminUserId">Admin performing the action</param>
    /// <returns>True if removed, false if not found</returns>
    /// <exception cref="UnauthorizedAccessException">If user is not tournament admin</exception>
    Task<bool> RemovePlayerAsync(Guid tournamentId, Guid teamId, Guid userId, Guid adminUserId);

    /// <summary>
    /// Player responds to team invitation. Accept creates TournamentRegistration.
    /// </summary>
    /// <param name="tournamentId">Tournament ID</param>
    /// <param name="teamId">Team ID</param>
    /// <param name="userId">User ID responding</param>
    /// <param name="accept">True to accept, false to decline</param>
    /// <param name="position">Position (required if accept=true): "Goalie" or "Skater"</param>
    /// <param name="customResponses">JSON string of custom registration responses</param>
    /// <returns>Updated team member DTO</returns>
    /// <exception cref="InvalidOperationException">If member not found or already responded</exception>
    Task<TournamentTeamMemberDto> RespondAsync(
        Guid tournamentId,
        Guid teamId,
        Guid userId,
        bool accept,
        string? position,
        string? customResponses);

    /// <summary>
    /// Gets all team members for a team (excludes removed members where LeftAt is set).
    /// </summary>
    /// <param name="tournamentId">Tournament ID</param>
    /// <param name="teamId">Team ID</param>
    /// <param name="viewerUserId">Who is asking (null = nobody signed in). Decides whether
    /// each member's email is filled in: a member always gets their own; a tournament admin
    /// gets the address of members who accepted and a masked form for pending/declined
    /// invitations; everyone else gets an empty string.</param>
    /// <returns>List of team members with all statuses</returns>
    Task<List<TournamentTeamMemberDto>> GetTeamMembersAsync(Guid tournamentId, Guid teamId, Guid? viewerUserId);

    /// <summary>
    /// Transfers captaincy to another team member. Only current captain can transfer.
    /// New captain must have Status = Accepted.
    /// </summary>
    Task<TransferCaptainResponse> TransferCaptainAsync(
        Guid tournamentId,
        Guid teamId,
        Guid newCaptainUserId,
        Guid currentUserId);

    /// <summary>
    /// Gets all pending tournament team invitations for a user.
    /// Returns invitations where Status = "Pending" and LeftAt = null.
    /// </summary>
    /// <param name="userId">User ID to get invitations for</param>
    /// <returns>List of pending team invitations with team and tournament context</returns>
    Task<List<PendingTeamInvitationDto>> GetUserPendingInvitationsAsync(Guid userId);

    /// <summary>
    /// Searches for users to add to a team. Captain-accessible for pre-formed teams.
    /// </summary>
    /// <param name="tournamentId">Tournament ID</param>
    /// <param name="teamId">Team ID</param>
    /// <param name="query">Search query: part of a first or last name, or a complete email address</param>
    /// <param name="userId">User performing the search (captain or admin)</param>
    /// <returns>List of matching users (max 20) with their email masked, excluding guest
    /// players and users already on the team</returns>
    /// <exception cref="UnauthorizedAccessException">If user is not team captain or tournament admin</exception>
    Task<List<UserSearchResultDto>> SearchUsersAsync(
        Guid tournamentId,
        Guid teamId,
        string query,
        Guid userId);
}
