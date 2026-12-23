namespace Entities.Models;

/// <summary>Where the application address in effect comes from.</summary>
public enum PublicAddressSource
{
    /// <summary>Neither setting nor PUBLIC_URL: messages are sent without a link.</summary>
    None,

    /// <summary>PUBLIC_URL variable of the server (fallback).</summary>
    Environment,

    /// <summary>Setting from Parameters › Security.</summary>
    Setting
}

/// <summary>Application address (Parameters › Security): the one in effect, its source, and what depends on it.</summary>
public sealed record PublicAddressDto
{
    /// <summary>Address in effect, null if none.</summary>
    public string? Url { get; init; }

    public PublicAddressSource Source { get; init; }

    /// <summary>PUBLIC_URL variable of the server (fallback when the setting is empty).</summary>
    public string? EnvironmentUrl { get; init; }

    /// <summary>Sign-ins (OpenID, Entra ID) whose redirect address registered with the provider follows the address in effect.</summary>
    public IReadOnlyList<string> ReturnProviders { get; init; } = [];

    /// <summary>Last change of the setting, null if never set.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    public string? UpdatedBy { get; init; }
}

/// <summary>New address (empty: back to PUBLIC_URL), or address to test.</summary>
public sealed record PublicAddressRequest
{
    public string? Url { get; init; }
}

/// <summary>Result of the Test button: does the address respond, and is it really this {app}?</summary>
public sealed record PublicAddressTestDto
{
    public bool Reached { get; init; }

    public bool SameInstance { get; init; }

    public required string Message { get; init; }
}
