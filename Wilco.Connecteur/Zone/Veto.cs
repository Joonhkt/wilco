using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Connector veto (step 1): sole judge of a modification towards the infrastructure. In order: envelope
///     (signature, <c>kid</c>, single-use number, expiry, recipient, version), safe path, whitelist
///     <see cref="ArmingExemptions" /> (moved as is), then arming scope (<see cref="IArmementZone" />). A non-exempt write
///     on a production without a valid scope is refused, even in all-in-one.
/// </summary>
/// <remarks>
///     <c>scriptsAuto</c>: consent of docker compose to updating the scripts at startup (<see cref="ArmingExemptions.ScriptsAuto" />);
///     false by default, always false for the connector in its VM.
/// </remarks>
public sealed class Veto(VerificateurOrdres verificateur, IArmementZone armement, IConnecteurSettings settings, ILogger logger, bool scriptsAuto = false)
{
    /// <summary>Verifies the envelope; a refusal is logged (code only, never the payload).</summary>
    public VerificationOrdre Verifier(EnveloppeSignee? enveloppe)
    {
        var verification = verificateur.Verifier(enveloppe);
        // The portal's service account only carries a portal action: no write, no command, no stream.
        if (verification.Ordre is { } ordre && PortailZone.EstPortail(ordre.Emetteur) && !PortailZone.EstGestePortail(ordre.Corps))
            verification = new VerificationOrdre(null, CodeRefus.HorsPortail);
        // A portal action names its client (its Proxmox account depends on it); no other order names one.
        if (verification.Ordre is { } nomme && PortailZone.EstPortail(nomme.Emetteur) != nomme.Emetteur.Client is not null)
            verification = new VerificationOrdre(null, CodeRefus.HorsPortail);
        if (!verification.EstAccepte)
            logger.LogWarning("Ordre refusé par le connecteur : {Code} (clé {Kid})", verification.Refus, enveloppe?.Kid);
        return verification;
    }

    /// <summary>Veto of a write to Proxmox: null if it may go out, otherwise the refusal. <paramref name="protection" />: of its datacenter.</summary>
    public async Task<RefusArmement?> EcritureAsync(Ordre ordre, ProxmoxWrite ecriture, CancellationToken ct,
        DatacenterProtection protection = DatacenterProtection.Production)
    {
        if (!ProxmoxPaths.IsSafePath(ecriture.Path))
            return new RefusArmement(CodesVeto.CheminRefuse, ordre.Datacenter ?? "");
        // Execution, file write and monitor only through a catalog action, never as a generic write.
        // Access to the host itself: refused even armed.
        if (CatalogueVm.ReserveAuCatalogue(ecriture.Path) || AccesHote.Vise(ecriture))
            return Journaliser(ordre, new RefusArmement(CodesVeto.HorsCatalogue, ordre.Datacenter ?? ""));
        if (Dispense(ecriture, protection) is { } dispense)
        {
            logger.LogDebug("Écriture {Method} {Path} sur {Datacenter} dispensée d'armement ({Exemption})", ecriture.Method, ecriture.Path,
                ordre.Datacenter, dispense);
            return null;
        }

        return Journaliser(ordre, await armement.VerifierAsync(ordre, ecriture, ct));
    }

    /// <summary>
    ///     Veto of a stream. Screen, terminal, backup file of a production under "Production arming by passkey": the signed scope covers it, and
    ///     <c>Fin</c> is its end; otherwise, as for the shell of a node, nothing is asked here: the ticket comes from a write already judged.
    /// </summary>
    public async Task<(RefusArmement? Refus, DateTimeOffset? Fin)> FluxAsync(Ordre ordre, NatureFlux nature, DatacenterProtection protection, CancellationToken ct)
    {
        if (nature == NatureFlux.Shell || !OuvertureSigneeExigee(protection))
            return (null, null);
        var refus = await armement.VerifierAsync(ordre, null, ct);
        // Without an end, the signature ran out in between.
        var fin = refus is null ? armement.FinDe(ordre) : null;
        return fin is null ? (Journaliser(ordre, refus ?? new RefusArmement(CodesVeto.NonArme, ordre.Datacenter ?? "")), null) : (null, fin);
    }

    /// <summary>
    ///     Veto of an action inside a VM (<see cref="CatalogueVm" />): its write, translated by the connector catalog, goes through the safe path
    ///     then the arming (scope, targets included); never any exemption. A client portal action (<see cref="PortailZone" />) passes without
    ///     human arming, bounded by the connector setting <c>securite.portail.gestes</c>.
    /// </summary>
    public async Task<RefusArmement?> GesteVmAsync(Ordre ordre, ProxmoxWrite ecriture, CancellationToken ct)
    {
        if (!ProxmoxPaths.IsSafePath(ecriture.Path))
            return new RefusArmement(CodesVeto.CheminRefuse, ordre.Datacenter ?? "");
        if (AccesHote.Vise(ecriture))
            return Journaliser(ordre, new RefusArmement(CodesVeto.HorsCatalogue, ordre.Datacenter ?? ""));
        if (PortailZone.EstPortail(ordre.Emetteur))
            return ordre.Corps is Geste geste && PortailZone.Permis(geste, settings.GetText(PortailSettings.AllowedGestures))
                ? null
                : Journaliser(ordre, new RefusArmement(CodesVeto.PortailRefuse, ordre.Datacenter ?? ""));
        return Journaliser(ordre, await armement.VerifierAsync(ordre, ecriture, ct));
    }

    /// <summary>
    ///     Veto of a command of the maintenance SSH key (or, without a command, of a board action): a catalog reading
    ///     (<see cref="NodeSshRules.Modifies" /> false) goes out without arming; exempted if the whitelist covers it (backup of a host);
    ///     arming otherwise. <paramref name="nettoyage" />: request of the command that cleans a template (<see cref="CatalogueVm.Nettoyage" />).
    /// </summary>
    public async Task<RefusArmement?> CommandeAsync(Ordre ordre, NodeSshCommand? commande, CancellationToken ct, ProxmoxWrite? nettoyage = null)
    {
        // Free-form command inside a VM ("guest-run"): under "Production arming by passkey", signed by passkey, exact command in the
        // scope, on every datacenter; setting disabled, the classic arming (the exact command is in the signed order and in the audit).
        // The fixed reading of "Last errors" and the fixed commands of "Free the RAM" (dropping the cache then reading /proc/meminfo) are
        // catalog actions (arming only). Without an argument: pre-check by the core, arming only.
        if (commande == NodeSshCommand.GuestRun && ordre.Corps is CommandeNoeud { Arguments: [var argument] })
        {
            if (CatalogueVm.CommandeLibre(argument) is not { } libre)
                return Journaliser(ordre, new RefusArmement(CodesVeto.HorsCatalogue, ordre.Datacenter ?? ""));
            // Always the same text: under a signature, it needs the one of its template, whose VM is judged.
            if (nettoyage is not null && CommandeSigneeExigee())
                return Journaliser(ordre, await armement.VerifierAsync(ordre, nettoyage, ct));
            // The signed scope (exact command) is enough: stronger than arming, it carries no API path.
            if (!CatalogueVm.EstLectureErreurs(libre) && !CatalogueVm.EstCommandeRam(libre) && CommandeSigneeExigee())
                return Journaliser(ordre, await armement.CommandeLibreAsync(ordre, CatalogueVm.EmpreinteCommande(libre), GuestCommandRules.GuestOf(argument), ct));
        }

        if (commande is { } lecture && !NodeSshRules.Modifies(lecture))
            return null;
        if (commande is { } nommee && ArmingExemptions.Match(nommee) is { } dispense)
        {
            logger.LogDebug("Commande {Command} sur {Datacenter} dispensée d'armement ({Exemption})", NodeSshRules.Wire(nommee), ordre.Datacenter,
                dispense);
            return null;
        }

        if (commande is { } auto && ArmingExemptions.MatchScriptsAuto(auto, ordre.Emetteur.Oid, ordre.Emetteur.Nature == NatureEmetteur.Systeme, scriptsAuto) is { } consenti)
        {
            logger.LogInformation("Commande {Command} sur {Datacenter} dispensée d'armement ({Exemption})", NodeSshRules.Wire(auto), ordre.Datacenter, consenti);
            return null;
        }

        return Journaliser(ordre, await armement.VerifierAsync(ordre, null, ct));
    }

    /// <summary>
    ///     True if the free-form command must be signed by passkey (setting "Production arming by passkey", re-read by the connector at
    ///     each order); false: it follows the datacenter arming.
    /// </summary>
    internal bool CommandeSigneeExigee() => settings.GetBoolean(ZoneSettings.ProductionPasskey);

    /// <summary>
    ///     True if a screen, a terminal or a backup file must be signed by passkey: production, "Production arming by passkey" on, and
    ///     "Consoles and files in production: passkey" not turned off.
    /// </summary>
    private bool OuvertureSigneeExigee(DatacenterProtection protection) =>
        protection != DatacenterProtection.Test && settings.GetBoolean(ZoneSettings.ProductionPasskey) && settings.GetBoolean(ZoneSettings.ConsolePasskey);

    /// <summary>
    ///     Exemption of a write (<see cref="ArmingExemptions" />). The console of a VM (vncproxy, terminal of a guest) loses it when it must be
    ///     signed. Never a streamed body: the form judged would not be what goes out.
    /// </summary>
    private string? Dispense(ProxmoxWrite ecriture, DatacenterProtection protection)
    {
        if (ecriture.StreamedBody)
            return null;
        var dispense = ArmingExemptions.Match(ecriture.Method, ecriture.Path, ecriture.Form);
        return dispense is ArmingExemptions.Console or ArmingExemptions.GuestTerminal && OuvertureSigneeExigee(protection)
            ? null
            : dispense;
    }

    private RefusArmement? Journaliser(Ordre ordre, RefusArmement? refus)
    {
        if (refus is not null)
            logger.LogInformation("Ordre {Id} refusé par le veto : {Code} sur {Datacenter}", ordre.Id, refus.Code, refus.Cible);
        return refus;
    }
}

/// <summary>
///     Whitelist of readings (pure core): GET or HEAD only, safe path; under <c>agent/</c> and <c>access/</c>, only
///     the readings wilco needs today (closed list; the identity provisioning token takes <c>access/</c> over).
/// </summary>
public static class LecturesAutorisees
{
    // Guest agent readings used: system, disks, addresses. Reading a file inside a VM (agent/file-read) is not a
    // free reading: it is the catalog action "vm.lire-fichier", under arming (no. 13).
    private static readonly HashSet<string> _Agent = new(StringComparer.Ordinal)
    {
        "get-osinfo", "get-fsinfo", "network-get-interfaces", "info"
    };

    // Readings of accounts, each with only its URL parameters (closed list, no. 13 and 35): health (2FA, tokens, realms), rights of a
    // token (permissions per path), accounts to disable, "groups" (list without secrets), and the list of ACLs (GET access/acl, without parameter nor
    // sub-path) that the diagnostics of a token's rights read to find the hidden nodes.
    private static readonly Dictionary<string, string[]> _Access = new(StringComparer.Ordinal)
    {
        ["users"] = ["full"], ["tfa"] = [], ["domains"] = [], ["permissions"] = ["path", "userid"], ["groups"] = [], ["acl"] = []
    };

    /// <summary>True if the reading is allowed.</summary>
    public static bool Autorise(HttpMethod method, string? path)
    {
        if ((method != HttpMethod.Get && method != HttpMethod.Head) || !ProxmoxPaths.IsSafePath(path))
            return false;

        var parties = path!.Split('?', 2);
        var segments = parties[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        if (segments.Count > 0 && segments[0] == "access" && !AccesPermis(segments, parties.Length == 2 ? parties[1] : ""))
            return false;

        // The guest agent is only at this place (nodes/{nœud}/qemu|lxc/{n°}/agent/…): a node named "agent" remains readable.
        var agent = segments.Count >= 5 && segments[0] == "nodes" && segments[2] is "qemu" or "lxc" && segments[4] == "agent";
        return !agent || (segments.Count == 6 && _Agent.Contains(segments[5]));
    }

    private static bool AccesPermis(List<string> segments, string requete) =>
        segments.Count >= 2 && _Access.TryGetValue(segments[1], out var parametres)
                            && (segments[1] != "acl" || segments.Count == 2)
                            // ";" also separates parameters for Proxmox: a second one would hide in the value of the first.
                            && !requete.Contains(';', StringComparison.Ordinal)
                            && requete.Split('&', StringSplitOptions.RemoveEmptyEntries)
                                .All(champ => parametres.Contains(Uri.UnescapeDataString(champ.Split('=', 2)[0]), StringComparer.Ordinal));
}
