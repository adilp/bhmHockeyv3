using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;

namespace BHMHockey.Api.Services;

/// <summary>
/// Size and range limits on what a request may ask the server to store. Before
/// this, no request had any: negative player counts, megabyte strings and dates
/// in year 1 were written as sent (or, where a column had a length, came back as
/// a 500 from the database).
///
/// The rules of this file:
///
/// 1. Only values that are clearly not legitimate are refused. Every bound sits
///    well outside what the app's forms can produce (those cap a game at 2-100
///    skaters and 15-480 minutes, and send short single-line names), outside the
///    data already stored, and at or inside the column definitions.
///
/// 2. A refusal is an InvalidOperationException whose message names the field.
///    Every controller in front of these services already turns that into
///    400 { "message": "..." } - the one error shape every app version reads.
///    Nothing here uses [ApiController] model validation, whose automatic 400 has
///    a different shape.
///
/// 3. On an edit, a field is checked only when the value sent DIFFERS from the
///    stored one. The app's edit forms send every field back each time, so a
///    record whose stored value predates a rule can still be saved - only the
///    field actually being changed has to pass.
///
/// 4. Null means "not sent" and is never refused. Empty strings pass every length
///    rule; the few "required" rules (a new organization's name, a guest's name)
///    are on fields the app cannot send blank.
///
/// Deliberately not here: event visibility and organization ownership (validated
/// in EventService), sign-up / login / password requests, game results and past
/// games (which validate themselves), and tournaments.
/// </summary>
public static class RequestLimits
{
    // ---- people -----------------------------------------------------------
    /// <summary>Users.FirstName / LastName are varchar(100).</summary>
    public const int PersonNameMax = 100;
    public const int PhoneNumberMax = 40;

    // ---- events -----------------------------------------------------------
    public const int EventNameMax = 200;
    public const int DescriptionMax = 5000;
    public const int VenueMax = 500;
    public const int MaxPlayersMin = 1;
    public const int MaxPlayersMax = 500;
    public const int DurationMinutesMin = 1;
    public const int DurationMinutesMax = 1440;          // one day
    public const decimal CostMax = 10_000m;
    public const int SkillLevelsMaxCount = 20;           // there are four levels
    public static readonly DateTime EarliestDate = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public const int LatestDateYearsAhead = 10;
    public static readonly string[] EventStatuses = { "Draft", "Published", "Full", "Completed", "Cancelled" };

    // ---- roster -----------------------------------------------------------
    public const int RosterOrderItemsMax = 1000;
    public const int RosterOrderMax = 9999;
    public const int SlotLabelsMaxCount = 500;
    public const int SlotIndexMax = 999;
    public const int SlotLabelMax = 10;                  // the app's labels are LW, RW, C, LD, RD

    // ---- organizations ----------------------------------------------------
    /// <summary>Organizations.Name is varchar(200).</summary>
    public const int OrganizationNameMax = 200;
    public const int LocationMax = 500;

    // ---- waivers ----------------------------------------------------------
    public const int WaiverTextMax = 50_000;
    public static readonly DateTime EarliestDateOfBirth = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // ---- badges (the BadgeTypes column lengths) ---------------------------
    public const int BadgeCodeMax = 100;
    public const int BadgeNameMax = 200;
    public const int BadgeDescriptionMax = 500;
    public const int BadgeIconNameMax = 100;
    public const int BadgeCategoryMax = 50;
    public const int BadgeSortPriorityMin = -10_000;
    public const int BadgeSortPriorityMax = 10_000;
    public const int BadgeOccasionMax = 500;

    // ---- paging -----------------------------------------------------------
    public const int NotificationsPageMax = 50;

    // =====================================================================
    // Events
    // =====================================================================

    public static void ValidateNewEvent(CreateEventRequest request, DateTime utcNow)
    {
        MaxLength(request.Name, EventNameMax, "Event name");
        MaxLength(request.Description, DescriptionMax, "Description");
        MaxLength(request.Venue, VenueMax, "Venue");
        DateInRange(request.EventDate, utcNow, "Event date");
        DateInRange(request.RegistrationDeadline, utcNow, "Registration deadline");
        Range(request.Duration, DurationMinutesMin, DurationMinutesMax, "Duration", "minutes");
        Range(request.MaxPlayers, MaxPlayersMin, MaxPlayersMax, "Max players");
        Range(request.Cost, 0m, CostMax, "Cost");
        MaxCount(request.SkillLevels, SkillLevelsMaxCount, "Skill levels");
    }

    /// <summary>Only the fields whose sent value differs from <paramref name="stored"/> are checked.</summary>
    public static void ValidateEventUpdate(UpdateEventRequest request, Event stored, DateTime utcNow)
    {
        if (request.Name != stored.Name) MaxLength(request.Name, EventNameMax, "Event name");
        if (request.Description != stored.Description) MaxLength(request.Description, DescriptionMax, "Description");
        if (request.Venue != stored.Venue) MaxLength(request.Venue, VenueMax, "Venue");
        if (request.EventDate != stored.EventDate) DateInRange(request.EventDate, utcNow, "Event date");
        if (request.RegistrationDeadline != stored.RegistrationDeadline) DateInRange(request.RegistrationDeadline, utcNow, "Registration deadline");
        if (request.Duration != stored.Duration) Range(request.Duration, DurationMinutesMin, DurationMinutesMax, "Duration", "minutes");
        if (request.MaxPlayers != stored.MaxPlayers) Range(request.MaxPlayers, MaxPlayersMin, MaxPlayersMax, "Max players");
        if (request.Cost != stored.Cost) Range(request.Cost, 0m, CostMax, "Cost");
        if (request.SkillLevels != null && !SameItems(request.SkillLevels, stored.SkillLevels))
            MaxCount(request.SkillLevels, SkillLevelsMaxCount, "Skill levels");
        if (request.Status != null && request.Status != stored.Status && !EventStatuses.Contains(request.Status))
            throw new InvalidOperationException($"Status must be one of: {string.Join(", ", EventStatuses)}.");
        ValidateSlotPositionLabels(request.SlotPositionLabels, stored.SlotPositionLabels);
    }

    /// <summary>
    /// The labels arrive as the whole map each time; only entries that are new or
    /// changed are checked, and the count only when it grew.
    /// </summary>
    public static void ValidateSlotPositionLabels(Dictionary<int, string>? sent, Dictionary<int, string>? stored)
    {
        if (sent == null) return;

        if (sent.Count > SlotLabelsMaxCount && sent.Count > (stored?.Count ?? 0))
            throw new InvalidOperationException($"Slot position labels must not have more than {SlotLabelsMaxCount} entries.");

        foreach (var (slot, label) in sent)
        {
            if (stored != null && stored.TryGetValue(slot, out var existing) && existing == label) continue;

            if (slot < 0 || slot > SlotIndexMax)
                throw new InvalidOperationException($"Slot position labels: slot {slot} is out of range (0 to {SlotIndexMax}).");
            if (label != null && label.Length > SlotLabelMax)
                throw new InvalidOperationException($"Slot position labels: a label must be {SlotLabelMax} characters or fewer.");
        }
    }

    /// <summary>The roster order an organizer saves. An order is checked only where it differs from the stored one.</summary>
    public static void ValidateRosterOrder(IReadOnlyCollection<RosterOrderItem>? items, IEnumerable<EventRegistration> stored)
    {
        if (items == null)
            throw new InvalidOperationException("Roster order: items are required.");
        if (items.Count > RosterOrderItemsMax)
            throw new InvalidOperationException($"Roster order must not list more than {RosterOrderItemsMax} players.");

        var storedOrder = stored.ToDictionary(r => r.Id, r => r.RosterOrder);
        foreach (var item in items)
        {
            if (item == null || !storedOrder.TryGetValue(item.RegistrationId, out var current)) continue; // ignored by the save too
            if (item.RosterOrder == current) continue;
            if (item.RosterOrder < 0 || item.RosterOrder > RosterOrderMax)
                throw new InvalidOperationException($"Roster order must be between 0 and {RosterOrderMax}.");
        }
    }

    // =====================================================================
    // Guest players
    // =====================================================================

    /// <summary>
    /// A guest needs a name, and it has to fit the column. On an edit pass the
    /// stored guest: a name sent back unchanged is not checked.
    /// </summary>
    public static void ValidateGuestName(string? firstName, string? lastName, User? stored = null)
    {
        if (stored == null || firstName != stored.FirstName) RequiredName(firstName, "First name");
        if (stored == null || lastName != stored.LastName) RequiredName(lastName, "Last name");
    }

    // =====================================================================
    // Profile
    // =====================================================================

    public static void ValidateProfileUpdate(UpdateUserProfileRequest request, User stored)
    {
        if (request.FirstName != stored.FirstName) MaxLength(request.FirstName, PersonNameMax, "First name");
        if (request.LastName != stored.LastName) MaxLength(request.LastName, PersonNameMax, "Last name");
        if (request.PhoneNumber != stored.PhoneNumber) MaxLength(request.PhoneNumber, PhoneNumberMax, "Phone number");

        // "goalie" and "Goalie" are the same position; listing both cannot be stored
        if (request.Positions != null &&
            request.Positions.Keys.Select(k => k.ToLowerInvariant()).Distinct().Count() != request.Positions.Count)
        {
            throw new InvalidOperationException("Positions must not list the same position more than once.");
        }
    }

    // =====================================================================
    // Organizations
    // =====================================================================

    public static void ValidateNewOrganization(CreateOrganizationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new InvalidOperationException("Organization name is required.");
        MaxLength(request.Name, OrganizationNameMax, "Organization name");
        MaxLength(request.Description, DescriptionMax, "Description");
        MaxLength(request.Location, LocationMax, "Location");
        MaxCount(request.SkillLevels, SkillLevelsMaxCount, "Skill levels");
        Range(request.DefaultCost, 0m, CostMax, "DefaultCost");
        TimeOfDay(request.DefaultStartTime, "DefaultStartTime");
    }

    /// <summary>
    /// Only the fields whose sent value differs from <paramref name="stored"/> are
    /// checked. (The older event-default rules in OrganizationService - duration,
    /// max players, day of week, venue length, visibility - are separate and unchanged.)
    /// </summary>
    public static void ValidateOrganizationUpdate(UpdateOrganizationRequest request, Organization stored)
    {
        if (request.Name != null && request.Name != stored.Name)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                throw new InvalidOperationException("Organization name is required.");
            MaxLength(request.Name, OrganizationNameMax, "Organization name");
        }
        if (request.Description != stored.Description) MaxLength(request.Description, DescriptionMax, "Description");
        if (request.Location != stored.Location) MaxLength(request.Location, LocationMax, "Location");
        if (request.SkillLevels != null && !SameItems(request.SkillLevels, stored.SkillLevels))
            MaxCount(request.SkillLevels, SkillLevelsMaxCount, "Skill levels");
        if (request.DefaultCost != stored.DefaultCost) Range(request.DefaultCost, 0m, CostMax, "DefaultCost");
        if (request.DefaultStartTime != stored.DefaultStartTime) TimeOfDay(request.DefaultStartTime, "DefaultStartTime");
    }

    // =====================================================================
    // Waivers
    // =====================================================================

    /// <summary>A NEW waiver text (the caller has already returned for text identical to the current version).</summary>
    public static void ValidateWaiverText(string text)
    {
        MaxLength(text, WaiverTextMax, "Waiver text");
    }

    // =====================================================================
    // Badges
    // =====================================================================

    public static void ValidateBadgeType(string code, string name, string description, string iconName, string? category, int sortPriority)
    {
        MaxLength(code, BadgeCodeMax, "Code");
        MaxLength(name, BadgeNameMax, "Name");
        MaxLength(description, BadgeDescriptionMax, "Description");
        MaxLength(iconName, BadgeIconNameMax, "Icon name");
        MaxLength(category?.Trim(), BadgeCategoryMax, "Category");
        Range(sortPriority, BadgeSortPriorityMin, BadgeSortPriorityMax, "Sort priority");
    }

    public static void ValidateBadgeAward(string badgeCode, string? occasion)
    {
        MaxLength(badgeCode, BadgeCodeMax, "Badge code");
        MaxLength(occasion?.Trim(), BadgeOccasionMax, "Occasion");
    }

    // =====================================================================
    // Paging
    // =====================================================================

    /// <summary>
    /// Paging values are clamped, never refused: a negative offset reads from the
    /// start, a negative limit reads nothing, and a limit above
    /// <paramref name="maxLimit"/> reads <paramref name="maxLimit"/>.
    /// </summary>
    public static (int Offset, int Limit) ClampPaging(int offset, int limit, int maxLimit)
    {
        return (Math.Max(offset, 0), Math.Clamp(limit, 0, maxLimit));
    }

    // =====================================================================
    // The checks
    // =====================================================================

    private static void MaxLength(string? value, int max, string field)
    {
        if (value != null && value.Length > max)
            throw new InvalidOperationException($"{field} must be {max} characters or fewer.");
    }

    private static void RequiredName(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{field} is required.");
        MaxLength(value, PersonNameMax, field);
    }

    private static void Range(int? value, int min, int max, string field, string? unit = null)
    {
        if (value.HasValue && (value.Value < min || value.Value > max))
            throw new InvalidOperationException($"{field} must be between {min} and {max}{(unit == null ? "" : " " + unit)}.");
    }

    private static void Range(decimal? value, decimal min, decimal max, string field)
    {
        if (value.HasValue && (value.Value < min || value.Value > max))
            throw new InvalidOperationException($"{field} must be between {min:0} and {max:0}.");
    }

    private static void MaxCount<T>(ICollection<T>? values, int max, string field)
    {
        if (values != null && values.Count > max)
            throw new InvalidOperationException($"{field} must not have more than {max} entries.");
    }

    private static void DateInRange(DateTime? value, DateTime utcNow, string field)
    {
        if (!value.HasValue) return;
        if (value.Value < EarliestDate || value.Value > utcNow.AddYears(LatestDateYearsAhead))
            throw new InvalidOperationException(
                $"{field} must be between the year {EarliestDate.Year} and {LatestDateYearsAhead} years from now.");
    }

    private static void TimeOfDay(TimeSpan? value, string field)
    {
        if (value.HasValue && (value.Value < TimeSpan.Zero || value.Value >= TimeSpan.FromDays(1)))
            throw new InvalidOperationException($"{field} must be a time of day between 00:00 and 23:59.");
    }

    private static bool SameItems(List<string> sent, List<string>? stored) =>
        stored != null && sent.SequenceEqual(stored);
}
