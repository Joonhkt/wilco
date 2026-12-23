using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;
using System.Net;
using System.Text.Json;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Card to reach: datacenter and node (for arming and messages), Redfish root, account and the reference of its password in the
///     connector vault (or the value typed for a test), never the password kept.
/// </summary>
/// <remarks>
///     <paramref name="Fingerprint" />: retained certificate fingerprint, compared during the TLS handshake, before the password
///     is sent; <paramref name="Remember" />: saved IPMI, its fingerprint is retained on first contact (false for "Test");
///     <paramref name="NoteChange" />: another certificate presented is noted for Health even without <paramref name="Remember" /> (Health probe).
/// </remarks>
internal sealed record RedfishTarget(DatacenterRecord Datacenter, string Node, Uri Root, string Username, MotDePasseCarte Password, string? Fingerprint = null,
    bool Remember = false, bool NoteChange = false)
{
    /// <summary>Never the password, not even in a log.</summary>
    public override string ToString() => $"{nameof(RedfishTarget)} {{ Node = {Node}, Root = {Root}, Username = {Username}, Password = *** }}";

    /// <summary>What the connector receives: the card, its account and the retained fingerprint, without the datacenter.</summary>
    public RedfishCible Cible => new(Node, Root, Username, Password, Fingerprint);
}

/// <summary>Response of a Redfish action: status, optional JSON body, Location header (task monitor) resolved under the root.</summary>
internal sealed record RedfishReply(HttpStatusCode Status, JsonElement? Body, Uri? Location);

/// <summary>
///     Only path to a management card (iDRAC, iLO, Redfish): reads (GET, set attempts) and actions (POST), each first passed
///     through the datacenter's arming veto (<see cref="IProxmoxClientFactory.EnsureArmedAsync" />). Never call a card any other way:
///     this is what makes the lock exhaustive, as for Proxmox.
/// </summary>
internal interface IRedfishClient
{
    /// <summary>Reads a resource (path "/redfish/v1/…" or card URL); never a write.</summary>
    Task<JsonElement> GetAsync(RedfishTarget target, string path, CancellationToken ct);

    /// <summary>Launches an action (POST), under the datacenter's arming veto; never redone on its own.</summary>
    Task<RedfishReply> PostAsync(RedfishTarget target, string path, object body, AppUser user, CancellationToken ct);
}

/// <summary>
///     Redfish client of the core: the request leaves from the connector (<see cref="RedfishTransport" />), an action as a signed order tied to the
///     card, the path and the body, judged by its catalogue and its arming veto (<see cref="IProxmoxClientFactory.RedfishAsync" />). The core
///     keeps the attempts of a read and the retained fingerprint; it has no HTTP client to a card.
/// </summary>
internal sealed class RedfishClient(IProxmoxClientFactory clients, ISettingsService settings, IIpmiCertificateStore certificates, ILogger<RedfishClient> logger)
    : IRedfishClient
{
    /// <summary>Name of the HTTP client of the cards, registered for the connector (<see cref="RedfishTransport.ClientName" />).</summary>
    public const string ClientName = RedfishTransport.ClientName;

    public async Task<JsonElement> GetAsync(RedfishTarget target, string path, CancellationToken ct)
    {
        var uri = Resolve(target, path);
        var attempts = (int)Math.Max(1, settings.GetInteger(MaterielSettings.ReadAttempts));
        for (var attempt = 1;; attempt++)
        {
            try
            {
                var reply = await SendAsync(target, () => clients.RedfishGetAsync(target.Datacenter, target.Cible, uri, ct));
                return reply.Body ?? throw new RedfishException(F(Messages.Hardware_Unreadable, target.Node, uri.AbsolutePath));
            }
            // Network, timeout or 5xx error: the read is redone; account refused or resource absent: no.
            catch (RedfishException ex) when (attempt < attempts && !ex.CertificateChanged && ex.Status is null or >= HttpStatusCode.InternalServerError && !ct.IsCancellationRequested)
            {
                logger.LogDebug("Lecture Redfish {Path} sur la carte de {Node} : essai {Attempt} en échec ({Message})", uri.AbsolutePath, target.Node, attempt, ex.Message);
            }
        }
    }

    public async Task<RedfishReply> PostAsync(RedfishTarget target, string path, object body, AppUser user, CancellationToken ct)
    {
        var uri = Resolve(target, path);
        logger.LogInformation("Action Redfish {Path} sur la carte de {Node} ({Root}) par {User}", uri.AbsolutePath, target.Node, target.Root.Authority, user.Email);
        var json = JsonSerializer.Serialize(body);
        return await SendAsync(target, () => clients.RedfishAsync(target.Datacenter, user, target.Cible, uri, json, ct));
    }

    private static Uri Resolve(RedfishTarget target, string path) => RedfishTransport.Resolve(target.Cible, path);

    /// <summary>Sending through the connector, then the fingerprint: retained on first contact, erased if it came back, noted if it changed.</summary>
    private async Task<RedfishReply> SendAsync(RedfishTarget target, Func<Task<RedfishEnvoi>> send)
    {
        RedfishEnvoi envoi;
        try
        {
            envoi = await send();
        }
        catch (RedfishException ex) when (ex.CertificateChanged && IpmiCertificateRules.NotesChange(target.Remember, target.NoteChange))
        {
            // Other certificate: refused during the handshake, the password was not sent; noted for Health and audited (step 3).
            await certificates.RecordChangedAsync(target.Datacenter, target.Node, ex.Presented!, CancellationToken.None);
            throw;
        }

        // First successful contact with a saved IPMI: its fingerprint is retained (steps 1 and 5).
        if (target is { Fingerprint: null, Remember: true } && envoi.Presented is { } first)
            await certificates.PinAsync(target.Datacenter.Id, target.Node, first, CancellationToken.None);
        else if (IpmiCertificateRules.ClearsPresented(target.Fingerprint, envoi.Presented, target.Remember))
            await certificates.ClearPresentedAsync(target.Datacenter.Id, target.Node, target.Fingerprint!, CancellationToken.None);
        return new RedfishReply(envoi.Status, envoi.Body, envoi.Location);
    }
}
