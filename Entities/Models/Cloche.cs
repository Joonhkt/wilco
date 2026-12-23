using System.Text.Json.Serialization;
using Entities.Localization;

namespace Entities.Models;

/// <summary>Family of a bell line: one filter of the panel and one switch in My account each.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BellFamily>))]
public enum BellFamily
{
    /// <summary>Client alerts: probe down, VPN cut, expiring certificate.</summary>
    Clients,

    /// <summary>My failed tasks, and the reminder of the VMs kept after a move.</summary>
    Tasks,

    /// <summary>Admin requests to confirm (removal of an admin role requested by another admin).</summary>
    Admin,

    /// <summary>New critical vulnerabilities (configured score or higher, or exploited), once per vulnerability.</summary>
    Vulnerabilities,

    /// <summary>Infrastructure: node or datacenter unreachable; also quorum, storage filling up, HA, certificate, updates, Health.</summary>
    Nodes,

    /// <summary>Backups: run failed, missed or with warnings, summary of a run, PBS nearly full, VMs without backup.</summary>
    Backups,

    /// <summary>Operations: failed Proxmox task, maintenance finished, locked VM, Docker containers, report email.</summary>
    Operations,

    /// <summary>Lab: expiring environment, extension request, answer to my request.</summary>
    Labo
}

/// <summary>
///     Means by which a family of notifications reaches a person (all notifications are possible by every means): the bell, an email to
///     their address, a direct Teams message (through Entra ID) and their personal webhook. Teams and webhook are only sent if the person
///     has configured their destination (<see cref="NotificationDestinationsDto" />); the administrators' shared channels stay in
///     Settings › Notifications.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<NotificationRoute>))]
public enum NotificationRoute
{
    Bell,
    Mail,
    Teams,
    Webhook
}

/// <summary>One choice: this family, by this means, yes or no.</summary>
public sealed record NotificationChoiceDto
{
    public BellFamily Family { get; init; }
    public NotificationRoute Route { get; init; }
    public bool Enabled { get; init; }

    /// <summary>Reading: chosen by the person themselves (false: the default of their profiles, or wilco's).</summary>
    public bool Personal { get; init; }

    /// <summary>Reading: not chosen by the person, but set by one of their profiles (the "profile" mark in My account).</summary>
    public bool FromProfile { get; init; }

    /// <summary>Reading: means this person can use (email: a valid address; Teams and webhook: their destination configured).</summary>
    public bool Available { get; init; } = true;
}

/// <summary>Notification choices of a person, or defaults of a profile: one line per family and per means.</summary>
public sealed record NotificationChoicesDto
{
    /// <summary>Profile of the defaults (null: a person's choices).</summary>
    public string? Profile { get; init; }

    public IReadOnlyList<NotificationChoiceDto> Choices { get; init; } = [];

    /// <summary>Defaults of a profile: the families its functions open (the others are greyed out, "the role does not open this family"); null: not applicable.</summary>
    public IReadOnlyList<BellFamily>? OpenFamilies { get; init; }
}

/// <summary>Choices to save (only the lines sent change).</summary>
public sealed record NotificationChoicesRequest
{
    public IReadOnlyList<NotificationChoiceDto> Choices { get; init; } = [];
}

/// <summary>A personal destination (Teams or webhook): configured or not, its name, result of its last test. The webhook address never leaves it.</summary>
public sealed record NotificationDestinationDto
{
    public NotificationRoute Route { get; init; }

    /// <summary>Destination saved (Teams linked, webhook address kept).</summary>
    public bool Configured { get; init; }

    /// <summary>Can be configured: Teams requires Entra ID connected to wilco; false: "Link my Teams" is greyed out.</summary>
    public bool Usable { get; init; } = true;

    /// <summary>Teams: the person's name in Entra ID; webhook: the host only ("ntfy.example.com"), never the address.</summary>
    public string? Label { get; init; }

    /// <summary>Webhook: payload format.</summary>
    public WebhookFormat? Format { get; init; }

    public DateTimeOffset? LastTestAt { get; init; }
    public bool? LastTestSuccess { get; init; }
    public string? LastTestMessage { get; init; }
}

/// <summary>My destinations (My account › Notifications): my email address, my Teams, my webhook.</summary>
public sealed record NotificationDestinationsDto
{
    /// <summary>Address of my account; null without an address.</summary>
    public string? Mail { get; init; }

    public bool MailUsable { get; init; }
    public NotificationDestinationDto Teams { get; init; } = new() { Route = NotificationRoute.Teams };
    public NotificationDestinationDto Webhook { get; init; } = new() { Route = NotificationRoute.Webhook };
}

/// <summary>My webhook: full address (which often carries a token) and format; the address is never read back after saving.</summary>
public sealed record PersonalWebhookRequest
{
    public WebhookFormat Format { get; init; }
    public string Url { get; init; } = "";

    /// <summary>The address is never shown, not even in a log.</summary>
    public override string ToString() => $"{nameof(PersonalWebhookRequest)} {{ Format = {Format}, Url = {(string.IsNullOrEmpty(Url) ? "(vide)" : "***")} }}";
}

/// <summary>Colour of a bell line: its icon, like the other badges of the application.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BellTone>))]
public enum BellTone
{
    Danger,
    Warning,
    Info,
    Muted
}

/// <summary>
///     Action offered in a bell line ("alert = direct action"): a button that settles the line without leaving the panel. One kind per
///     action, never an address written by the server: the front end itself makes the matching API call.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<BellActionKind>))]
public enum BellActionKind
{
    /// <summary>Accept an access request (<see cref="AdminGesture.GroupArrival" />): <c>POST api/rights/admin-revocations/{id}/confirm</c>.</summary>
    AccessAccept,

    /// <summary>Refuse an access request: <c>POST api/rights/admin-revocations/{id}/refuse</c>.</summary>
    AccessRefuse
}

/// <summary>A button of a bell line: its label (already in the person's language), its action and the target object (request identifier).</summary>
public sealed record BellActionDto
{
    public required string Label { get; init; }
    public BellActionKind Kind { get; init; }
    public required string Target { get; init; }

    /// <summary>The main action of the line (solid button); the other one is discreet.</summary>
    public bool Primary { get; init; }
}

/// <summary>A bell line: what is happening, on what, since when, the page that covers it; read or not by the person.</summary>
public sealed record BellItemDto
{
    /// <summary>Stable key of the object ("nodes:node:paris:pve-node-03"): what the person has read.</summary>
    public required string Key { get; init; }

    public BellFamily Family { get; init; }

    /// <summary>What is happening ("pve-node-03 unreachable").</summary>
    public required string Title { get => ResourceTexts.InViewerLanguage(field)!; init; }

    /// <summary>Detail ("Paris DC1", "score 9.8 · exploited"); null without detail. A text saved in the other language is rendered in the person's own.</summary>
    public string? Detail { get => ResourceTexts.InViewerLanguage(field); init; }

    /// <summary>Page of the object, opened by clicking the line.</summary>
    public required string Link { get; init; }

    /// <summary>Bootstrap Icons icon ("bi-hdd-network").</summary>
    public string Icon { get; init; } = "bi-bell";

    public BellTone Tone { get; init; } = BellTone.Info;

    /// <summary>Known start (end of a task, VPN cut); null if not known.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>Read by the person on this date; null: new.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Buttons of the line (two at most: the main one then the other); empty: the line only leads to its page.</summary>
    public IReadOnlyList<BellActionDto> Actions { get; init; } = [];
}

/// <summary>A bell family for the person: opened by their rights, followed (My account), new lines and total.</summary>
public sealed record BellFamilyDto
{
    public BellFamily Family { get; init; }

    /// <summary>Their rights open the page of the family; false: greyed out, "depending on your rights".</summary>
    public bool Allowed { get; init; }

    /// <summary>Followed in My account (all are by default).</summary>
    public bool Followed { get; init; } = true;

    public int New { get; init; }
    public int Total { get; init; }
}

/// <summary>The person's bell: new lines then read ones (kept for the configured time), its families, and the failed readings.</summary>
public sealed record BellDto
{
    public IReadOnlyList<BellItemDto> Items { get; init; } = [];
    public IReadOnlyList<BellFamilyDto> Families { get; init; } = [];

    /// <summary>New lines of the followed families: the red badge.</summary>
    public int New { get; init; }

    /// <summary>Days a read line stays in the panel (Settings › Notifications).</summary>
    public int ReadDays { get; init; }

    /// <summary>Unreadable sources ("Clients : …"): their lines are missing, the pages remain.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>A slow source has not finished its first reading yet (API startup): the panel reads again right after.</summary>
    public bool Pending { get; init; }
}

/// <summary>Lines marked as read ("Mark read" on hover, or opened by a click).</summary>
public sealed record BellReadRequest
{
    public IReadOnlyList<string> Keys { get; init; } = [];
}

/// <summary>"Mark all read": all the new lines of the chosen filter (null: all families).</summary>
public sealed record BellReadAllRequest
{
    public BellFamily? Family { get; init; }
}

/// <summary>My account › Notifications: the families turned off (none by default).</summary>
public sealed record BellFamiliesRequest
{
    public IReadOnlyList<BellFamily> Muted { get; init; } = [];
}
