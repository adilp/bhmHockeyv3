using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public class OrganizationService : IOrganizationService
{
    private readonly AppDbContext _context;
    private readonly IOrganizationAdminService _adminService;
    private readonly IOrganizationWaiverService _waiverService;
    private readonly IEventService _eventService;
    private readonly IOrganizationJoinRequestService _joinRequestService;
    private readonly ILogger<OrganizationService> _logger;
    private static readonly HashSet<string> ValidSkillLevels = new() { "Gold", "Silver", "Bronze", "D-League" };

    public OrganizationService(
        AppDbContext context,
        IOrganizationAdminService adminService,
        IOrganizationWaiverService waiverService,
        IEventService eventService,
        IOrganizationJoinRequestService joinRequestService,
        ILogger<OrganizationService> logger)
    {
        _context = context;
        _adminService = adminService;
        _waiverService = waiverService;
        _eventService = eventService;
        _joinRequestService = joinRequestService;
        _logger = logger;
    }

    private void ValidateSkillLevels(List<string>? skillLevels)
    {
        if (skillLevels == null || skillLevels.Count == 0) return;

        foreach (var level in skillLevels)
        {
            if (!ValidSkillLevels.Contains(level))
            {
                throw new InvalidOperationException($"Invalid skill level: '{level}'. Valid values: Gold, Silver, Bronze, D-League");
            }
        }
    }

    private void ValidateEventDefaults(
        int? defaultDayOfWeek,
        int? defaultDurationMinutes,
        int? defaultMaxPlayers,
        decimal? defaultCost,
        string? defaultVenue,
        string? defaultVisibility)
    {
        if (defaultDayOfWeek.HasValue && (defaultDayOfWeek.Value < 0 || defaultDayOfWeek.Value > 6))
        {
            throw new InvalidOperationException("DefaultDayOfWeek must be between 0 (Sunday) and 6 (Saturday).");
        }

        if (defaultDurationMinutes.HasValue && (defaultDurationMinutes.Value < 15 || defaultDurationMinutes.Value > 480))
        {
            throw new InvalidOperationException("DefaultDurationMinutes must be between 15 and 480 minutes.");
        }

        if (defaultMaxPlayers.HasValue && (defaultMaxPlayers.Value < 2 || defaultMaxPlayers.Value > 100))
        {
            throw new InvalidOperationException("DefaultMaxPlayers must be between 2 and 100.");
        }

        if (defaultCost.HasValue && defaultCost.Value < 0)
        {
            throw new InvalidOperationException("DefaultCost must be greater than or equal to 0.");
        }

        if (defaultVenue != null && defaultVenue.Length > 200)
        {
            throw new InvalidOperationException("DefaultVenue must not exceed 200 characters.");
        }

        if (defaultVisibility != null)
        {
            var validVisibilities = new HashSet<string> { "Public", "OrganizationMembers", "InviteOnly" };
            if (!validVisibilities.Contains(defaultVisibility))
            {
                throw new InvalidOperationException($"Invalid DefaultVisibility: '{defaultVisibility}'. Valid values: Public, OrganizationMembers, InviteOnly");
            }
        }
    }

    public async Task<OrganizationDto> CreateAsync(CreateOrganizationRequest request, Guid creatorId)
    {
        ValidateSkillLevels(request.SkillLevels);
        ValidateEventDefaults(
            request.DefaultDayOfWeek,
            request.DefaultDurationMinutes,
            request.DefaultMaxPlayers,
            request.DefaultCost,
            request.DefaultVenue,
            request.DefaultVisibility);
        RequestLimits.ValidateNewOrganization(request); // sizes and ranges

        // Check for duplicate name
        var existingOrg = await _context.Organizations
            .FirstOrDefaultAsync(o => o.Name == request.Name);
        if (existingOrg != null)
        {
            throw new InvalidOperationException($"An organization with the name '{request.Name}' already exists.");
        }

        var organization = new Organization
        {
            Name = request.Name,
            Description = request.Description,
            Location = request.Location,
            SkillLevels = request.SkillLevels,
            CreatorId = creatorId,
            DefaultDayOfWeek = request.DefaultDayOfWeek,
            DefaultStartTime = request.DefaultStartTime,
            DefaultDurationMinutes = request.DefaultDurationMinutes,
            DefaultMaxPlayers = request.DefaultMaxPlayers,
            DefaultCost = request.DefaultCost,
            DefaultVenue = request.DefaultVenue,
            DefaultVisibility = request.DefaultVisibility,
            DefaultShowWaitlistBeforePublish = request.DefaultShowWaitlistBeforePublish,
            DefaultStartAsDraft = request.DefaultStartAsDraft,
            GroupMeLink = GroupMeLinkValidator.Normalize(request.GroupMeLink),
            IsPrivate = request.IsPrivate ?? false
        };

        _context.Organizations.Add(organization);

        // Add creator as the first admin
        var admin = new OrganizationAdmin
        {
            OrganizationId = organization.Id,
            UserId = creatorId,
            AddedByUserId = null  // Original creator has no AddedBy
        };
        _context.OrganizationAdmins.Add(admin);

        // Also subscribe creator as a member
        var subscription = new OrganizationSubscription
        {
            OrganizationId = organization.Id,
            UserId = creatorId
        };
        _context.OrganizationSubscriptions.Add(subscription);

        await _context.SaveChangesAsync();

        return await MapToDto(organization, creatorId);
    }

    public async Task<List<OrganizationDto>> GetAllAsync(Guid? currentUserId = null)
    {
        var organizations = await _context.Organizations
            .Where(o => o.IsActive)
            .Include(o => o.Subscriptions)
            .ToListAsync();

        var dtos = new List<OrganizationDto>();
        foreach (var org in organizations)
        {
            dtos.Add(await MapToDto(org, currentUserId));
        }

        return dtos;
    }

    public async Task<OrganizationDto?> GetByIdAsync(Guid id, Guid? currentUserId = null)
    {
        var organization = await _context.Organizations
            .Include(o => o.Subscriptions)
            .FirstOrDefaultAsync(o => o.Id == id && o.IsActive);

        return organization == null ? null : await MapToDto(organization, currentUserId);
    }

    public async Task<OrganizationDto?> UpdateAsync(Guid id, UpdateOrganizationRequest request, Guid userId)
    {
        var organization = await _context.Organizations
            .FirstOrDefaultAsync(o => o.Id == id);

        if (organization == null) return null;

        // Check if user is an admin
        var isAdmin = await _adminService.IsUserAdminAsync(id, userId);
        if (!isAdmin) return null;

        ValidateEventDefaults(
            request.DefaultDayOfWeek,
            request.DefaultDurationMinutes,
            request.DefaultMaxPlayers,
            request.DefaultCost,
            request.DefaultVenue,
            request.DefaultVisibility);
        RequestLimits.ValidateOrganizationUpdate(request, organization); // sizes and ranges, only of fields that changed

        if (request.Name != null && request.Name != organization.Name)
        {
            // Check for duplicate name
            var existingOrg = await _context.Organizations
                .FirstOrDefaultAsync(o => o.Name == request.Name && o.Id != id);
            if (existingOrg != null)
            {
                throw new InvalidOperationException($"An organization with the name '{request.Name}' already exists.");
            }
            organization.Name = request.Name;
        }
        if (request.Description != null) organization.Description = request.Description;
        if (request.Location != null) organization.Location = request.Location;
        if (request.SkillLevels != null)
        {
            ValidateSkillLevels(request.SkillLevels);
            organization.SkillLevels = request.SkillLevels;
        }
        if (request.DefaultDayOfWeek != null) organization.DefaultDayOfWeek = request.DefaultDayOfWeek;
        if (request.DefaultStartTime != null) organization.DefaultStartTime = request.DefaultStartTime;
        if (request.DefaultDurationMinutes != null) organization.DefaultDurationMinutes = request.DefaultDurationMinutes;
        if (request.DefaultMaxPlayers != null) organization.DefaultMaxPlayers = request.DefaultMaxPlayers;
        if (request.DefaultCost != null) organization.DefaultCost = request.DefaultCost;
        if (request.DefaultVenue != null) organization.DefaultVenue = request.DefaultVenue;
        if (request.DefaultVisibility != null) organization.DefaultVisibility = request.DefaultVisibility;
        if (request.DefaultShowWaitlistBeforePublish != null) organization.DefaultShowWaitlistBeforePublish = request.DefaultShowWaitlistBeforePublish;
        if (request.DefaultStartAsDraft != null) organization.DefaultStartAsDraft = request.DefaultStartAsDraft;
        // Flipping privacy never touches existing memberships - members are grandfathered in
        if (request.IsPrivate != null) organization.IsPrivate = request.IsPrivate.Value;
        // Empty/whitespace clears the link (Normalize returns null); null leaves it unchanged
        if (request.GroupMeLink != null) organization.GroupMeLink = GroupMeLinkValidator.Normalize(request.GroupMeLink);

        organization.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        return await MapToDto(organization, userId);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid userId)
    {
        var organization = await _context.Organizations
            .FirstOrDefaultAsync(o => o.Id == id);

        if (organization == null) return false;

        // Check if user is an admin
        var isAdmin = await _adminService.IsUserAdminAsync(id, userId);
        if (!isAdmin) return false;

        // Deleting the organization would strand its upcoming games: still on
        // players' schedules, with nobody able to run them. They have to be
        // cancelled first, which also tells everyone signed up.
        var now = DateTime.UtcNow;
        var hasUpcomingGames = await _context.Events
            .AnyAsync(e => e.OrganizationId == id && e.Status != "Cancelled" && e.EventDate > now);
        if (hasUpcomingGames)
        {
            _logger.LogWarning("Delete organization {OrganizationId} refused: it still has upcoming games", id);
            throw new InvalidOperationException(UpcomingGamesMessage);
        }

        organization.IsActive = false;
        await _context.SaveChangesAsync();

        return true;
    }

    /// <summary>The refusal given when deleting an organization that still has games to play.</summary>
    public const string UpcomingGamesMessage =
        "This organization still has upcoming games. Cancel them before deleting the organization.";

    /// <summary>The refusal given when removing the member who is the organization's only admin.</summary>
    public const string LastAdminMessage = "Cannot remove the last admin from an organization.";

    /// <summary>
    /// Join an organization. Public orgs subscribe instantly (unchanged); private
    /// orgs get a Pending join request instead - no subscription until an admin
    /// approves it.
    /// </summary>
    public async Task<SubscribeOutcome> SubscribeAsync(Guid organizationId, Guid userId)
    {
        var exists = await _context.OrganizationSubscriptions
            .AnyAsync(s => s.OrganizationId == organizationId && s.UserId == userId);

        if (exists) return SubscribeOutcome.AlreadySubscribed;

        var isPrivate = await _context.Organizations
            .Where(o => o.Id == organizationId)
            .Select(o => o.IsPrivate)
            .FirstOrDefaultAsync();

        if (isPrivate)
        {
            return await _joinRequestService.RequestJoinAsync(organizationId, userId);
        }

        var subscription = new OrganizationSubscription
        {
            OrganizationId = organizationId,
            UserId = userId
        };

        _context.OrganizationSubscriptions.Add(subscription);
        await _context.SaveChangesAsync();

        return SubscribeOutcome.Subscribed;
    }

    public async Task<bool> UnsubscribeAsync(Guid organizationId, Guid userId)
    {
        var subscription = await _context.OrganizationSubscriptions
            .FirstOrDefaultAsync(s => s.OrganizationId == organizationId && s.UserId == userId);

        if (subscription == null) return false;

        _context.OrganizationSubscriptions.Remove(subscription);
        await _context.SaveChangesAsync();

        // Leaving is not the same as being denied - drop the approved request so
        // the user can request to join again later
        await _joinRequestService.ClearApprovedRequestAsync(organizationId, userId);

        return true;
    }

    /// <summary>
    /// Leave an organization: unsubscribe AND cancel the user's upcoming
    /// Registered/Waitlisted registrations in that org's events. Cancellation
    /// reuses the standard path (CancelRegistrationAsync) so its waitlist
    /// promotion side effects fire. Past events are untouched. Idempotent.
    /// </summary>
    public async Task<bool> LeaveAsync(Guid organizationId, Guid userId)
    {
        var now = DateTime.UtcNow;

        var upcomingEventIds = await _context.EventRegistrations
            .Where(r => r.UserId == userId
                && (r.Status == "Registered" || r.Status == "Waitlisted")
                && r.Event.OrganizationId == organizationId
                && r.Event.EventDate > now
                && r.Event.Status != "Cancelled")
            .Select(r => r.EventId)
            .ToListAsync();

        foreach (var eventId in upcomingEventIds)
        {
            await _eventService.CancelRegistrationAsync(eventId, userId);
        }

        await UnsubscribeAsync(organizationId, userId);

        _logger.LogInformation(
            "User {UserId} left organization {OrganizationId}; cancelled {Count} upcoming registration(s)",
            userId, organizationId, upcomingEventIds.Count);

        return true;
    }

    public async Task<List<OrganizationSubscriptionDto>> GetUserSubscriptionsAsync(Guid userId)
    {
        var subscriptions = await _context.OrganizationSubscriptions
            .Include(s => s.Organization)
            .Where(s => s.UserId == userId && s.Organization.IsActive)
            .ToListAsync();

        var dtos = new List<OrganizationSubscriptionDto>();
        foreach (var sub in subscriptions)
        {
            var orgDto = await MapToDto(sub.Organization, userId);
            dtos.Add(new OrganizationSubscriptionDto(
                sub.Id,
                orgDto,
                sub.NotificationEnabled,
                sub.SubscribedAt
            ));
        }

        return dtos;
    }

    public async Task<List<OrganizationDto>> GetUserAdminOrganizationsAsync(Guid userId)
    {
        // Get organization IDs where user is an admin
        var adminOrgIds = await _context.OrganizationAdmins
            .Where(a => a.UserId == userId)
            .Select(a => a.OrganizationId)
            .ToListAsync();

        var organizations = await _context.Organizations
            .Include(o => o.Subscriptions)
            .Where(o => adminOrgIds.Contains(o.Id) && o.IsActive)
            .OrderBy(o => o.Name)
            .ToListAsync();

        var dtos = new List<OrganizationDto>();
        foreach (var org in organizations)
        {
            dtos.Add(await MapToDto(org, userId));
        }

        return dtos;
    }

    public async Task<List<OrganizationMemberDto>> GetMembersAsync(Guid organizationId, Guid requesterId)
    {
        // Check if requester is subscribed to the organization
        var isSubscribed = await _context.OrganizationSubscriptions
            .AnyAsync(s => s.OrganizationId == organizationId && s.UserId == requesterId);

        // Check if requester is an admin
        var isAdmin = await _adminService.IsUserAdminAsync(organizationId, requesterId);

        // Only subscribers or admins can see the members list
        if (!isSubscribed && !isAdmin)
        {
            return new List<OrganizationMemberDto>();
        }

        // Get all admin user IDs for this organization
        var adminUserIds = await _context.OrganizationAdmins
            .Where(a => a.OrganizationId == organizationId)
            .Select(a => a.UserId)
            .ToListAsync();

        // A deleted account keeps its membership (it comes back with the account)
        // but is not shown or counted while deleted
        var subscriptions = await _context.OrganizationSubscriptions
            .Include(s => s.User)
            .Where(s => s.OrganizationId == organizationId && s.User.IsActive)
            .OrderBy(s => s.User.LastName)
            .ThenBy(s => s.User.FirstName)
            .ToListAsync();

        // Get all member user IDs for batch queries
        var memberUserIds = subscriptions.Select(s => s.User.Id).ToList();

        // Rarest three badges + total per member for the compact member row -
        // the same ranking the event roster uses (see BadgeRanking).
        var badgeData = await BadgeRanking.TopRarestByUserAsync(_context, memberUserIds);
        var badgesByUser = badgeData.ToDictionary(kv => kv.Key, kv => kv.Value.TopBadges);
        var badgeCountsByUser = badgeData.ToDictionary(kv => kv.Key, kv => kv.Value.TotalCount);

        // Waiver status per member - ADMIN-ONLY (like member emails above), and
        // only meaningful when an active waiver exists. Null flags keep the
        // client waiver UI hidden entirely.
        HashSet<Guid>? acceptedUserIds = null;
        if (isAdmin)
        {
            var activeWaiverId = await _waiverService.GetActiveWaiverIdAsync(organizationId);
            if (activeWaiverId.HasValue)
            {
                acceptedUserIds = (await _context.WaiverAcceptances
                    .Where(a => a.WaiverId == activeWaiverId.Value && memberUserIds.Contains(a.UserId))
                    .Select(a => a.UserId)
                    .ToListAsync()).ToHashSet();
            }
        }

        // Build member DTOs
        var members = subscriptions.Select(s => new OrganizationMemberDto(
            s.User.Id,
            s.User.FirstName,
            s.User.LastName,
            isAdmin ? s.User.Email : null,
            s.User.Positions,
            s.SubscribedAt,
            adminUserIds.Contains(s.User.Id),
            badgesByUser.GetValueOrDefault(s.User.Id, new List<UserBadgeDto>()),
            badgeCountsByUser.GetValueOrDefault(s.User.Id, 0),
            acceptedUserIds == null ? null : acceptedUserIds.Contains(s.User.Id)
        )).ToList();

        return members;
    }

    public async Task<bool> RemoveMemberAsync(Guid organizationId, Guid memberUserId, Guid requesterId)
    {
        // Verify requester is an organization admin
        var isAdmin = await _adminService.IsUserAdminAsync(organizationId, requesterId);
        if (!isAdmin)
        {
            return false;
        }

        // Find the subscription
        var subscription = await _context.OrganizationSubscriptions
            .FirstOrDefaultAsync(s => s.OrganizationId == organizationId && s.UserId == memberUserId);

        if (subscription == null)
        {
            return false;
        }

        // A removed member keeps nothing the organization gave them. An admin
        // role goes too, unless that would leave the organization with no admin.
        var adminRole = await _context.OrganizationAdmins
            .FirstOrDefaultAsync(a => a.OrganizationId == organizationId && a.UserId == memberUserId);
        if (adminRole != null)
        {
            var hasAnotherAdmin = await _context.OrganizationAdmins
                .AnyAsync(a => a.OrganizationId == organizationId && a.UserId != memberUserId && a.User.IsActive);
            if (!hasAnotherAdmin)
            {
                throw new InvalidOperationException(LastAdminMessage);
            }
        }

        // Their sign-ups for games not yet played are cancelled the standard way
        // (CancelRegistrationAsync), so the next verified player is promoted and
        // the organizers are told. Games already played keep their rosters.
        var now = DateTime.UtcNow;
        var upcoming = await _context.EventRegistrations
            .Where(r => r.UserId == memberUserId
                && (r.Status == "Registered" || r.Status == "Waitlisted")
                && r.Event.OrganizationId == organizationId
                && r.Event.Status != "Cancelled")
            .Select(r => new { r.EventId, r.Event.EventDate, r.Event.Duration })
            .ToListAsync();
        var cancelled = 0;
        foreach (var registration in upcoming.Where(r => r.EventDate.AddMinutes(Math.Max(r.Duration, 0)) >= now))
        {
            await _eventService.CancelRegistrationAsync(registration.EventId, memberUserId);
            cancelled++;
        }

        if (adminRole != null)
        {
            _context.OrganizationAdmins.Remove(adminRole);
        }
        _context.OrganizationAutoRosterMembers.RemoveRange(
            await _context.OrganizationAutoRosterMembers
                .Where(m => m.OrganizationId == organizationId && m.UserId == memberUserId)
                .ToListAsync());

        // Remove the subscription
        _context.OrganizationSubscriptions.Remove(subscription);
        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "User {UserId} was removed from organization {OrganizationId} by {RequesterId}; cancelled {Count} upcoming registration(s)",
            memberUserId, organizationId, requesterId, cancelled);

        return true;
    }

    private async Task<OrganizationDto> MapToDto(Organization org, Guid? currentUserId)
    {
        // Deleted accounts keep their membership but are not counted as members
        var subscriberCount = await _context.OrganizationSubscriptions
            .CountAsync(s => s.OrganizationId == org.Id && s.User.IsActive);

        var isSubscribed = currentUserId.HasValue &&
            (org.Subscriptions?.Any(s => s.UserId == currentUserId.Value) ??
             await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == org.Id && s.UserId == currentUserId.Value));

        var isAdmin = currentUserId.HasValue &&
            await _adminService.IsUserAdminAsync(org.Id, currentUserId.Value);

        var myJoinRequestStatus = currentUserId.HasValue
            ? await _context.OrganizationJoinRequests
                .Where(r => r.OrganizationId == org.Id && r.UserId == currentUserId.Value)
                .Select(r => r.Status)
                .FirstOrDefaultAsync()
            : null;

        // ADMIN-ONLY (same privacy discipline as the member waiver flags):
        // non-admins must never learn how many people are waiting.
        int? pendingJoinRequestCount = isAdmin
            ? await _context.OrganizationJoinRequests
                .CountAsync(r => r.OrganizationId == org.Id && r.Status == OrganizationJoinRequestStatus.Pending)
            : null;

        return new OrganizationDto(
            org.Id,
            org.Name,
            org.Description,
            org.Location,
            org.SkillLevels,
            org.CreatorId,
            subscriberCount,
            isSubscribed,
            isAdmin,
            org.CreatedAt,
            org.DefaultDayOfWeek,
            org.DefaultStartTime,
            org.DefaultDurationMinutes,
            org.DefaultMaxPlayers,
            org.DefaultCost,
            org.DefaultVenue,
            org.DefaultVisibility,
            org.GroupMeLink,
            org.DefaultShowWaitlistBeforePublish,
            org.DefaultStartAsDraft,
            org.IsPrivate,
            myJoinRequestStatus,
            pendingJoinRequestCount
        );
    }
}
