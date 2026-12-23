using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Services.PublicAddress;

/// <summary>"Application address" dialog: reading, test (is it really this {app}?) and change.</summary>
public interface IPublicAddressService
{
    Task<PublicAddressDto> GetAsync(CancellationToken ct);

    Task<PublicAddressTestDto> TestAsync(string? url, CancellationToken ct);

    /// <summary>Saves the address (empty: back to PUBLIC_URL); the caller has checked the arming.</summary>
    Task<PublicAddressDto> SetAsync(string? url, AppUser user, CancellationToken ct);

    /// <summary>Challenge issued by this process less than a minute ago (consumed): the tested address does lead here.</summary>
    bool Answer(string nonce);
}

internal sealed class PublicAddressService(
    IPublicAddress address,
    ISettingsService settings,
    ISignInSecrets signIns,
    ConnectorHttp connectors,
    IWebCertificateStore webCertificate,
    IAuditService audit,
    TimeProvider time,
    ILogger<PublicAddressService> logger,
    EndpointUrlRules urls) : IPublicAddressService
{
    /// <summary>Named client (<see cref="ConnectorHttp.CreatePinnedHandler" />: certificate checked, never a redirect).</summary>
    public const string HttpClientName = "public-address-probe";

    private static readonly TimeSpan NonceLifetime = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _Nonces = new(StringComparer.Ordinal);

    public async Task<PublicAddressDto> GetAsync(CancellationToken ct)
    {
        var row = settings.List().FirstOrDefault(s => s.Key == SecuritySettings.PublicAddress.Key);
        return new PublicAddressDto
        {
            Url = address.Url, Source = address.Source, EnvironmentUrl = address.EnvironmentUrl,
            ReturnProviders = await ReturnProvidersAsync(address.Url, ct),
            UpdatedAt = row?.Source == SettingSource.Saved ? row.UpdatedAt : null, UpdatedBy = row?.Source == SettingSource.Saved ? row.UpdatedBy : null
        };
    }

    public async Task<PublicAddressTestDto> TestAsync(string? url, CancellationToken ct)
    {
        if (PublicAddressRules.Error(url) is { } error)
            throw ApiException.Validation(error);
        // Typed address: a name resolving to the loopback, a link-local address or the metadata is refused before any connection, with a single
        // message whatever the state of the port.
        if (PublicAddressRules.Normalize(url) is { } typed)
            await urls.EnsureUrlsAllowedAsync([typed], ct);
        var target = PublicAddressRules.Normalize(url) ?? address.Url;
        if (target is null)
            throw ApiException.Validation(Messages.Error_PublicAddress_Absolute);

        var nonce = Issue();
        // Transport of the connectors (named client, set timeout, never a redirect); certificate: ConnectorHttp.CreatePinnedHandler.
        using var request = new HttpRequestMessage(HttpMethod.Get, PublicAddressRules.ProbeUrl(target, nonce));
        request.Options.Set(ConnectorHttp.OwnFingerprint, (await webCertificate.GetAsync(ct))?.Fingerprint);
        // One-off test: the connection will not be reused (the pinned certificate may change before the next test).
        request.Headers.ConnectionClose = true;
        try
        {
            var reply = await connectors.SendAsync(HttpClientName, SecuritySettings.PublicAddress.Label, new IntegrationSettings { Type = default, Url = target }, request, ct);
            var match = reply.Status == HttpStatusCode.OK ? Match(reply.Body) : null;
            var note = request.Options.TryGetValue(ConnectorHttp.CertificateVerdict, out var seen) && seen == ProbeCertificate.Own ? " " + Messages.PublicAddress_Test_OwnCertificate : "";
            return match is { } same
                ? new PublicAddressTestDto { Reached = true, SameInstance = same, Message = (same ? Messages.PublicAddress_Test_Same : Messages.PublicAddress_Test_Other) + note }
                : new PublicAddressTestDto { Reached = true, Message = Text.F(Messages.PublicAddress_Test_NotWilco, (int)reply.Status) };
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Adresse de l'application injoignable ({Url}) : {Error}", target, ex.Message);
            return new PublicAddressTestDto { Message = request.Options.TryGetValue(ConnectorHttp.CertificateVerdict, out var verdict) && PublicAddressRules.CertificateError(verdict, target) is { } tls ? tls : ex.Message };
        }
        finally
        {
            _Nonces.TryRemove(nonce, out _);
        }
    }

    /// <summary>Response to the challenge (<c>{"match":true}</c>), null if it is not {app}'s response.</summary>
    private static bool? Match(string body)
    {
        try
        {
            return JsonNode.Parse(body)?["match"]?.GetValue<bool>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public async Task<PublicAddressDto> SetAsync(string? url, AppUser user, CancellationToken ct)
    {
        if (PublicAddressRules.Error(url) is { } error)
            throw ApiException.Validation(error);
        var before = address.Url;
        var providers = await ReturnProvidersAsync(before, ct);
        if (PublicAddressRules.Normalize(url) is { } saved)
            await settings.SetAsync(SecuritySettings.PublicAddress.Key, saved, user, ct);
        else
            await settings.ResetAsync(SecuritySettings.PublicAddress.Key, user, ct);
        var after = address.Url;
        if (!string.Equals(before, after, StringComparison.Ordinal))
        {
            var toUpdate = PublicAddressRules.SameHost(before, after) ? [] : providers;
            await audit.LogAsync(user, AuditActions.PublicAddressChange, AuditEntityTypes.Setting, SecuritySettings.PublicAddress.Key, new AuditContext
            {
                EntityName = SecuritySettings.PublicAddress.Label,
                Detail = toUpdate.Count > 0
                    ? AuditDetail.Of(nameof(Messages.AuditText_PublicAddressChangeReturns), before ?? "—", after ?? "—", ObjectList.Block(toUpdate))
                    : AuditDetail.Of(nameof(Messages.AuditText_PublicAddressChange), before ?? "—", after ?? "—")
            });
        }

        return await GetAsync(ct);
    }

    public bool Answer(string nonce)
    {
        var now = time.GetUtcNow();
        foreach (var stale in _Nonces.Where(n => n.Value < now).Select(n => n.Key).ToList())
            _Nonces.TryRemove(stale, out _);
        return PublicAddressRules.IsNonce(nonce) && _Nonces.TryRemove(nonce, out var until) && until >= now;
    }

    private string Issue()
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _Nonces[nonce] = time.GetUtcNow() + NonceLifetime;
        return nonce;
    }

    /// <summary>Active connections whose return address (registered with the provider) is on this address: "Name (return address)".</summary>
    private async Task<IReadOnlyList<string>> ReturnProvidersAsync(string? url, CancellationToken ct)
    {
        if (url is null)
            return [];
        try
        {
            return [.. (await signIns.ProvidersAsync(ct)).Select(p => $"{p.SourceLabel} ({url.TrimEnd('/')}{p.ReturnPath})")];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Connexions illisibles pour la fenêtre de l'adresse de l'application");
            return [];
        }
    }

}
