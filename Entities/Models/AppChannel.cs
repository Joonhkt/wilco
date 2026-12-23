namespace Entities.Models;

/// <summary>
///     Application channel configured in Settings › Clients ("Stable", "Beta"… added, renamed, removed, ordered):
///     its name, its color (one of <c>AppChannels.Colors</c>, theme token) and the major number of its versions.
/// </summary>
public sealed record AppChannel(string Name, string Color, long Major);

/// <summary>Last known version of a channel ("2.3.0" for Beta).</summary>
public sealed record AppChannelVersion(AppChannel Channel, string Version);

/// <summary>Row of the channel editor (Settings › Clients), as entered: the major number stays text until it is saved.</summary>
public sealed record AppChannelDraft(string Name, string Color, string Major);
