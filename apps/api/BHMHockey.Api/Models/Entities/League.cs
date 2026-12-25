namespace BHMHockey.Api.Models.Entities;

/// <summary>What an organization runs. Every organization that existed before leagues is Pickup.</summary>
public static class OrganizationTypes
{
    public const string Pickup = "Pickup";
    public const string Skills = "Skills";   // a label only, for now: behaves exactly as Pickup
    public const string League = "League";

    public static readonly string[] All = { Pickup, Skills, League };
}

public static class LeagueSeasonStatus
{
    public const string Current = "Current";
    public const string Archived = "Archived";
}

/// <summary>
/// One season of a league organization: a number of games (not of calendar weeks -
/// a season may break for holidays or rink conflicts). At most one season of an
/// organization is Current; the others are Archived and read-only.
/// </summary>
public class LeagueSeason
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;

    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public int LengthGames { get; set; }
    public string Status { get; set; } = LeagueSeasonStatus.Current;

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ArchivedAt { get; set; }

    public ICollection<LeagueTeam> Teams { get; set; } = new List<LeagueTeam>();
}

/// <summary>A team for one season: its own color (uniforms), a captain and an alternate captain.</summary>
public class LeagueTeam
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid SeasonId { get; set; }
    public LeagueSeason Season { get; set; } = null!;

    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = string.Empty;   // "#RRGGBB"

    // Both must be members of this team. The alternate can do everything the captain can.
    public Guid? CaptainUserId { get; set; }
    public User? Captain { get; set; }
    public Guid? AlternateCaptainUserId { get; set; }
    public User? AlternateCaptain { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<LeagueTeamMember> Members { get; set; } = new List<LeagueTeamMember>();
}

/// <summary>
/// A player on a team for one season. SeasonId is repeated here so that "one team
/// per player per season" is a unique index, not a hope.
/// </summary>
public class LeagueTeamMember
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TeamId { get; set; }
    public LeagueTeam Team { get; set; } = null!;
    public Guid SeasonId { get; set; }

    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public Guid AddedByUserId { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    // League fees are paid up front for the season; the commissioner marks it here.
    public DateTime? SeasonPaidAt { get; set; }
    public Guid? SeasonPaidMarkedByUserId { get; set; }
}

public static class LeagueSubStatus
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Declined = "Declined";
    public const string Withdrawn = "Withdrawn";
}

/// <summary>
/// A sub asked for one league game by a team's captain. A skater sub comes from the
/// team on the bye that day and waits for the other team's captain to approve it; a
/// goalie sub can be any goalie and needs no approval. Once approved the sub is an
/// ordinary registration on the game; this row stays as the record of who asked and
/// who approved.
/// </summary>
public class LeagueSubRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid EventId { get; set; }
    public Event Event { get; set; } = null!;
    public Guid TeamId { get; set; }                  // the team the sub plays for
    public LeagueTeam Team { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string Position { get; set; } = "Skater"; // "Skater" | "Goalie"
    public string Status { get; set; } = LeagueSubStatus.Pending;

    public Guid RequestedByUserId { get; set; }
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAt { get; set; }
}
