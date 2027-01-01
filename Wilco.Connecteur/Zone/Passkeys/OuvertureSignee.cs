using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Screen, terminal or backup file that an order opens, as its signature names it: the guest, and what is opened in it. Such an order is only
///     covered by a scope that names it, and such a scope covers nothing else (<see cref="PorteePasskey.Couvre" />), except to put a file back in its
///     guest: the same signature covers the file read and the writes.
/// </summary>
/// <param name="Invite">Guest ("qemu/104"), null if it cannot be read: never covered.</param>
/// <param name="Cible">Target that the signature must carry, null if the order has another shape than those of the core: never covered.</param>
internal sealed record OuvertureSignee(string? Invite, string? Cible)
{
    public const string Ecran = "open/screen";
    public const string Terminal = "open/terminal";
    public const string PrefixeFichier = BackupFileRules.SignedTargetPrefix;

    /// <summary>What the order opens; null for any other order, the shell of a node included.</summary>
    public static OuvertureSignee? De(Ordre ordre, ProxmoxWrite? ecriture)
    {
        if (ecriture is not null)
            return PorteePasskey.Segments(ecriture.Path) is ["nodes", _, "qemu" or "lxc", _, "vncproxy" or "termproxy", ..]
                ? new OuvertureSignee(PorteePasskey.InviteDe(ecriture), ecriture.StreamedBody ? null : ArmingExemptions.Match(ecriture.Method, ecriture.Path, ecriture.Form) switch
                {
                    ArmingExemptions.Console => Ecran,
                    ArmingExemptions.GuestTerminal => Terminal,
                    _ => null
                })
                : null;
        return ordre.Corps is not OuvrirFlux flux
            ? null
            : flux.Nature switch
            {
                NatureFlux.Vnc => new OuvertureSignee(InviteDe(flux), Ecran),
                NatureFlux.Terminal => new OuvertureSignee(InviteDe(flux), Terminal),
                NatureFlux.Telechargement => Fichier(flux.Cible),
                _ => null
            };
    }

    /// <summary>Target of a file or folder of a backup, as Proxmox receives them (path in base64); null if the volume holds a control character.</summary>
    public static string? CibleFichier(string volume, string chemin) =>
        volume.Any(char.IsControl) ? null : BackupFileRules.SignedTarget(volume, chemin);

    /// <summary>True if the scope puts files back in a guest (32): it also covers the writes of that action.</summary>
    public static bool RemetDesFichiers(PorteePasskey portee) => portee.Gestes is [{ Length: 4 } geste] && geste[2..] == "32";

    public static bool EstCible(string cible) => cible is Ecran or Terminal || cible.StartsWith(PrefixeFichier, StringComparison.Ordinal);

    /// <summary>True if the scope is well formed: no job, one guest, and one action of its kind on it (91: open, 30 or 32: files).</summary>
    public static bool EstBienFormee(PorteePasskey portee)
    {
        var ouvertures = portee.Cibles.Where(EstCible).ToList();
        return portee.Job is null && portee.Gestes is [{ Length: 4 } geste] && portee.Cibles.Except(ouvertures, StringComparer.Ordinal).ToList() is [var invite]
               && EstObjet(geste, invite)
               && (ouvertures.All(c => c.StartsWith(PrefixeFichier, StringComparison.Ordinal))
                   ? geste[2..] is "30" or "32"
                   : geste[2..] == "91" && ouvertures.All(c => c is Ecran or Terminal));
    }

    /// <summary>True if the person signed this opening on this guest, under the action of the order; never for a job.</summary>
    public bool EstSignee(PorteePasskey portee, string geste, Ordre ordre) =>
        ordre.Emetteur.Job is null && Invite is not null && Cible is not null && portee.PermetGeste(geste) && EstBienFormee(portee)
        && portee.Cibles.Contains(Invite, StringComparer.Ordinal) && portee.Cibles.Contains(Cible, StringComparer.Ordinal);

    private static bool EstObjet(string geste, string invite) =>
        invite.StartsWith(geste[..2] switch { "11" => "qemu/", "12" => "lxc/", _ => "\0" }, StringComparison.Ordinal);

    private static string? InviteDe(OuvrirFlux flux) =>
        PorteePasskey.Segments(flux.Cible) is ["nodes", _, "qemu" or "lxc", _, "vncwebsocket"] s ? $"{s[2]}/{s[3]}" : null;

    /// <summary>Read as Proxmox reads it: a field given twice, unknown or cut otherwise than here would name another file than the signed one.</summary>
    private static OuvertureSignee Fichier(string cible)
    {
        var illisible = new OuvertureSignee(null, null);
        if (cible.Split('?', 2) is not [var chemin, var requete] || requete.AsSpan().ContainsAny(";+")
            || PorteePasskey.Segments(chemin) is not ["nodes", _, "storage", var stockage, "file-restore", "download"])
            return illisible;
        var champs = requete.Split('&').Select(c => c.Split('=', 2)).Select(c => (Nom: c[0], Valeur: c.Length < 2 ? "" : Uri.UnescapeDataString(c[1]))).ToList();
        if (champs.Any(c => c.Nom is not ("volume" or "filepath" or "tar")) || champs.DistinctBy(c => c.Nom).Count() != champs.Count
            || champs.Find(c => c.Nom == "volume").Valeur is not { } volume || champs.Find(c => c.Nom == "filepath").Valeur is not { } fichier
            || !volume.StartsWith(stockage + ":", StringComparison.Ordinal))
            return illisible;
        return new OuvertureSignee(JugeGestes.ProprietaireDe(volume), CibleFichier(volume, fichier));
    }
}
