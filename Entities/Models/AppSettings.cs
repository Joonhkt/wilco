using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Kind of an application setting (Settings page).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingType>))]
public enum SettingType
{
    /// <summary>Integer, with unit and bounds.</summary>
    Integer,

    /// <summary>Decimal number (point or comma when entered).</summary>
    Decimal,

    Boolean,
    Text,

    /// <summary>One value from a list.</summary>
    Choice,

    /// <summary>Several values from a closed list, ticked in the page; stored separated by commas ("demarrer,arreter"), empty: none.</summary>
    MultiChoice
}

/// <summary>Where the value in use of a setting comes from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingSource>))]
public enum SettingSource
{
    /// <summary>Default value of the application.</summary>
    Default,

    /// <summary>
    ///     Value saved in the database: from the Settings page, or taken over only once from the old server configuration (in the name of
    ///     "system").
    /// </summary>
    Saved
}

/// <summary>An offered value of a multiple-choice setting.</summary>
public sealed record SettingChoice(string Value, string Label);

/// <summary>A setting, its definition and its value in use.</summary>
public sealed record SettingDto
{
    public required string Key { get; init; }
    public required string Group { get; init; }
    public required string Label { get; init; }
    public string Description { get; init; } = "";
    public SettingType Type { get; init; }
    public required string Default { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }

    /// <summary>Unit displayed after the value ("s", "min", "%", "at a time"…).</summary>
    public string? Unit { get; init; }

    public IReadOnlyList<SettingChoice> Choices { get; init; } = [];

    /// <summary>The change only takes effect after a restart of the API.</summary>
    public bool RequiresRestart { get; init; }

    /// <summary>Value in use.</summary>
    public required string Value { get; init; }

    public SettingSource Source { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>
    ///     Saved value that this version refuses (unreadable, or outside bounds changed by a version): the default applies instead,
    ///     and the Settings page says so ("ignored value"); null otherwise.
    /// </summary>
    public string? IgnoredValue { get; init; }
}

public sealed record SettingUpdateRequest
{
    public string Value { get; init; } = "";

    /// <summary>
    ///     Value displayed to the person when they changed the setting: if the value in use has changed in the meantime (another tab, another
    ///     administrator), saving is refused (409) instead of silently overwriting; null: no check.
    /// </summary>
    public string? ExpectedValue { get; init; }

    /// <summary>
    ///     Answer of an administrator passkey, required to switch off "Production arming by passkey" only (challenge of
    ///     <c>POST /api/settings/production-passkey/challenge</c>); ignored for any other setting.
    /// </summary>
    public PasskeyResponseRequest? Signature { get; init; }
}
