namespace Entities.Models;

/// <summary>Duration of "Silence notifications" for a datacenter.</summary>
public enum NotificationSilenceChoice
{
    OneHour,
    FourHours,
    UntilEight
}

/// <summary>Mute the notifications of a datacenter: 1 h, 4 h or until the next 8 a.m.</summary>
public sealed record NotificationSilenceRequest
{
    public NotificationSilenceChoice Choice { get; init; }

    /// <summary>Critical events (node offline, quorum lost…) go out despite the mute; ticked by default.</summary>
    public bool AllowCritical { get; init; } = true;
}

/// <summary>Mute of a datacenter's notifications: end (null: notifications active), who set it.</summary>
public sealed record NotificationSilenceDto
{
    public DateTimeOffset? Until { get; init; }
    public string? SetBy { get; init; }

    /// <summary>Critical events go out despite the mute.</summary>
    public bool AllowCritical { get; init; } = true;
}
