using System.Text.Json;
using Wilco.Contrats;

namespace Wilco.Connecteur.Identite;

/// <summary>Result of a provisioning pass done by a connector outside the stack: never a secret.</summary>
/// <param name="Actif">False if the connector's vault has no provisioning token for this datacenter (nothing was read or written).</param>
/// <param name="Rapport">Result of the pass, null if inactive.</param>
/// <param name="Audit">Audit lines, in order (the core writes them to its log).</param>
/// <param name="Departs">People (wilco identifier) who no longer have an identity on this datacenter.</param>
/// <param name="Arrete">True if the provisioning token was removed from the vault (rollback): an older connector never says so.</param>
internal sealed record BilanProvisionnement(bool Actif, ProvisioningReport? Rapport, IReadOnlyList<IdentityAuditEntry> Audit, IReadOnlyList<string> Departs,
    bool Arrete = false)
{
    public static BilanProvisionnement Inactif { get; } = new(false, null, [], []);
}

/// <summary>
///     Provisioning through the tunnel, pure core: core wishes translated into the contract (<see cref="SouhaitIdentite" />) and read back by the
///     connector, result returned in <c>Resultat.Donnees</c> and read back by the core.
/// </summary>
internal static class ProvisionnementDistant
{
    /// <summary>Core wishes in the contract.</summary>
    public static IReadOnlyList<SouhaitIdentite> Souhaits(IEnumerable<ProxmoxIdentityWish> souhaits) =>
        [
            .. souhaits.Select(w => new SouhaitIdentite(w.Kind.ToString(), w.ExternalId, w.Login, w.Profile, w.Active, w.Principal, w.Pool,
                w.Acls is null ? null : [.. w.Acls.Select(a => new SouhaitAcl(a.Path, a.Role))], w.Group))
        ];

    /// <summary>Wishes read back by the connector; null if a nature is unknown or a field empty (order refused, nothing written).</summary>
    public static IReadOnlyList<ProxmoxIdentityWish>? Lire(IReadOnlyList<SouhaitIdentite>? souhaits)
    {
        if (souhaits is null)
            return null;
        var lus = new List<ProxmoxIdentityWish>(souhaits.Count);
        foreach (var s in souhaits)
        {
            if (s is null || !Enum.TryParse<ProxmoxPersonKind>(s.Nature, false, out var nature) || !Enum.IsDefined(nature)
                || string.IsNullOrWhiteSpace(s.IdExterne) || string.IsNullOrWhiteSpace(s.Connexion))
                return null;
            // A pool only comes with a client's account, and a client's account never has a profile.
            if ((nature == ProxmoxPersonKind.Client) != (s.Pool is not null) || (nature == ProxmoxPersonKind.Client && s.Profil is not null))
                return null;
            // ACLs only come with a person (fine-grained scope, or profile on the whole datacenter with a stronger right on a part),
            // each on a path and with a role that the guard accepts.
            if (s.Acl is not null && (nature is ProxmoxPersonKind.Client or ProxmoxPersonKind.Assumed
                                      || s.Acl.Any(a => a is null || !ProxmoxIdentityRules.IsPersonAcl(a.Chemin, a.Role))))
                return null;
            // Set group of a profile (group already created on the cluster): only with a profile, and a group wilco can give.
            if (s.Groupe is not null && (s.Profil is null || !ProxmoxIdentityRules.IsGroupAllowed(s.Groupe)))
                return null;
            lus.Add(new ProxmoxIdentityWish(nature, s.IdExterne, s.Connexion, s.Profil, s.Actif, s.Principal, s.Pool,
                s.Acl is null ? null : [.. s.Acl.Select(a => new ProxmoxAclWish(a.Chemin, a.Role))], s.Groupe));
        }

        return lus;
    }

    /// <summary>Bilan en JSON.</summary>
    public static JsonElement Ecrire(BilanProvisionnement bilan) => JsonSerializer.SerializeToElement(bilan);

    /// <summary>Result read from a result; error if the shape is unexpected.</summary>
    public static BilanProvisionnement LireBilan(JsonElement? donnees) =>
        (donnees is { ValueKind: JsonValueKind.Object } d ? d.Deserialize<BilanProvisionnement>() : null)
        ?? throw new InvalidOperationException("Bilan de provisionnement illisible.");
}

/// <summary>Audit and departures held during a pass in the connector, returned to the core with the result.</summary>
internal sealed class CollecteProvisionnement : IIdentityAudit, IIdentityDepartures
{
    private readonly List<IdentityAuditEntry> _Audit = [];
    private readonly List<string> _Departs = [];

    public IReadOnlyList<IdentityAuditEntry> Audit => _Audit;

    public IReadOnlyList<string> Departs => _Departs;

    public Task RecordAsync(IdentityAuditEntry entry, CancellationToken ct)
    {
        lock (_Audit)
            _Audit.Add(entry);
        return Task.CompletedTask;
    }

    public Task DepartedAsync(string datacenterId, string principal, CancellationToken ct)
    {
        lock (_Departs)
            _Departs.Add(principal);
        return Task.CompletedTask;
    }
}
