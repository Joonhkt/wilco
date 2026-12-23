namespace Entities.Models;

/// <summary>Types of objects that go through the trash: the key is kept in the database, never renamed.</summary>
public static class TrashKinds
{
    public const string Wall = "wall";
    public const string FirewallProfile = "firewall-profile";
    public const string ActionSchedule = "action-schedule";
    public const string Theme = "theme";
    public const string Probe = "probe";

    public static IReadOnlyList<string> All { get; } = [Wall, FirewallProfile, ActionSchedule, Theme, Probe];
}

/// <summary>An item in the trash: the deleted object, who and when, and the days it has left before being erased.</summary>
public sealed record TrashItemDto
{
    public long Id { get; init; }
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>Detail useful on screen (datacenter of a schedule, customer of a probe), or nothing.</summary>
    public string? Detail { get; init; }

    public string DeletedBy { get; init; } = "";
    public DateTimeOffset DeletedAt { get; init; }

    /// <summary>Whole days before erasure (0: erased at the next purge).</summary>
    public int DaysLeft { get; init; }
}

/// <summary>Result of a restore: the name under which the object comes back and what has changed or been lost in the meantime.</summary>
public sealed record TrashRestoreResultDto
{
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = [];
}
