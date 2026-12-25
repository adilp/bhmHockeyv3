namespace BHMHockey.Api.Models.Entities;

public class Event
{
    public Guid Id { get; set; } = Guid.NewGuid();

    // Organization is optional - null means standalone/pickup game
    public Guid? OrganizationId { get; set; }
    public Organization? Organization { get; set; }

    public Guid CreatorId { get; set; }
    public User Creator { get; set; } = null!;
    public string? Name { get; set; }  // Optional - null means no custom name
    public string? Description { get; set; }
    public DateTime EventDate { get; set; }
    public int Duration { get; set; } = 60; // minutes
    public string? Venue { get; set; }
    public int MaxPlayers { get; set; } = 20;
    public decimal Cost { get; set; } = 0;
    public DateTime? RegistrationDeadline { get; set; }
    public string Status { get; set; } = "Published"; // Draft, Published, Full, Completed, Cancelled

    // Roster publication state - controls whether players can see roster/waitlist details
    // New events start unpublished; organizers must publish before players see placements
    public bool IsRosterPublished { get; set; } = false;

    // When true, registered/waitlisted players can see the ordered waitlist (names + positions,
    // no payment info) before the roster is published. Roster names stay hidden until publish.
    public bool ShowWaitlistBeforePublish { get; set; } = false;

    // Visibility controls who can see and register for the event
    // - Public: Anyone can see and register
    // - OrganizationMembers: Only subscribers of the organization (requires OrganizationId)
    // - InviteOnly: Only invited users can see/register (Phase B: will use EventInvitation table)
    public string Visibility { get; set; } = "Public";

    // Optional skill levels - if set, overrides organization's skill levels
    public List<string>? SkillLevels { get; set; }

    // Optional game-specific GroupMe link - overrides the organization's link when set
    public string? GroupMeLink { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // Reminder tracking - to avoid sending duplicates
    public DateTime? PlayerReminderSentAt { get; set; }
    public DateTime? OrganizerPaymentReminderSentAt { get; set; }

    // Publishing tracking - for roster publication state and reminders
    public DateTime? PublishedAt { get; set; }
    public DateTime? OrganizerPublishReminder24hSentAt { get; set; }
    public DateTime? OrganizerPublishReminder8hSentAt { get; set; }
    public DateTime? OrganizerPublishReminder5hSentAt { get; set; }
    public DateTime? NotFullReminderSentAt { get; set; }

    // Slot position labels - maps slot index to position label (e.g., {1: "C", 2: "LW"})
    public Dictionary<int, string>? SlotPositionLabels { get; set; }

    // Navigation properties
    public ICollection<EventRegistration> Registrations { get; set; } = new List<EventRegistration>();

    // A league game (set only by LeagueScheduleService): the season and the two teams
    // that play. Null on every pickup and skills game. None of this is on EventDto:
    // the installed app reads that shape, so league data has its own routes.
    // Lineups map Team1 to TeamAssignment "Black" and Team2 to "White", so an older
    // app still shows two sides.
    public Guid? LeagueSeasonId { get; set; }
    public LeagueSeason? LeagueSeason { get; set; }
    public Guid? LeagueTeam1Id { get; set; }
    public LeagueTeam? LeagueTeam1 { get; set; }
    public Guid? LeagueTeam2Id { get; set; }
    public LeagueTeam? LeagueTeam2 { get; set; }

    // Phase B: Uncomment when implementing invite system
    // public ICollection<EventInvitation> Invitations { get; set; } = new List<EventInvitation>();
}
