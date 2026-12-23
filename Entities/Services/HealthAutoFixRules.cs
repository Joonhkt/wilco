namespace Entities.Services;

/// <summary>
///     Safe actions done by themselves: an action goes on detection only if it is safe, reversible, never a deletion, with the setting
///     enabled, and once per point and per time window ("sante.gestes-surs.fenetre" setting).
/// </summary>
public static class HealthAutoFixRules
{
    /// <summary>Key of a point: block (datacenter or PBS), check, object.</summary>
    public static string Key(string targetId, string check, string? subject) => $"{targetId}|{check}|{subject}";

    /// <summary>True when the action may go by itself now.</summary>
    public static bool ShouldRun(bool enabled, bool safeAuto, bool deletion, DateTimeOffset? lastRun, DateTimeOffset now, TimeSpan window) =>
        enabled && safeAuto && !deletion && (lastRun is not { } last || now - last >= window);
}
