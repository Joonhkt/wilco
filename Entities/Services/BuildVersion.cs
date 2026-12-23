using System.Globalization;
using System.Reflection;

namespace Entities.Services;

/// <summary>
///     Build number displayed under "wilco": the version, then the build time and date in local time (HHmmyyMMdd),
///     "1.0.0.1445261004" for a build of 4 October 2026 at 14:45. A development build has no time: the version alone.
/// </summary>
public static class BuildVersion
{
    /// <summary>Key of the <c>AssemblyMetadata</c> set by Directory.Build.props (build time in UTC, ISO 8601 format).</summary>
    public const string BuildTimeKey = "BuildTimeUtc";

    /// <summary>Version (Directory.Build.props) of an assembly, without the "+abc123" commit suffix; "0.0.0" if missing.</summary>
    public static string Of(Assembly assembly) =>
        (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>
    ///     Response of /health/live, anonymous: the state alone, without the version (which would help an attacker target a known vulnerability);
    ///     the Docker probes only read the HTTP code. The API's one also gives the application name (<paramref name="name" />), which is public: the
    ///     sign-in page displays it, and the interface reads it there before any sign-in.
    /// </summary>
    public static object Live(string status, string? name = null) => name is null ? new { status } : new { status, name };

    public static string Format(string version, DateTimeOffset? builtAt) =>
        builtAt is { } at ? $"{version}.{at.ToString("HHmmyyMMdd", CultureInfo.InvariantCulture)}" : version;

    /// <summary>Build time read from the metadata; null if missing or unreadable.</summary>
    public static DateTimeOffset? ParseBuildTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}
