namespace Wilco.Connecteur.Coffre;

/// <summary>
///     Password of a management card, as seen by the order: a reference to the connector's vault, which reads it itself,
///     or, for a test before saving ("Test"), the value just entered by the administrator, never stored. Never carries
///     a secret kept in the database; its text never shows a value.
/// </summary>
public sealed class MotDePasseCarte
{
    private readonly string? _Saisi;
    private readonly (CleSecret Cle, string Valeur)? _Adresse;

    private MotDePasseCarte(CleSecret? cle, string? saisi, (CleSecret Cle, string Valeur)? adresse = null)
    {
        Cle = cle;
        _Saisi = saisi;
        _Adresse = adresse;
    }

    /// <summary>Reference to the vault (saved card), otherwise <c>null</c> (entered value).</summary>
    public CleSecret? Cle { get; }

    /// <summary>Password of the saved card, read from the vault by the connector.</summary>
    public static MotDePasseCarte AuCoffre(CleSecret cle) => new(cle, null);

    /// <summary>Password of the saved card, only for the address it was typed for: changed meanwhile, nothing is sent to the previous one.</summary>
    public static MotDePasseCarte AuCoffre(string datacenter, string node, string adresse) =>
        new(CleSecret.DeLaCarte(datacenter, node), null, (CleSecret.DeLAdresseDeLaCarte(datacenter, node), adresse));

    /// <summary>Password entered for a test, never stored.</summary>
    public static MotDePasseCarte Saisi(string valeur) => new(null, valeur);

    /// <summary>
    ///     Password read again by the connector outside the stack from a file of its VM, at each action: never received from the
    ///     core, never stored.
    /// </summary>
    public static MotDePasseCarte LuSurLaVm(string valeur) => new(null, valeur);

    /// <summary>
    ///     Value in clear (in the connector's memory only); <c>null</c>: absent or empty in the vault (or no vault), or typed for another
    ///     address (a password kept before this check has none).
    /// </summary>
    public string? Resoudre(ICoffreSecrets? coffre)
    {
        var valeur = Cle is { } cle ? coffre?.Lire(cle) : _Saisi;
        // Address read after the password: a save writes them in the opposite order, a mix of the two is always refused.
        if (_Adresse is { } prevue && coffre?.Lire(prevue.Cle) is { Length: > 0 } notee && !string.Equals(notee, prevue.Valeur, StringComparison.Ordinal))
            return null;
        return string.IsNullOrEmpty(valeur) ? null : valeur;
    }

    public override string ToString() => Cle is { } cle ? $"coffre:{cle}" : "saisi:***";
}
