namespace Entities.Services;

/// <summary>
///     Authentication mode (Authentication:Mode), same rule for the API and the interface. Empty or "Local": local accounts, directory and
///     OpenID providers (Entra ID included) configured in the application; "Dev": fixed user (demo, dev machine).
/// </summary>
public static class AuthModeRules
{
    public const string Dev = "Dev";
    public const string Local = "Local";

    /// <summary>True for Dev mode; unknown value: stop at startup (a typo must not open another mode).</summary>
    public static bool IsDev(string? mode) => Normalize(mode) == Dev;

    private static string Normalize(string? mode) => (mode ?? "").Trim() switch
    {
        "" => Local,
        var m when string.Equals(m, Local, StringComparison.OrdinalIgnoreCase) => Local,
        var m when string.Equals(m, Dev, StringComparison.OrdinalIgnoreCase) => Dev,
        var m => throw new InvalidOperationException($"Authentication:Mode={m} inconnu : vide (comptes locaux et fournisseurs) ou Dev.")
    };
}
