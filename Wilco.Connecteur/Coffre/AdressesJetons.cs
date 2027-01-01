namespace Wilco.Connecteur.Coffre;

/// <summary>
///     Ties the tokens of the people of a datacenter (theirs, their links, the creation token) to the addresses they were made for, noted in the
///     vault. They stay as long as no address is gained (one lost or moved changes nothing); otherwise they are erased before anything leaves for
///     the new one. The token of the datacenter itself is not concerned: it is typed again with the address.
/// </summary>
internal static class AdressesJetons
{
    private static readonly Lock _Verrou = new();

    /// <summary>
    ///     Datacenter opened at <paramref name="adresses" />, as the record <paramref name="version" /> gives them. Without a note yet, they are taken for
    ///     those of the tokens; a record older than the note changes nothing (<see cref="Permises" /> then refuses its addresses).
    /// </summary>
    /// <returns>True if tokens were erased.</returns>
    public static bool Lier(ICoffreSecrets coffre, string datacenter, IReadOnlyList<string> adresses, long version, bool marquer)
    {
        lock (_Verrou)
            return !(Lire(coffre, datacenter)?.Version > version) && Changer(coffre, datacenter, adresses, adresses, version, marquer);
    }

    /// <summary>
    ///     Record of a datacenter saved: <paramref name="avant" /> stands for the note when there is none. <paramref name="marquer" />: if the identities
    ///     were active, a mark stays (<see cref="CleSecret.DesIdentitesEffacees" />), they are missing and not off.
    /// </summary>
    /// <returns>True if tokens were erased.</returns>
    public static bool Changer(ICoffreSecrets coffre, string datacenter, IReadOnlyList<string> avant, IReadOnlyList<string> apres, long version, bool marquer)
    {
        var texte = string.Join(' ', [version.ToString(System.Globalization.CultureInfo.InvariantCulture), .. apres.Select(Normaliser)]);
        lock (_Verrou)
        {
            if (coffre.Lire(CleSecret.DesAdresses(datacenter)) == texte)
                return false;
            var efface = false;
            if (!Contenues(apres, Lire(coffre, datacenter)?.Adresses ?? avant))
            {
                var creation = CleSecret.DuProvisionnement(datacenter);
                if (marquer && coffre.Lire(creation) is { Length: > 0 })
                    coffre.Ecrire(CleSecret.DesIdentitesEffacees(datacenter), "1");
                foreach (var cle in coffre.DuPoint(datacenter).Where(EstDesPersonnes).Append(creation))
                    efface |= coffre.Effacer(cle);
            }

            coffre.Ecrire(CleSecret.DesAdresses(datacenter), texte);
            return efface;
        }
    }

    /// <summary>True if the tokens of the people may leave for all these addresses (no note yet: nothing says otherwise).</summary>
    public static bool Permises(ICoffreSecrets coffre, string datacenter, IReadOnlyList<string> adresses) =>
        Lire(coffre, datacenter) is not { } note || Contenues(adresses, note.Adresses);

    /// <summary>
    ///     Stores what was made or checked at <paramref name="adresses" />; false (nothing written) if it could now leave for another one. A creation token
    ///     takes the mark of the erased identities away.
    /// </summary>
    public static bool Ranger(ICoffreSecrets coffre, CleSecret cle, string valeur, IReadOnlyList<string> adresses)
    {
        lock (_Verrou)
        {
            if (Lire(coffre, cle.PointAcces) is { } note && !Contenues(note.Adresses, adresses))
                return false;
            coffre.Ecrire(cle, valeur);
            if (cle.Sorte == SorteSecret.Provisionnement)
                OublierIdentites(coffre, cle.PointAcces);
            return true;
        }
    }

    /// <summary>Identities active on this datacenter: creation token in the vault, or erased with a former address (writes then refused, never sent
    /// with the shared token).</summary>
    public static bool IdentitesActives(ICoffreSecrets coffre, string datacenter) =>
        coffre.Lire(CleSecret.DuProvisionnement(datacenter)) is { Length: > 0 } || IdentitesEffacees(coffre, datacenter);

    /// <summary>Identities erased with a former address, until a new creation token or their stop.</summary>
    public static bool IdentitesEffacees(ICoffreSecrets coffre, string datacenter) =>
        coffre.Lire(CleSecret.DesIdentitesEffacees(datacenter)) is { Length: > 0 } || coffre.Lire(CleSecret.DesIdentitesEffaceesParLeRust(datacenter)) is { Length: > 0 };

    /// <summary>They are active again, or stopped for good.</summary>
    public static void OublierIdentites(ICoffreSecrets coffre, string datacenter)
    {
        coffre.Effacer(CleSecret.DesIdentitesEffacees(datacenter));
        coffre.Effacer(CleSecret.DesIdentitesEffaceesParLeRust(datacenter));
    }

    /// <summary>True if every one of <paramref name="adresses" /> is among <paramref name="connues" />.</summary>
    public static bool Contenues(IReadOnlyList<string> adresses, IReadOnlyList<string> connues) =>
        adresses.All(a => connues.Any(c => string.Equals(Normaliser(a), Normaliser(c), StringComparison.OrdinalIgnoreCase)));

    private static bool EstDesPersonnes(CleSecret cle) =>
        cle.Sorte == SorteSecret.Personne
        || (cle.Sorte == SorteSecret.Identite && cle != CleSecret.DesAdresses(cle.PointAcces) && cle != CleSecret.DesIdentitesEffacees(cle.PointAcces));

    private static (long Version, IReadOnlyList<string> Adresses)? Lire(ICoffreSecrets coffre, string datacenter) =>
        coffre.Lire(CleSecret.DesAdresses(datacenter))?.Split(' ') is [var version, _, ..] parties
        && long.TryParse(version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var numero)
            ? (numero, parties[1..])
            : null;

    private static string Normaliser(string adresse) => adresse.Trim().TrimEnd('/');
}

/// <summary>Vault as a pass over the accounts of a datacenter sees it: what it creates was made at <paramref name="adresses" />, and is only kept for them.</summary>
internal sealed class CoffreLie(ICoffreSecrets coffre, IReadOnlyList<string> adresses) : ICoffreSecrets
{
    public string? Lire(CleSecret cle) => coffre.Lire(cle);

    public void Ecrire(CleSecret cle, string valeur)
    {
        if (!AdressesJetons.Ranger(coffre, cle, valeur, adresses))
            throw new InvalidOperationException("Adresse du datacenter changée pendant le passage.");
    }

    public bool Effacer(CleSecret cle) => coffre.Effacer(cle);

    public IReadOnlyList<CleSecret> DuPoint(string pointAcces) => coffre.DuPoint(pointAcces);

    public IReadOnlyList<CleSecret> OfIntegration(string column) => coffre.OfIntegration(column);
}
