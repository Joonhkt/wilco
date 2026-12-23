using System.Security.Cryptography;

namespace Wilco.Contrats.Tests;

/// <summary>Manually set clock.</summary>
internal sealed class HorlogeManuelle(DateTimeOffset depart) : TimeProvider
{
    public DateTimeOffset Maintenant { get; set; } = depart;

    public override DateTimeOffset GetUtcNow() => Maintenant;

    public void Avancer(TimeSpan duree) => Maintenant += duree;
}

/// <summary>Factory of orders and keys for the tests.</summary>
internal static class Fabrique
{
    internal static readonly DateTimeOffset T0 = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    internal const string Connecteur = "cn-prod-1";

    internal static ECDsa NouvelleCle() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    internal static Ordre Ordre(DateTimeOffset emis, TimeSpan? duree = null, string connecteur = Connecteur, int v = VersionsContrat.Courante,
        CorpsOrdre? corps = null) =>
        new(
            v,
            NumeroOrdre.Nouveau(),
            emis,
            emis + (duree ?? TimeSpan.FromSeconds(60)),
            connecteur,
            "dc-prod",
            new Emetteur("oid-1", "jules@example.com", NatureEmetteur.Personne, null, "VM-CFG-01"),
            "portee-1",
            corps ?? new Ecriture(CibleEcriture.Pve, "POST", "/nodes/pve1/qemu/100/status/start", [new ChampFormulaire("timeout", "30")], null));
}
