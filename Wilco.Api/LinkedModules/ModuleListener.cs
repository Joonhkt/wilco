using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.LinkedModules;

/// <summary>The modules on the port of the tunnel, after the certificate was judged by the authority and found in no other list.</summary>
internal static class ModuleListener
{
    private static readonly TimeSpan _HelloWithin = TimeSpan.FromSeconds(10);

    public static async Task HandleAsync(HttpContext context, ModuleLinks links, ClesCoeur keys, IdentiteCertificat identity, X509Certificate2 certificate, TimeProvider time,
        ILogger logger)
    {
        bool IsAdmitted() => links.Enrolments.Admis(identity, certificate);
        if (!CertificatsTunnel.CheminAutorise(identity.Role, context.Request.Path.Value) || !IsAdmitted())
        {
            logger.LogWarning("Tunnel: access refused to {Path} (certificate {Subject})", context.Request.Path.Value, certificate.Subject);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        await using var tunnel = new ModuleTunnel(await context.WebSockets.AcceptWebSocketAsync(), keys, time, logger);
        // The certificate is only judged at the opening: its tunnel ends with it.
        using var expiry = new CancellationTokenSource(EcouteurTunnel.Echeance(certificate.NotAfter.ToUniversalTime(), time.GetUtcNow()), time);
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, expiry.Token);
        using var within = new CancellationTokenSource(_HelloWithin, time);
        using var hello = CancellationTokenSource.CreateLinkedTokenSource(ends.Token, within.Token);
        if (await tunnel.HelloAsync(hello.Token) is not { } said)
        {
            logger.LogWarning("Tunnel: no hello of contract 3 from the module {Id}", identity.Id);
            await tunnel.RefuseAsync(WebSocketCloseStatus.PolicyViolation, "hello of contract 3 expected");
            return;
        }

        logger.LogInformation("Tunnel opened by the module {Id}", identity.Id);
        await tunnel.ServeAsync(links.Hub, identity.Id, said, request => links.Enrolments.Renouveler(identity.Id, certificate.SerialNumber, request), IsAdmitted, ends.Token);
    }
}
