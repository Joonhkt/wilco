using System.Text.RegularExpressions;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A Proxmox error said in plain words: the sentence, then what to do.</summary>
/// <param name="Sentence">What happened, in one French sentence.</param>
/// <param name="Todo">What to do next.</param>
public sealed record ProxmoxErrorHint(string Sentence, string Todo);

/// <summary>
///     Clear sentence before the raw Proxmox message: common errors (lock, space, timeout, rights, agent, quorum, VM already in
///     the wanted state…) are said in French with "what to do"; the raw message always stays available alongside. Pure core: an unknown
///     text gets no sentence (nothing is invented). The patterns are searched in order, the most precise first.
/// </summary>
public static partial class ProxmoxErrorRules
{
    private const string NotRunning = "not running";

    /// <summary>"VM 100 not running", "CT 100 not running", "container is not running": the guest is stopped; not a service (pvedaemon, cluster)
    /// that is not running.</summary>
    [GeneratedRegex(@"\b(?:VM|CT)\s+\d+\s+not running|\b(?:VM|container|guest) is not running", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GuestNotRunning();

    private static readonly (string Needle, string Sentence, string Todo)[] _Table =
    [
        ("quit/powerdown failed", "L'arrêt propre a été refusé par la VM.", "Utilisez l'arrêt forcé si vous êtes sûr, ou arrêtez la VM depuis son système."),
        ("can't lock file", "Une autre opération tient cette VM ou ce disque.", "Attendez la fin de l'autre tâche, puis relancez."),
        ("got timeout", "La VM n'a pas répondu à temps.", "Attendez un peu puis relancez ; si cela dure, regardez la VM depuis sa console."),
        ("is locked", "La VM est verrouillée par une autre opération.", "Attendez la fin de l'opération en cours ; sinon déverrouillez-la depuis sa fiche."),
        ("no space left", "Il n'y a plus de place sur le stockage.", "Libérez de la place ou choisissez un autre stockage, puis relancez."),
        ("not enough space", "Il n'y a plus de place sur le stockage.", "Libérez de la place ou choisissez un autre stockage, puis relancez."),
        ("disk quota", "Le quota du stockage est atteint.", "Libérez de la place ou augmentez le quota, puis relancez."),
        ("no quorum", "Le cluster n'a plus la majorité (quorum).", "Rétablissez les nœuds absents avant toute écriture."),
        ("cluster not ready", "Le cluster n'a plus la majorité (quorum).", "Rétablissez les nœuds absents avant toute écriture."),
        ("guest agent is not running", "L'agent invité ne répond pas dans la VM.", "Démarrez le service de l'agent dans la VM, ou continuez sans lui."),
        ("qemu guest agent", "L'agent invité ne répond pas dans la VM.", "Démarrez le service de l'agent dans la VM, ou continuez sans lui."),
        ("already running", "La VM est déjà démarrée.", "Rien à faire : actualisez l'état."),
        (NotRunning, "La VM est déjà arrêtée.", "Rien à faire : actualisez l'état."),
        ("does not exist", "L'objet demandé n'existe plus.", "Actualisez la liste : il a peut-être été supprimé ou déplacé."),
        ("unable to find configuration file", "La VM est introuvable sur ce nœud.", "Actualisez : elle a peut-être migré ou été supprimée."),
        ("permission check failed", "Le jeton ou l'utilisateur n'a pas le droit de le faire sur Proxmox.", "Donnez le droit manquant au jeton dans Proxmox, puis relancez."),
        ("permission denied", "Proxmox refuse ce geste : droits insuffisants.", "Donnez le droit manquant au jeton dans Proxmox, puis relancez."),
        ("authentication failure", "Proxmox refuse le jeton.", "Corrigez le jeton dans les réglages du datacenter."),
        ("connection refused", "Le serveur ne répond pas.", "Vérifiez que le nœud est allumé et joignable, puis relancez."),
        ("no route to host", "Le serveur est injoignable.", "Vérifiez le réseau du nœud, puis relancez."),
        ("timed out", "Le délai est dépassé.", "Relancez ; si cela dure, vérifiez la charge et le réseau du nœud."),
        ("timeout", "Le délai est dépassé.", "Relancez ; si cela dure, vérifiez la charge et le réseau du nœud."),
        ("interrupted by signal", "La tâche a été interrompue.", "Relancez-la."),
        ("aborted", "La tâche a été interrompue.", "Relancez-la."),
        ("owner check failed", "La sauvegarde appartient à une autre VM.", "Choisissez la sauvegarde de cette VM, ou restaurez sous un autre n°.")
    ];

    /// <summary>The sentence and the "what to do" of a Proxmox message; null if it is empty or unknown.</summary>
    public static ProxmoxErrorHint? Explain(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        foreach (var (needle, sentence, todo) in _Table)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase) && (needle != NotRunning || GuestNotRunning().IsMatch(text)))
                return new ProxmoxErrorHint(T(sentence), T(todo));
        }

        return null;
    }
}
