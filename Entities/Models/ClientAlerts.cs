using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Type of an alert on the Alerts page of the Clients area: one slice of the ring and one filter each.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientAlertCategory>))]
public enum ClientAlertCategory
{
    /// <summary>Backup missing or too old.</summary>
    Backup,

    /// <summary>Failed check: probe down, VPN cut, certificate to renew.</summary>
    Check,

    /// <summary>VM stopped although it should be running.</summary>
    VmStopped
}

/// <summary>A client's alert, ready to list: what is wrong, on what, since when, and the tab of the page that covers it.</summary>
public sealed record ClientAlertItemDto
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public ClientAlertCategory Category { get; init; }

    /// <summary>Stable kind of the alert ("vpn", "certificate", "MonitorDown"…): the bell recognizes the same alert from one day to the next.</summary>
    public string Kind { get; init; } = "";

    /// <summary>What is wrong ("last backup 9 d ago", "VPN down", "Web down").</summary>
    public required string Label { get; init; }

    /// <summary>VM or probe concerned; null for the whole client (VPN, certificate).</summary>
    public string? Subject { get; init; }

    /// <summary>The client is in its maintenance window: alert greyed out, "Planned maintenance".</summary>
    public bool Planned { get; init; }

    /// <summary>Short detail ("threshold 7 d", "for 2 d · by Julie Martin"); null without detail.</summary>
    public string? Hint { get; init; }

    /// <summary>Known start of the problem (sort: oldest first); null if not known.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Tab of the client page that shows the alert ("synthese", "controles").</summary>
    public required string Tab { get; init; }
}

/// <summary>Alerts page of the Clients area: the alerts of the visible clients, oldest first, and the failed readings.</summary>
public sealed record ClientAlertsDto
{
    public IReadOnlyList<ClientAlertItemDto> Items { get; init; } = [];

    /// <summary>Readings that failed (datacenter, connector), as on the clients home page.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}
