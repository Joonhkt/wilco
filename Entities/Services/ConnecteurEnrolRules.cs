namespace Entities.Services;

/// <summary>Tracking of the "Add a production" wizard: when the enrollment polling stops and its action buttons disappear.</summary>
public static class ConnecteurEnrolRules
{
    /// <summary>True for a linked enrollment (production serves).</summary>
    public static bool Lie(string? etat) => etat == "Lie";

    /// <summary>True for an expired, cancelled or revoked token: nothing left to sign or validate, the polling stops.</summary>
    public static bool Fini(string? etat) => etat is "Annule" or "Revoque";

    /// <summary>True for the enrollment <paramref name="cree" /> under its number, which ends with the mark of its key once linked.</summary>
    public static bool EstCelui(string? cree, string id) =>
        cree is not null && (id == cree || id.StartsWith(cree + "-", StringComparison.Ordinal));
}
