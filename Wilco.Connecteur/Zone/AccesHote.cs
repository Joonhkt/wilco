using System.Text.RegularExpressions;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Writes that reach the host itself (pure core): command batch of a node (<c>execute</c>), SPICE sessions, folder of the host mounted
///     in a container, physical disk or drive given to a VM. wilco never needs them: refused whatever the arming.
/// </summary>
internal static partial class AccesHote
{
    /// <summary>True if this write reaches the host, or if its streamed body to a guest cannot be judged field by field.</summary>
    public static bool Vise(ProxmoxWrite ecriture)
    {
        var parties = ecriture.Path.Split('?', 2);
        var segments = parties[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(s => Uri.UnescapeDataString(s).ToLowerInvariant()).ToList();
        var invite = segments is ["nodes", _, "qemu" or "lxc", ..];
        if (segments is ["nodes", _, "execute" or "spiceshell"] or ["nodes", _, "qemu" or "lxc", _, "spiceproxy"] || (invite && ecriture.StreamedBody))
            return true;
        var champs = (ecriture.Form ?? []).Concat(parties.Length == 2 ? Requete(parties[1]) : []);
        return champs.Any(c => c.Value is { } valeur && Disque().IsMatch(c.Key.Trim()) && EstDeLHote(valeur));
    }

    // Proxmox separates the parameters of an address with "&" and ";".
    private static IEnumerable<KeyValuePair<string, string?>> Requete(string requete) =>
        requete.Split(['&', ';'], StringSplitOptions.RemoveEmptyEntries).Select(champ =>
        {
            var parts = champ.Replace('+', ' ').Split('=', 2);
            return new KeyValuePair<string, string?>(Uri.UnescapeDataString(parts[0]), parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : null);
        });

    /// <summary>Volume of a disk ("volume,option=…", also written <c>file=</c> or <c>volume=</c>): a path of the host or its physical drive.</summary>
    private static bool EstDeLHote(string valeur) => valeur.Split(',').Any(option =>
    {
        var parts = option.Split('=', 2);
        if (parts.Length == 2 && parts[0].Trim().ToLowerInvariant() is not ("file" or "volume"))
            return false;
        var volume = parts[^1].Trim();
        return volume.StartsWith('/') || volume.Equals("cdrom", StringComparison.OrdinalIgnoreCase);
    });

    [GeneratedRegex(@"^(?:(?:mp|unused|ide|sata|scsi|virtio|efidisk|tpmstate)[0-9]+|rootfs|cdrom)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Disque();
}
