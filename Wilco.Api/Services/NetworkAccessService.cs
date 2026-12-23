using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface INetworkAccessService
{
    /// <summary>Saves the access of a firewall (<paramref name="id" /> null: new); a gateway has only one firewall; audited.</summary>
    Task<NetworkFirewallDto> SaveFirewallAsync(string? id, NetworkFirewallRequest request, AppUser user, CancellationToken ct);

    Task DeleteFirewallAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Reads the tunnels of a firewall right away (read-only, nothing is written to it) and keeps the reading for the report.</summary>
    Task<NetworkAccessTestDto> ReadFirewallAsync(string id, CancellationToken ct);

    Task<NetworkUnifiControllerDto> SaveUnifiAsync(string? id, NetworkUnifiRequest request, AppUser user, CancellationToken ct);
    Task DeleteUnifiAsync(string id, AppUser user, CancellationToken ct);
    Task<NetworkAccessTestDto> ReadUnifiAsync(string id, CancellationToken ct);
}

/// <summary>
///     Access to the firewalls and UniFi controllers of the Network report: validated input (two layers,
///     <see cref="NetworkAccessValidator" />),
///     secret encrypted and never returned (it only goes to the address where it was entered), audit of each save and deletion. No
///     write to a firewall or to UniFi: only reading is allowed.
/// </summary>
internal sealed class NetworkAccessService(
    INetworkAccessStore store,
    IFirewallTunnelReader firewalls,
    IUnifiReader unifi,
    IAuditService audit,
    NetworkApplianceHttp appliances,
    EndpointUrlRules urls) : INetworkAccessService
{
    public async Task<NetworkFirewallDto> SaveFirewallAsync(string? id, NetworkFirewallRequest request, AppUser user, CancellationToken ct)
    {
        var all = await store.GetFirewallsAsync(ct);
        var saved = id is null ? null : all.FirstOrDefault(f => f.Id == id) ?? throw ApiException.NotFound(Messages.Error_Network_FirewallNotFound);
        if (NetworkAccessValidator.Firewall(request, saved, appliances.AllowsLocalAddresses) is { } error)
            throw ApiException.Validation(error);
        var gateway = NetworkAddress.Ip(request.GatewayIp)!.ToString();
        if (all.FirstOrDefault(f => f.GatewayIp == gateway && f.Id != id) is { } taken)
            throw ApiException.Conflict(F(Messages.Error_Network_FirewallGatewayTaken, gateway, taken.Name));
        var result = await store.SaveFirewallAsync(id, request, user.Email, ct) ?? throw ApiException.NotFound(Messages.Error_Network_FirewallNotFound);
        await audit.LogAsync(user, id is null ? AuditActions.Create : AuditActions.Update, AuditEntityTypes.Network, $"pare-feu/{result.Id}",
            new AuditContext
            {
                EntityName = result.Name,
                Detail = AuditDetail.Verbatim($"{NetworkReport.FirewallKindText(result.Kind)} · {result.Mode} · {result.Address} · ")
                         + AuditDetail.Of(nameof(Messages.AuditText_Gateway), result.GatewayIp)
                         + (string.IsNullOrEmpty(request.Secret) ? null : AuditDetail.Verbatim(" · ") + AuditDetail.Of(nameof(Messages.AuditText_SecretReplaced)))
            });
        return result;
    }

    public async Task DeleteFirewallAsync(string id, AppUser user, CancellationToken ct)
    {
        var deleted = await store.DeleteFirewallAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Network_FirewallNotFound);
        firewalls.Forget(id);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Network, $"pare-feu/{id}",
            new AuditContext { EntityName = deleted.Name, Detail = AuditDetail.Verbatim($"{deleted.Address} · ") + AuditDetail.Of(nameof(Messages.AuditText_Gateway), deleted.GatewayIp) });
    }

    public async Task<NetworkAccessTestDto> ReadFirewallAsync(string id, CancellationToken ct)
    {
        var name = (await store.GetFirewallsAsync(ct)).FirstOrDefault(f => f.Id == id)?.Name ?? throw ApiException.NotFound(Messages.Error_Network_FirewallNotFound);
        var reading = await firewalls.ReadNowAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Network_FirewallNotFound);
        return reading.Error is { } error
            ? new NetworkAccessTestDto { Success = false, Message = error }
            : new NetworkAccessTestDto
            {
                Success = true, Message = F(Messages.Network_Firewall_TestOk, name, reading.Tunnels.Count, reading.Tunnels.Count(t => t.State == TunnelState.Up))
            };
    }

    public async Task<NetworkUnifiControllerDto> SaveUnifiAsync(string? id, NetworkUnifiRequest request, AppUser user, CancellationToken ct)
    {
        var saved = id is null ? null : (await store.GetUnifiAsync(ct)).FirstOrDefault(c => c.Id == id) ?? throw ApiException.NotFound(Messages.Error_Network_UnifiNotFound);
        if (NetworkAccessValidator.Unifi(request, saved, appliances.AllowsLocalAddresses) is { } error)
            throw ApiException.Validation(error);
        // Name that resolves to the loopback, a link-local or metadata: refused as soon as saved, like the written address.
        if (Uri.TryCreate(request.Url?.Trim(), UriKind.Absolute, out var url))
            await urls.EnsureHostAllowedAsync(url.Host, ct);
        var result = await store.SaveUnifiAsync(id, request, user.Email, ct) ?? throw ApiException.NotFound(Messages.Error_Network_UnifiNotFound);
        await audit.LogAsync(user, id is null ? AuditActions.Create : AuditActions.Update, AuditEntityTypes.Network, $"unifi/{result.Id}",
            new AuditContext
            {
                EntityName = result.Name,
                Detail = AuditDetail.Verbatim($"{result.Url} · ") + AuditDetail.Of(nameof(Messages.AuditText_Site), result.Site)
                         + (string.IsNullOrEmpty(request.ApiKey) ? null : AuditDetail.Verbatim(" · ") + AuditDetail.Of(nameof(Messages.AuditText_KeyReplaced)))
            });
        return result;
    }

    public async Task DeleteUnifiAsync(string id, AppUser user, CancellationToken ct)
    {
        var deleted = await store.DeleteUnifiAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Network_UnifiNotFound);
        unifi.Forget(id);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Network, $"unifi/{id}", new AuditContext { EntityName = deleted.Name, Detail = deleted.Url });
    }

    public async Task<NetworkAccessTestDto> ReadUnifiAsync(string id, CancellationToken ct)
    {
        var name = (await store.GetUnifiAsync(ct)).FirstOrDefault(c => c.Id == id)?.Name ?? throw ApiException.NotFound(Messages.Error_Network_UnifiNotFound);
        var reading = await unifi.ReadNowAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Network_UnifiNotFound);
        return reading.Error is { } error
            ? new NetworkAccessTestDto { Success = false, Message = error }
            : new NetworkAccessTestDto { Success = true, Message = F(Messages.Network_Unifi_TestOk, name, reading.Devices.Count, reading.Clients.Count) };
    }
}
