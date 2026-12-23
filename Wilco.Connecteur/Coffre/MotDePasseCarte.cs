namespace Wilco.Connecteur.Coffre;

/// <summary>
///     Password of a management card, as seen by the order: a reference to the connector's vault, which reads it itself,
///     or, for a test before saving ("Test"), the value just entered by the administrator, never stored. Never carries
///     a secret kept in the database; its text never shows a value.
/// </summary>
public sealed class MotDePasseCarte
{
    private readonly string? _Saisi;

    private MotDePasseCarte(CleSecret? cle, string? saisi)
    {
        Cle = cle;
        _Saisi = saisi;
    }

    /// <summary>Reference to the vault (saved card), otherwise <c>null</c> (entered value).</summary>
    public CleSecret? Cle { get; }

    /// <summary>Password of the saved card, read from the vault by the connector.</summary>
    public static MotDePasseCarte AuCoffre(CleSecret cle) => new(cle, null);

    /// <summary>Password entered for a test, never stored.</summary>
    public static MotDePasseCarte Saisi(string valeur) => new(null, valeur);

    /// <summary>
    ///     Password read again by the connector outside the stack from a file of its VM, at each action: never received from the
    ///     core, never stored.
    /// </summary>
    public static MotDePasseCarte LuSurLaVm(string valeur) => new(null, valeur);

    /// <summary>Value in clear (in the connector's memory only); <c>null</c>: absent or empty in the vault (or no vault).</summary>
    public string? Resoudre(ICoffreSecrets? coffre) => (Cle is { } cle ? coffre?.Lire(cle) : _Saisi) is { Length: > 0 } valeur ? valeur : null;

    public override string ToString() => Cle is { } cle ? $"coffre:{cle}" : "saisi:***";
}
