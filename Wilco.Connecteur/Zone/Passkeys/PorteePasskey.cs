using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Scope signed by a passkey: what a person allows on a production datacenter, and nothing else. The
///     actions are object + function codes from <c>docs/numeros.md</c> ("1113": reboot a VM); the targets, optional,
///     limit the scope to objects ("qemu/104"); the number counts executions (<see cref="RegistrePortees" />), not calls to
///     Proxmox. The action announced by the operation number must also be that of the write (<see cref="GesteCompatible" />, no. 9).
/// </summary>
/// <param name="Connecteur">Connector that verifies the scope.</param>
/// <param name="Datacenter">Covered datacenter, only one.</param>
/// <param name="Oid">Covered person, only one.</param>
/// <param name="Gestes">Allowed object + function codes (4 digits), or families (object only, 2 digits, <see cref="PermetGeste" />).</param>
/// <param name="Cibles">
///     Allowed objects ("qemu/104", "lxc/201", "nodes/pve1"); empty = the whole datacenter. A node only covers its own paths, never
///     those of its guests.
/// </param>
/// <param name="NombreMax">Maximum number of allowed operations.</param>
/// <param name="Fin">Time (UTC) after which the scope is no longer usable.</param>
/// <param name="Job">Only scheduled job covered, otherwise null.</param>
public sealed record PorteePasskey(
    string Connecteur,
    string Datacenter,
    string Oid,
    IReadOnlyList<string> Gestes,
    IReadOnlyList<string> Cibles,
    int NombreMax,
    DateTimeOffset Fin,
    string? Job)
{
    /// <summary>Largest number of operations a scope can allow.</summary>
    public const int NombreLimite = 100;

    /// <summary>
    ///     Canonical bytes of the scope: fields in a fixed order, each prefixed with its length, sorted lists. Two equal scopes have the
    ///     same bytes; no field can spill over into the next one.
    /// </summary>
    public byte[] Octets()
    {
        using var flux = new MemoryStream();
        void Champ(string? valeur)
        {
            var octets = Encoding.UTF8.GetBytes(valeur ?? "\0");
            Span<byte> longueur = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(longueur, octets.Length);
            flux.Write(longueur);
            flux.Write(octets);
        }

        Champ("wilco-portee-v1");
        Champ(Connecteur);
        Champ(Datacenter);
        Champ(Oid);
        Champ(string.Join(',', Gestes.Order(StringComparer.Ordinal)));
        Champ(string.Join(',', Cibles.Order(StringComparer.Ordinal)));
        Champ(NombreMax.ToString(CultureInfo.InvariantCulture));
        Champ(Fin.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        Champ(Job);
        return flux.ToArray();
    }

    /// <summary>
    ///     Subject signed by an admin passkey for the rotation of the core key: bound to the new key (identifier and public key); never
    ///     an arming scope (connector "wilco-rotation-v1", action "0000").
    /// </summary>
    public static PorteePasskey Rotation(string kid, string clePublique) =>
        new("wilco-rotation-v1", kid, clePublique, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);

    /// <summary>Challenge the passkey signs: SHA-256(d ‖ bytes(P)).</summary>
    public static byte[] Defi(ReadOnlySpan<byte> d, PorteePasskey portee) => SHA256.HashData([.. d, .. portee.Octets()]);

    /// <summary>True if the shape is acceptable: 4-digit actions, number between 1 and the limit, "type/id" targets, critical action targeted.</summary>
    public bool EstBienFormee() =>
        !string.IsNullOrWhiteSpace(Connecteur) && !string.IsNullOrWhiteSpace(Datacenter) && !string.IsNullOrWhiteSpace(Oid)
        && Gestes.Count is > 0 and <= 64 && Gestes.All(g => g.Length is 2 or 4 && g.All(char.IsAsciiDigit))
        && Cibles.Count <= NombreLimite && Cibles.All(EstCible)
        && NombreMax is > 0 and <= NombreLimite
        // Critical action (deleting a VM or a container, removing a node): never on the whole datacenter, its target is named.
        && (Cibles.Count > 0 || !Gestes.Any(GesteCritique));

    /// <summary>
    ///     True if the scope allows the action: its exact code, or its family (two-digit object, "11" = any function on a VM, API
    ///     token signed when it is created) except a critical action, which is never covered by a family.
    /// </summary>
    public bool PermetGeste(string geste) =>
        Gestes.Contains(geste, StringComparer.Ordinal)
        || (geste.Length == 4 && !GesteCritique(geste) && Gestes.Contains(geste[..2], StringComparer.Ordinal));

    /// <summary>Critical actions: deleting a VM (1173) or a container (1273), removing a node from the cluster (2373).</summary>
    public static bool GesteCritique(string geste) => geste is "1173" or "1273" or "2373";

    /// <summary>Action of an order: object + function code of its operation number; null without a readable number (never covered).</summary>
    public static string? GesteDe(Ordre ordre) =>
        OperationNumber.TryParse(ordre.Emetteur.NumeroOperation, out var numero) ? numero.Code.ToString() : null;

    /// <summary>
    ///     True if the scope covers the order, without counting: same connector, person, datacenter, job, allowed action, allowed target, before
    ///     the end.
    /// </summary>
    public bool Couvre(Ordre ordre, ProxmoxWrite? ecriture, DateTimeOffset maintenant)
    {
        if (maintenant >= Fin || !string.Equals(Connecteur, ordre.Connecteur, StringComparison.Ordinal)
            || !string.Equals(Oid, ordre.Emetteur.Oid, StringComparison.Ordinal)
            || !string.Equals(Datacenter, ordre.Datacenter, StringComparison.Ordinal)
            || (Job is not null && !string.Equals(Job, ordre.Emetteur.Job, StringComparison.Ordinal))
            || GesteDe(ordre) is not { } geste || !PermetGeste(geste)
            || (ecriture is not null && !GesteCompatible(geste, ecriture)))
            return false;
        if (Cibles.Count == 0)
            return true;
        // Scope of a free-form command (target "commande/…" and its VM): it only covers that command (CouvreCommande), never a write.
        if (ecriture is null || !ProxmoxPaths.IsSafePath(ecriture.Path) || Cibles.Any(c => c.StartsWith(PrefixeCommande, StringComparison.Ordinal)))
            return false;

        var segments = Segments(ecriture.Path);
        return Cibles.Any(cible =>
        {
            var (type, id) = (cible.Split('/')[0], cible.Split('/')[1]);
            for (var i = 0; i + 1 < segments.Count; i++)
                if (segments[i] == type && segments[i + 1] == id)
                    // A node does not cover its guests: "nodes/pve1" refuses "nodes/pve1/qemu/104/…".
                    return type != "nodes" || i + 2 >= segments.Count || segments[i + 2] is not ("qemu" or "lxc");
            return false;
        });
    }

    /// <summary>
    ///     True if the write can belong to the announced action (no. 9: the action comes from the number written by the core, the write bounds it). The
    ///     recognized writes only pass under their action: deleting a guest (function 73, or moving 20), removing a node from the cluster
    ///     (2373); powering a VM or a container (functions 11 to 17) only writes its exact <c>status/&lt;verbe&gt;</c>.
    /// </summary>
    public static bool GesteCompatible(string geste, ProxmoxWrite ecriture)
    {
        if (geste.Length != 4 || !ProxmoxPaths.IsSafePath(ecriture.Path))
            return false;
        var (objet, fonction) = (geste[..2], geste[2..]);
        var segments = Segments(ecriture.Path);
        var invite = segments.Count >= 4 && segments[0] == "nodes" && segments[2] is "qemu" or "lxc";
        if (ecriture.Method == HttpMethod.Delete && invite && segments.Count == 4)
            return fonction is "73" or "20";
        if (ecriture.Method == HttpMethod.Delete && segments is ["cluster", "config", "nodes", _])
            return geste == "2373";
        if (objet is "11" or "12" && _Alimentation.TryGetValue(fonction, out var verbe))
            return ecriture.Method == HttpMethod.Post && invite && segments.Count == 6 && segments[4] == "status" && segments[5] == verbe;
        return true;
    }

    /// <summary>
    ///     Guest named by the path ("qemu/104", "lxc/201") under <c>nodes/&lt;nœud&gt;/</c>, otherwise null: the object of an execution
    ///     (<see cref="RegistrePortees" />).
    /// </summary>
    public static string? InviteDe(ProxmoxWrite? ecriture) =>
        ecriture is not null && ProxmoxPaths.IsSafePath(ecriture.Path) && Segments(ecriture.Path) is ["nodes", _, "qemu" or "lxc", _, ..] s
            ? $"{s[2]}/{s[3]}"
            : null;

    private static readonly Dictionary<string, string> _Alimentation = new(StringComparer.Ordinal)
    {
        ["11"] = "start", ["12"] = "shutdown", ["13"] = "reboot", ["14"] = "stop", ["15"] = "reset", ["16"] = "suspend", ["17"] = "resume"
    };

    private static List<string> Segments(string chemin) =>
        [.. chemin.Split('?', 2)[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)];

    /// <summary>
    ///     True if the scope covers the free-form command with fingerprint <paramref name="empreinte" />: same checks as <see cref="Couvre" />, and
    ///     the target <c>commande/&lt;empreinte&gt;</c> and the targeted guest (<paramref name="invite" />, "qemu/104") among its own: the exact
    ///     command and its VM are part of what the passkey signed (one VM per command); without a readable guest, refused.
    /// </summary>
    public bool CouvreCommande(Ordre ordre, string empreinte, string? invite, DateTimeOffset maintenant) =>
        invite is not null && Cibles.Contains(PrefixeCommande + empreinte, StringComparer.Ordinal) && Cibles.Contains(invite, StringComparer.Ordinal)
        && (this with { Cibles = [] }).Couvre(ordre, null, maintenant);

    /// <summary>Target of a free-form command: "commande/" followed by the SHA-256 fingerprint (64 lowercase hexadecimal characters).</summary>
    public const string PrefixeCommande = GuestCommandRules.FingerprintTargetPrefix;

    private static bool EstCible(string cible)
    {
        if (cible.StartsWith(PrefixeCommande, StringComparison.Ordinal))
            return cible.Length == PrefixeCommande.Length + 64 && cible[PrefixeCommande.Length..].All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
        var parties = cible.Split('/');
        return parties.Length == 2 && parties[0] is "qemu" or "lxc" or "nodes" or "storage" && parties[1].Length is > 0 and <= 64
               && parties[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }
}
