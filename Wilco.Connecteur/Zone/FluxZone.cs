using System.Net.WebSockets;
using System.Text.RegularExpressions;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>Stream opened by the connector: its upstream socket (console, terminal, shell) or its download, or the refusal.</summary>
public sealed class FluxOuvert(Resultat resultat, WebSocket? socket = null, ProxmoxDownload? telechargement = null) : IAsyncDisposable
{
    /// <summary>Result of the opening: <see cref="StatutResultat.Ok" /> if the stream is open.</summary>
    public Resultat Resultat { get; } = resultat;

    /// <summary>Console, terminal or shell socket.</summary>
    public WebSocket? Socket { get; } = socket;

    /// <summary>File being downloaded.</summary>
    public ProxmoxDownload? Telechargement { get; } = telechargement;

    public async ValueTask DisposeAsync()
    {
        Socket?.Dispose();
        if (Telechargement is not null)
            await Telechargement.DisposeAsync();
    }
}

/// <summary>
///     Exact shape of the stream targets the connector opens (pure core). A stream is neither a free path nor an upload: a
///     <c>vncwebsocket</c> session of a node or a guest, with its port and ticket only, or the download of a backup file
///     (<c>file-restore/download</c>, whitelisted reading).
/// </summary>
public static partial class ReglesFlux
{
    private const string Noeud = "[A-Za-z0-9][A-Za-z0-9._-]{0,62}";
    private const string Session = @"\?port=[0-9]{1,5}&vncticket=[^&?#\s]{1,512}$";

    [GeneratedRegex("^nodes/" + Noeud + "/(qemu|lxc)/[0-9]{1,10}/vncwebsocket" + Session, RegexOptions.CultureInvariant)]
    private static partial Regex SessionInvite();

    [GeneratedRegex("^nodes/" + Noeud + "/vncwebsocket" + Session, RegexOptions.CultureInvariant)]
    private static partial Regex SessionNoeud();

    /// <summary>True if the target has the exact shape expected for this kind (an upload travels with a write, never here).</summary>
    public static bool Valide(OuvrirFlux flux) => flux.Nature switch
    {
        NatureFlux.Vnc or NatureFlux.Terminal => SessionInvite().IsMatch(flux.Cible),
        NatureFlux.Shell => SessionNoeud().IsMatch(flux.Cible),
        NatureFlux.Telechargement => flux.Cible.StartsWith("nodes/", StringComparison.Ordinal)
                                     && flux.Cible.Split('?', 2)[0].EndsWith("/file-restore/download", StringComparison.Ordinal)
                                     && LecturesAutorisees.Autorise(HttpMethod.Get, flux.Cible),
        _ => false,
    };

    /// <summary>True if the kind is a WebSocket.</summary>
    public static bool EstSocket(NatureFlux nature) => nature is NatureFlux.Vnc or NatureFlux.Terminal or NatureFlux.Shell;
}
