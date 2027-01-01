using System.Globalization;
using System.Text;
using Entities.Services;
using Entities.Validation;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Closed catalog of the actions inside a VM (step 2), pure core. The core never sends a command
///     line, only an action name and named arguments; the connector translates them from ITS catalog (per system, separate
///     arguments, without shell) into a write to the QEMU agent or the monitor. <c>agent/exec</c>, <c>agent/file-write</c> and <c>monitor</c>
///     never go as a generic write (<see cref="ReserveAuCatalogue" />).
/// </summary>
public static partial class CatalogueVm
{
    /// <summary>Path of a file in the VM: 1,024 characters at most.</summary>
    public const int MaxChemin = 1024;

    /// <summary>Content of a file written by the agent: the Proxmox limit (60 KiB), in characters.</summary>
    public const int MaxContenu = BackupFileRules.AgentWriteLimit;

    /// <summary>Balloon target: 16 TiB in MiB at most.</summary>
    public const long MaxBallonMo = 16L * 1024 * 1024;

    // End of the paths reserved to the catalog: never as a generic write, whatever the guest.
    private static readonly string[] _Reserves = ["agent/exec", "agent/file-write", "monitor"];

    /// <summary>True if the write targets a path reserved to the catalog (execution, file write, QEMU monitor).</summary>
    public static bool ReserveAuCatalogue(string? chemin)
    {
        if (chemin is null)
            return false;
        var segments = chemin.Split('?', 2)[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        return _Reserves.Any(r =>
        {
            var fin = r.Split('/');
            return segments.Length >= fin.Length && segments.AsSpan(segments.Length - fin.Length).ToArray().SequenceEqual(fin, StringComparer.OrdinalIgnoreCase);
        });
    }

    /// <summary>True if the name is an in-VM action of the catalog.</summary>
    public static bool EstGesteVm(Geste geste) => GestesVm.Tous.Contains(geste.Nom);

    /// <summary>Node and VM number of a catalog action, null if absent or invalid.</summary>
    public static (string Noeud, int VmId)? Cible(Geste geste)
    {
        if (Argument(geste, GestesVm.Noeud) is not { } noeud || ProxmoxValidator.NodeName(noeud) is not null)
            return null;
        return int.TryParse(Argument(geste, GestesVm.VmId), NumberStyles.None, CultureInfo.InvariantCulture, out var vmid) && vmid is >= 100 and <= 999_999_999
            ? (noeud, vmid)
            : null;
    }

    /// <summary>System from the <c>ostype</c> of the configuration read by the connector (never from the request): Windows if it starts with
    /// "w".</summary>
    public static bool EstWindows(string? ostype) => ostype is { Length: > 0 } && ostype[0] == 'w';

    /// <summary>
    ///     Write of a catalog action: null if it is unknown, if its arguments are not exactly the expected ones, or out of bounds
    ///     (<see cref="CodesVeto.HorsCatalogue" /> refusal). <paramref name="windows" /> comes from the configuration read by the connector.
    /// </summary>
    /// <remarks>
    ///     Restore: <paramref name="creeeLe" />, "meta: ctime" of the original VM read again by the connector; a backup made before it
    ///     (minus <paramref name="marge" />) is that of an earlier VM with the same number, refused; unknown date: refusal.
    /// </remarks>
    public static ProxmoxWrite? Ecriture(Geste geste, bool windows, IReadOnlyDictionary<string, ServiceVm> services, DateTimeOffset? creeeLe = null,
        TimeSpan marge = default)
    {
        if (!GestesVm.Arguments.TryGetValue(geste.Nom, out var attendus) || geste.Arguments is not { } arguments
            || arguments.Count != attendus.Length
            || !arguments.Select(a => a.Nom).Order(StringComparer.Ordinal).SequenceEqual(attendus.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            || Cible(geste) is not { } cible)
            return null;

        var (noeud, vmid) = cible;
        var chemin = string.Create(CultureInfo.InvariantCulture, $"nodes/{noeud}/qemu/{vmid}");
        switch (geste.Nom)
        {
            case GestesVm.Demarrer:
                return new ProxmoxWrite(HttpMethod.Post, chemin + "/status/start", []);
            case GestesVm.Arreter:
                return new ProxmoxWrite(HttpMethod.Post, chemin + "/status/shutdown", []);
            case GestesVm.Redemarrer:
                return new ProxmoxWrite(HttpMethod.Post, chemin + "/status/reboot", []);
            case GestesVm.RedemarrerService:
                if (Commande(Argument(geste, GestesVm.Service), windows, services) is not { } argv)
                    return null;
                return new ProxmoxWrite(HttpMethod.Post, chemin + "/agent/exec", argv.Select(a => new KeyValuePair<string, string?>("command", a)).ToList());
            case GestesVm.Restaurer:
                return creeeLe is { } nee && DateDeSauvegarde(Argument(geste, GestesVm.Archive)) is { } faite
                                          && faite.Moment >= nee - marge - (faite.HeureLocale ? FuseauMax : TimeSpan.Zero)
                    ? Restauration(geste, noeud)
                    : null;
            case GestesVm.EcrireFichier:
                var fichier = Argument(geste, GestesVm.Fichier)!;
                var contenu = Argument(geste, GestesVm.Contenu)!;
                var encode = Argument(geste, GestesVm.Encode);
                if (fichier.Length is 0 or > MaxChemin || fichier.Any(char.IsControl) || contenu.Length > MaxContenu || contenu.Contains('\0', StringComparison.Ordinal)
                    || encode is not ("0" or "1"))
                    return null;
                return new ProxmoxWrite(HttpMethod.Post, chemin + "/agent/file-write",
                    [new("file", fichier), new("content", contenu), new("encode", encode)]);
            case GestesVm.LireFichier:
                // Reading of a file in the VM (no. 13): never a free read, always this action under arming; the path in the query.
                var lu = Argument(geste, GestesVm.Fichier)!;
                if (lu.Length is 0 or > MaxChemin || lu.Any(char.IsControl))
                    return null;
                return new ProxmoxWrite(HttpMethod.Get, chemin + "/agent/file-read?file=" + Uri.EscapeDataString(lu), []);
            case GestesVm.Ballon:
                if (!long.TryParse(Argument(geste, GestesVm.Mo), NumberStyles.None, CultureInfo.InvariantCulture, out var mo) || mo is < 1 or > MaxBallonMo)
                    return null;
                return new ProxmoxWrite(HttpMethod.Post, chemin + "/monitor",
                    [new("command", string.Create(CultureInfo.InvariantCulture, $"balloon {mo}"))]);
            default:
                return null;
        }
    }

    /// <summary>
    ///     Write of a restore (null: outside the catalog). The backup is that of the original VM (the number of the volume is read here, never
    ///     taken on trust); in place, the targeted number is the original and <c>force</c> is sent; as a copy, the number is another one, <c>force</c>
    ///     is never sent (Proxmox then refuses to overwrite an existing VM), the name and pool of the copy are bounded, and it does not
    ///     start with its node (it has the addresses of the original).
    /// </summary>
    private static ProxmoxWrite? Restauration(Geste geste, string noeud)
    {
        var archive = Argument(geste, GestesVm.Archive)!;
        var origine = Argument(geste, GestesVm.Origine)!;
        var force = Argument(geste, GestesVm.Force);
        var nom = Argument(geste, GestesVm.Nom)!;
        var pool = Argument(geste, GestesVm.Pool)!;
        var demarrer = Argument(geste, GestesVm.DemarrerApres);
        if (VmDeSauvegarde(archive) is not { } source || !int.TryParse(origine, NumberStyles.None, CultureInfo.InvariantCulture, out var idOrigine)
            || source != idOrigine || force is not ("0" or "1") || demarrer is not ("0" or "1"))
            return null;
        var vmid = Argument(geste, GestesVm.VmId)!;
        var surPlace = force == "1";
        if (surPlace != (vmid == origine) || (surPlace && (nom.Length > 0 || pool.Length > 0 || demarrer == "1")))
            return null;
        if (!surPlace && (!NomVm().IsMatch(nom) || !PoolVm().IsMatch(pool)))
            return null;
        var form = new List<KeyValuePair<string, string?>> { new("vmid", vmid), new("archive", archive) };
        if (surPlace)
            form.Add(new("force", "1"));
        else
        {
            form.Add(new("name", nom));
            form.Add(new("pool", pool));
            form.Add(new("onboot", "0"));
            if (demarrer == "1")
                form.Add(new("start", "1"));
        }

        return new ProxmoxWrite(HttpMethod.Post, $"nodes/{noeud}/qemu", form);
    }

    // A vzdump name carries the node's local time, of a time zone unknown here: the comparison tolerates the maximum offset (UTC+14).
    private static readonly TimeSpan FuseauMax = TimeSpan.FromHours(14);

    /// <summary>"meta: ctime" of a configuration ("creation-qemu=9.0.2,ctime=1730000000"); null without a readable date.</summary>
    public static DateTimeOffset? CreationDeMeta(string? meta) =>
        meta?.Split(',').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == "ctime") is [_, var valeur]
        && long.TryParse(valeur, NumberStyles.None, CultureInfo.InvariantCulture, out var secondes) && secondes is > 0 and < 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(secondes)
            : null;

    /// <summary>Date of a backup read from its name: PBS in UTC, vzdump in the node's local time (<c>HeureLocale</c>); null otherwise.</summary>
    public static (DateTimeOffset Moment, bool HeureLocale)? DateDeSauvegarde(string? volume)
    {
        if (volume is null || volume.Length > 256)
            return null;
        if (Pbs().Match(volume) is { Success: true } pbs)
            return DateTimeOffset.TryParseExact(pbs.Groups[2].Value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? (t, false) : null;
        if (Vzdump().Match(volume) is { Success: true } vz)
            return DateTimeOffset.TryParseExact(vz.Groups[2].Value, "yyyy_MM_dd-HH_mm_ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? (t, true) : null;
        return null;
    }

    /// <summary>VM number of a vzdump or PBS backup (<c>stockage:backup/vzdump-qemu-101-…</c>, <c>stockage:backup/vm/101/…</c>), null
    /// otherwise.</summary>
    public static int? VmDeSauvegarde(string? volume)
    {
        if (volume is null || volume.Length > 256)
            return null;
        var m = Vzdump().Match(volume);
        if (!m.Success)
            m = Pbs().Match(volume);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,31}:backup/vzdump-qemu-([0-9]{3,9})-([0-9]{4}_[0-9]{2}_[0-9]{2}-[0-9]{2}_[0-9]{2}_[0-9]{2})\.vma(\.(zst|gz|lzo))?\z")]
    private static partial System.Text.RegularExpressions.Regex Vzdump();

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,31}:backup/vm/([0-9]{3,9})/([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z)\z")]
    private static partial System.Text.RegularExpressions.Regex Pbs();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\\z")]
    private static partial System.Text.RegularExpressions.Regex NomVm();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\\z")]
    private static partial System.Text.RegularExpressions.Regex PoolVm();

    /// <summary>
    ///     Arguments (program then parameters, each separately) of the restart of a catalog service; null for an unknown key. The names
    ///     come from the connector setting (<see cref="ServicesVm.Lire" />), never from the request.
    /// </summary>
    public static IReadOnlyList<string>? Commande(string? service, bool windows, IReadOnlyDictionary<string, ServiceVm> services) =>
        service is not null && services.TryGetValue(service, out var nom)
            ? windows
                // Fixed line (setting name, without space or quote): Restart-Service has no equivalent as a single executable.
                ? ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", $"Restart-Service -Name '{nom.Windows}'"]
                : ["systemctl", "restart", nom.Linux]
            : null;

    /// <summary>Arguments of a service restart.</summary>
    public static IReadOnlyList<ChampFormulaire> RedemarrerService(string noeud, int vmid, string service) =>
        [.. Cible(noeud, vmid), new(GestesVm.Service, service)];

    /// <summary>Arguments of a file write by the agent (file restore).</summary>
    public static IReadOnlyList<ChampFormulaire> EcrireFichier(string noeud, int vmid, string fichier, string contenu, bool encode) =>
        [.. Cible(noeud, vmid), new(GestesVm.Fichier, fichier), new(GestesVm.Contenu, contenu), new(GestesVm.Encode, encode ? "1" : "0")];

    /// <summary>Arguments of a file read by the agent (file restore: file already present, reading back).</summary>
    public static IReadOnlyList<ChampFormulaire> LireFichier(string noeud, int vmid, string fichier) =>
        [.. Cible(noeud, vmid), new(GestesVm.Fichier, fichier)];

    /// <summary>Arguments of a balloon forced right away.</summary>
    public static IReadOnlyList<ChampFormulaire> Ballon(string noeud, int vmid, long mo) =>
        [.. Cible(noeud, vmid), new(GestesVm.Mo, mo.ToString(CultureInfo.InvariantCulture))];

    /// <summary>
    ///     Fingerprint of a free-form command (lowercase hexadecimal SHA-256 of the UTF-8 text): the passkey-signed scope carries it as target
    ///     <c>commande/&lt;empreinte&gt;</c>, the connector recomputes it from the command received.
    /// </summary>
    public static string EmpreinteCommande(string commande) => GuestCommandRules.Fingerprint(commande);

    /// <summary>Free-form command carried by the "guest-run" argument (base 64 of the last field), null if it is unreadable.</summary>
    public static string? CommandeLibre(string? argument)
    {
        if (!GuestCommandRules.IsArgument(argument))
            return null;
        try
        {
            var texte = argument!;
            return Encoding.UTF8.GetString(Convert.FromBase64String(texte[(texte.LastIndexOf(':') + 1)..]));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Request of the agent that runs a command, after the guest in a path.</summary>
    internal const string CheminAgentExec = "agent/exec";

    /// <summary>
    ///     Request of the order that cleans a VM before it becomes a template (<see cref="ReadyTemplateRules.CleanCommand" />, this exact text, under the
    ///     action that makes a template), as the agent of the VM gets it; null for any other order. Without any input: it is judged like a write, not like a
    ///     free-form command.
    /// </summary>
    public static ProxmoxWrite? Nettoyage(Ordre ordre) =>
        ordre.Corps is CommandeNoeud { Arguments: [var argument] } commande && Catalogue.Commande(commande) == NodeSshCommand.GuestRun
        && Passkeys.PorteePasskey.GesteDe(ordre) == ModelePret && CommandeLibre(argument) == ReadyTemplateRules.CleanCommand
        && GuestCommandRules.GuestOf(argument) is { } vm && vm.StartsWith("qemu/", StringComparison.Ordinal)
            ? new ProxmoxWrite(HttpMethod.Post, $"nodes/{commande.Noeud}/{vm}/{CheminAgentExec}", null)
            : null;

    /// <summary>"Ready template".</summary>
    private const string ModelePret = "1471";

    /// <summary>
    ///     True if the command is the fixed reading of "Last errors" (<see cref="GuestErrorsRules" />, a catalog action with no input):
    ///     it does not require the signature of a free-form command.
    /// </summary>
    public static bool EstLectureErreurs(string commande) =>
        ((bool[])[false, true]).Any(windows => Enumerable.Range(GuestErrorsRules.MinLines, GuestErrorsRules.MaxLines - GuestErrorsRules.MinLines + 1)
            .Any(lignes => string.Equals(GuestErrorsRules.Command(windows, lignes), commande, StringComparison.Ordinal)));

    /// <summary>
    ///     True if the command is exactly one of the fixed commands of "Free host RAM" (<see cref="RamReclaimRules.IsFixedCommand" />:
    ///     dropping the level 1 to 3 cache followed by reading /proc/meminfo): a catalog action with no input, without a free-form command signature.
    /// </summary>
    public static bool EstCommandeRam(string commande) => RamReclaimRules.IsFixedCommand(commande);

    public static string? Argument(Geste geste, string nom) => geste.Arguments?.FirstOrDefault(a => a.Nom == nom)?.Valeur;

    private static IEnumerable<ChampFormulaire> Cible(string noeud, int vmid) =>
        [new(GestesVm.Noeud, noeud), new(GestesVm.VmId, vmid.ToString(CultureInfo.InvariantCulture))];
}

/// <summary>Actions inside a VM in the connector catalog and their named arguments (exactly those).</summary>
public static class GestesVm
{
    /// <summary>Restart a known service (<see cref="ServicesVm" />): <c>systemctl restart</c> or <c>Restart-Service</c>.</summary>
    public const string RedemarrerService = "vm.redemarrer-service";

    /// <summary>Write a file through the agent (file restore from a backup).</summary>
    public const string EcrireFichier = "vm.ecrire-fichier";

    /// <summary>Read a file through the agent (<c>agent/file-read</c>, file restore from a backup), under arming.</summary>
    public const string LireFichier = "vm.lire-fichier";

    /// <summary>Force the balloon right away (<c>balloon</c> command of the QEMU monitor).</summary>
    public const string Ballon = "vm.ballon";

    /// <summary>Start the VM (<c>status/start</c>): client portal action.</summary>
    public const string Demarrer = "vm.demarrer";

    /// <summary>Shut the VM down cleanly (<c>status/shutdown</c>, never the forced stop): client portal action.</summary>
    public const string Arreter = "vm.arreter";

    /// <summary>Reboot the VM (<c>status/reboot</c>): client portal action.</summary>
    public const string Redemarrer = "vm.redemarrer";

    /// <summary>
    ///     Restore a backup of the VM (<c>POST qemu</c> with <c>archive</c>), client portal action: as a copy alongside (new number, never
    ///     <c>force</c>, placed in the client's pool) or in place (same number, <c>force</c>, VM stopped by the core first). The backup must be
    ///     that of the original VM (<see cref="Origine" />), never of another server.
    /// </summary>
    public const string Restaurer = "vm.restaurer";

    public const string Noeud = "noeud";
    public const string VmId = "vmid";

    /// <summary>Number of the VM the backup comes from (restore); equal to <see cref="VmId" /> in place, different for a copy.</summary>
    public const string Origine = "origine";

    /// <summary>Backup volume (<c>stockage:backup/…</c>).</summary>
    public const string Archive = "archive";

    /// <summary>"1": restore over the original VM (in place); "0": copy.</summary>
    public const string Force = "force";

    /// <summary>Name of the copy (restore alongside).</summary>
    public const string Nom = "nom";

    /// <summary>Proxmox pool of the copy: the client's, so that they find it in their list.</summary>
    public const string Pool = "pool";

    /// <summary>"1": start the VM once restored.</summary>
    public const string DemarrerApres = "demarrer";
    public const string Service = "service";
    public const string Fichier = "fichier";
    public const string Contenu = "contenu";
    public const string Encode = "encode";
    public const string Mo = "mo";

    internal static readonly IReadOnlyDictionary<string, string[]> Arguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [RedemarrerService] = [Noeud, VmId, Service],
        [EcrireFichier] = [Noeud, VmId, Fichier, Contenu, Encode],
        [LireFichier] = [Noeud, VmId, Fichier],
        [Ballon] = [Noeud, VmId, Mo],
        [Demarrer] = [Noeud, VmId],
        [Arreter] = [Noeud, VmId],
        [Redemarrer] = [Noeud, VmId],
        [Restaurer] = [Noeud, VmId, Origine, Archive, Force, Nom, Pool, DemarrerApres],
    };

    public static readonly IReadOnlySet<string> Tous = new HashSet<string>(Arguments.Keys, StringComparer.Ordinal);
}

/// <summary>
///     Actions requested from the client portal, as seen by the connector: they arrive in the name of the portal's service account
///     (<see cref="Principal" />), without human arming, and the connector checks them again: an action of this closed list, allowed by ITS
///     setting <c>securite.portail.gestes</c>, and for a service, only the application's one. This account gets nothing else (refusal
///     <see cref="CodeRefus.HorsPortail" />).
/// </summary>
public static class PortailZone
{
    /// <summary>
    ///     Technical user of the portal: their action goes out with the Proxmox account of the client named in the order (<see cref="Emetteur.Client" />),
    ///     never with an assumed account nor the datacenter token; without that account, refused.
    /// </summary>
    public const string Principal = "system:portail";

    // Catalog action → name of the action in the setting (the one of the portal enumeration, case-insensitive).
    private static readonly Dictionary<string, string> _Reglage = new(StringComparer.Ordinal)
    {
        [GestesVm.Demarrer] = "demarrer",
        [GestesVm.Arreter] = "arreter",
        [GestesVm.Redemarrer] = "redemarrer",
        [GestesVm.RedemarrerService] = "redemarrerservice",
        [GestesVm.Restaurer] = "restaurer",
    };

    /// <summary>True if the order comes from the portal's service account.</summary>
    public static bool EstPortail(Emetteur? emetteur) => string.Equals(emetteur?.Oid, Principal, StringComparison.Ordinal);

    /// <summary>True if the body is an action of the portal's closed list (the only body this account can carry).</summary>
    public static bool EstGestePortail(CorpsOrdre? corps) => corps is Geste geste && _Reglage.ContainsKey(geste.Nom);

    /// <summary>
    ///     True if the action is allowed by the connector setting ("demarrer,arreter", empty: none); restarting a service only targets
    ///     the application's service.
    /// </summary>
    public static bool Permis(Geste geste, string? reglage)
    {
        if (!_Reglage.TryGetValue(geste.Nom, out var nom)
            || !(reglage ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(nom, StringComparer.OrdinalIgnoreCase))
            return false;
        return geste.Nom != GestesVm.RedemarrerService
               || geste.Arguments?.FirstOrDefault(a => a.Nom == GestesVm.Service)?.Valeur == ServicesVm.Application;
    }
}

/// <summary>Restartable service: its name on Linux (systemd unit) and on Windows.</summary>
public sealed record ServiceVm(string Linux, string Windows);

/// <summary>
///     Services an action may restart, read from the connector setting <c>securite.zone.services-vm</c>
///     ("key=Linux service|Windows service; …"): strict names (letters, digits, dot, hyphen, underscore), a malformed entry is ignored.
/// </summary>
public static partial class ServicesVm
{
    /// <summary>Key of the application's service, the one the client portal may restart.</summary>
    public const string Application = "application";

    /// <summary>Reads the setting; empty: no service.</summary>
    public static IReadOnlyDictionary<string, ServiceVm> Lire(string? reglage)
    {
        var services = new Dictionary<string, ServiceVm>(StringComparer.Ordinal);
        foreach (var entree in (reglage ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cle = entree.Split('=', 2);
            var noms = cle.Length == 2 ? cle[1].Split('|') : [];
            if (noms.Length == 2 && Cle().IsMatch(cle[0].Trim()) && Nom().IsMatch(noms[0].Trim()) && Nom().IsMatch(noms[1].Trim()))
                services.TryAdd(cle[0].Trim(), new ServiceVm(noms[0].Trim(), noms[1].Trim()));
        }

        return services;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial System.Text.RegularExpressions.Regex Cle();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._@-]{0,63}$")]
    private static partial System.Text.RegularExpressions.Regex Nom();
}
