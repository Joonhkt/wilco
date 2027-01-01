using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Wilco.Portail;

/// <summary>
///     Portal listeners (exposed to the internet): no "Server" header, bounded request body (forms are a few hundred bytes; the /sync
///     WebSocket is not a body), headers awaited for less time.
/// </summary>
public static class KestrelPortail
{
    public const long CorpsMax = 64 * 1024;

    /// <summary>Connections of the screens held open by one visitor (a browser opens a few), see <see cref="ConnexionsParAdresse" />.</summary>
    public const int ConnexionsParVisiteur = 128;

    public static readonly TimeSpan DelaiEnTetes = TimeSpan.FromSeconds(15);

    public static void Durcir(KestrelServerOptions kestrel)
    {
        kestrel.AddServerHeader = false;
        kestrel.Limits.MaxRequestBodySize = CorpsMax;
        kestrel.Limits.RequestHeadersTimeout = DelaiEnTetes;
    }
}
