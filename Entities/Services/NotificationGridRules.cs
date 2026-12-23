namespace Entities.Services;

/// <summary>My account › Notifications (family x channel grid), pure core: when to read the choices again.</summary>
public static class NotificationGridRules
{
    /// <summary>
    ///     Read the choices again? The first time, and when the configured role changes; not at each new render of the parent page (the
    ///     grid would go back to "Loading" and a switch clicked in the meantime would be lost).
    /// </summary>
    public static bool NeedsLoad(bool loaded, string? loadedRole, string? roleId) => !loaded || !string.Equals(loadedRole, roleId, StringComparison.Ordinal);
}
