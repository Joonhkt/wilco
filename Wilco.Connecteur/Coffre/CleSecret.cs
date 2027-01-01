namespace Wilco.Connecteur.Coffre;

/// <summary>Kind of a zone secret kept by the connector's vault.</summary>
public enum SorteSecret
{
    /// <summary>API token of an access point (Proxmox VE datacenter or PBS server).</summary>
    PointAcces,

    /// <summary>Proxmox token of a person (<c>!wilco</c>, <c>!auto</c>) on a datacenter.</summary>
    Personne,

    /// <summary>Provisioning token of a datacenter (creation of people's Proxmox accounts).</summary>
    Provisionnement,

    /// <summary>Key specific to the core (private key of the internal CA).</summary>
    Coeur,

    /// <summary>
    ///     Link from a wilco person (account identifier) to their Proxmox user on a datacenter, set by provisioning:
    ///     not a secret, but kept by the vault so that a core cannot choose another person's token.
    /// </summary>
    Identite,

    /// <summary>Private SSH maintenance key of the nodes (one for the whole application, PEM).</summary>
    Maintenance,

    /// <summary>Password of the management card (BMC: iDRAC, iLO, Redfish, IPMI) of a node.</summary>
    Carte,

    /// <summary>
    ///     Secret of an integration: private Docker SSH key, URL and secret of a webhook, SMTP / Teams / Odoo secret, reverse proxy, firewall,
    ///     UniFi controller, AI API key.
    /// </summary>
    Integration,

    /// <summary>Mark of the Rust core (never a secret), the same as <see cref="CleSecret.DesIdentitesEffacees" />: read and erased here, never written.</summary>
    IdentitesActives
}

/// <summary>
///     Address of a secret in the vault: its kind, its access point and, for a personal token, the person. Never carries the
///     value of the secret: its text can go into a log.
/// </summary>
public readonly record struct CleSecret
{
    private CleSecret(SorteSecret sorte, string pointAcces, string? personne)
    {
        Sorte = sorte;
        PointAcces = pointAcces;
        Personne = personne;
    }

    public SorteSecret Sorte { get; }

    /// <summary>Identifier of the datacenter or PBS server.</summary>
    public string PointAcces { get; }

    /// <summary>Person (account identifier) of a personal token, otherwise <c>null</c>.</summary>
    public string? Personne { get; }

    /// <summary>API token of a datacenter or PBS server.</summary>
    public static CleSecret DuPointAcces(string pointAcces) => new(SorteSecret.PointAcces, Valide(pointAcces), null);

    /// <summary>Proxmox token of a person on a datacenter (<paramref name="suffixe" />: "wilco" or "auto").</summary>
    public static CleSecret DeLaPersonne(string datacenter, string personne, string suffixe) =>
        new(SorteSecret.Personne, Valide(datacenter), Valide(personne) + "!" + Valide(suffixe));

    /// <summary>End (Unix seconds) noted when a person's token is created: tells whether the kept secret is still that of Proxmox.</summary>
    public static CleSecret DeLaFinDuJeton(string datacenter, string personne, string suffixe) =>
        new(SorteSecret.Personne, Valide(datacenter), Valide(personne) + "!" + Valide(suffixe) + ".fin");

    /// <summary>Account provisioning token of a datacenter.</summary>
    public static CleSecret DuProvisionnement(string datacenter) => new(SorteSecret.Provisionnement, Valide(datacenter), null);

    /// <summary>Key specific to the core, e.g. "ac-interne" (private key of the CA that signs connector certificates).</summary>
    public static CleSecret DuCoeur(string nom) => new(SorteSecret.Coeur, Valide(nom), null);

    /// <summary>Private SSH maintenance key of the nodes.</summary>
    public static CleSecret DeLaCleSsh() => new(SorteSecret.Maintenance, "ssh", null);

    /// <summary>
    ///     Private signing key of the maintenance script (ECDSA P-256, PEM; one per installation). Never
    ///     erased with the SSH key: the nodes keep its public key in their script. Rotation: not planned (a new one = paste the command again).
    /// </summary>
    public static CleSecret DeLaSignature() => new(SorteSecret.Maintenance, "signature", null);

    /// <summary>Password of the management card of a node of a datacenter.</summary>
    public static CleSecret DeLaCarte(string datacenter, string node) => new(SorteSecret.Carte, Valide(datacenter), Valide(node));

    /// <summary>
    ///     Address (never a secret) that the password of a management card was typed for: the connector refuses to send it anywhere else.
    /// </summary>
    public static CleSecret DeLAdresseDeLaCarte(string datacenter, string node) => new(SorteSecret.Carte, Valide(datacenter), Valide(node) + "!adresse");

    /// <summary>
    ///     Secret of an integration: <paramref name="colonne" /> names the table and column (e.g. "Webhooks.Secret"), <paramref name="id" />
    ///     the row.
    /// </summary>
    public static CleSecret DeLIntegration(string colonne, string id) => new(SorteSecret.Integration, Valide(colonne), Valide(id));

    /// <summary>
    ///     Link from a person (account identifier in wilco, lowercase, encoded for the file) to their Proxmox user on a
    ///     datacenter.
    /// </summary>
    public static CleSecret DuLien(string datacenter, string principal) =>
        new(SorteSecret.Identite, Valide(datacenter), Valide(Uri.EscapeDataString(principal.Trim().ToLowerInvariant())));

    /// <summary>
    ///     Addresses (never a secret) that the tokens of the people of a datacenter were made for (<see cref="AdressesJetons" />). Kept with the links:
    ///     "!" cannot be in the name of one.
    /// </summary>
    internal static CleSecret DesAdresses(string datacenter) => new(SorteSecret.Identite, Valide(datacenter), "!adresses");

    /// <summary>Mark (never a secret): the identities of a datacenter were active and were erased with its former address.</summary>
    internal static CleSecret DesIdentitesEffacees(string datacenter) => new(SorteSecret.Identite, Valide(datacenter), "!effacees");

    /// <summary>The same mark, left by the Rust core.</summary>
    internal static CleSecret DesIdentitesEffaceesParLeRust(string datacenter) => new(SorteSecret.IdentitesActives, Valide(datacenter), null);

    /// <summary>Form written to the vault file (and to a log): "kind/point/person".</summary>
    public string Texte => Personne is null ? $"{Sorte}/{PointAcces}" : $"{Sorte}/{PointAcces}/{Personne}";

    public override string ToString() => Texte;

    /// <summary>Address read back from <see cref="Texte" />; <c>null</c> for a text of another shape.</summary>
    internal static CleSecret? DuTexte(string texte)
    {
        var parts = texte.Split('/');
        return parts.Length is 2 or 3 && Enum.TryParse<SorteSecret>(parts[0], out var sorte) && Enum.IsDefined(sorte)
            ? new CleSecret(sorte, parts[1], parts.Length == 3 ? parts[2] : null)
            : null;
    }

    private static string Valide(string valeur) =>
        string.IsNullOrWhiteSpace(valeur) || valeur.Contains('/', StringComparison.Ordinal) || valeur.Any(char.IsControl)
            ? throw new ArgumentException("Identifiant de secret invalide (vide, « / » ou caractère de contrôle).", nameof(valeur))
            : valeur;
}
