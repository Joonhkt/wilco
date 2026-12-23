using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Devices, tunnels and VLANs of the Network report, kept in the database (requests already validated by the service).</summary>
public interface INetworkStore
{
    Task<IReadOnlyList<NetworkDeviceDto>> GetDevicesAsync(CancellationToken ct);

    /// <summary>Creates (<paramref name="id" /> null) or replaces a device; null if the device to replace does not exist.</summary>
    Task<NetworkDeviceDto?> SaveDeviceAsync(string? id, NetworkDeviceRequest request, string by, CancellationToken ct);

    Task<NetworkDeviceDto?> DeleteDeviceAsync(string id, CancellationToken ct);

    Task<IReadOnlyList<NetworkTunnelRecordDto>> GetTunnelsAsync(CancellationToken ct);
    Task<NetworkTunnelRecordDto?> SaveTunnelAsync(string? id, NetworkTunnelRequest request, string by, CancellationToken ct);
    Task<NetworkTunnelRecordDto?> DeleteTunnelAsync(string id, CancellationToken ct);

    Task<IReadOnlyList<NetworkVlanSettingDto>> GetVlansAsync(CancellationToken ct);

    /// <summary>Name and colour of a VLAN; both empty: the row is forgotten (back to the default name and colour).</summary>
    Task<NetworkVlanSettingDto> SaveVlanAsync(string datacenterId, int tag, NetworkVlanRequest request, CancellationToken ct);
}

internal sealed class NetworkStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : INetworkStore
{
    public async Task<IReadOnlyList<NetworkDeviceDto>> GetDevicesAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkDevices.AsNoTracking().ToListAsync(ct)).Select(ToDto).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<NetworkDeviceDto?> SaveDeviceAsync(string? id, NetworkDeviceRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is null ? null : await db.NetworkDevices.FindAsync([id], ct);
        if (id is not null && row is null)
            return null;
        if (row is null)
        {
            row = new NetworkDeviceRow { Id = Guid.NewGuid().ToString("N"), Name = "", Ip = "", Role = "" };
            db.NetworkDevices.Add(row);
        }

        row.Name = request.Name.Trim();
        row.Ip = NetworkAddress.Ip(request.Ip)!.ToString();
        row.Role = request.Role.ToString();
        row.Description = TextRules.NullIfBlank(request.Description);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = by;
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<NetworkDeviceDto?> DeleteDeviceAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NetworkDevices.FindAsync([id], ct);
        if (row is null)
            return null;
        db.NetworkDevices.Remove(row);
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<IReadOnlyList<NetworkTunnelRecordDto>> GetTunnelsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkTunnels.AsNoTracking().ToListAsync(ct)).Select(ToDto).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<NetworkTunnelRecordDto?> SaveTunnelAsync(string? id, NetworkTunnelRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is null ? null : await db.NetworkTunnels.FindAsync([id], ct);
        if (id is not null && row is null)
            return null;
        if (row is null)
        {
            row = new NetworkTunnelRow { Id = Guid.NewGuid().ToString("N"), Name = "", EndpointA = "", EndpointB = "" };
            db.NetworkTunnels.Add(row);
        }

        row.Name = request.Name.Trim();
        row.EndpointA = request.EndpointA.Trim();
        row.EndpointB = request.EndpointB.Trim();
        row.NetworksA = string.Join(", ", NetworkAddress.Split(request.NetworksA));
        row.NetworksB = string.Join(", ", NetworkAddress.Split(request.NetworksB));
        row.Notes = TextRules.NullIfBlank(request.Notes);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = by;
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<NetworkTunnelRecordDto?> DeleteTunnelAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NetworkTunnels.FindAsync([id], ct);
        if (row is null)
            return null;
        db.NetworkTunnels.Remove(row);
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<IReadOnlyList<NetworkVlanSettingDto>> GetVlansAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkVlans.AsNoTracking().ToListAsync(ct)).Select(v => new NetworkVlanSettingDto(v.DatacenterId, v.Tag, v.Name, v.Color)).ToList();
    }

    public async Task<NetworkVlanSettingDto> SaveVlanAsync(string datacenterId, int tag, NetworkVlanRequest request, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NetworkVlans.FindAsync([datacenterId, tag], ct);
        var (name, color) = (TextRules.NullIfBlank(request.Name), TextRules.NullIfBlank(request.Color)?.ToUpperInvariant());
        if (name is null && color is null)
        {
            if (row is not null)
                db.NetworkVlans.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new NetworkVlanRow { DatacenterId = datacenterId, Tag = tag };
                db.NetworkVlans.Add(row);
            }

            (row.Name, row.Color) = (name, color);
        }

        await db.SaveChangesAsync(ct);
        return new NetworkVlanSettingDto(datacenterId, tag, name, color);
    }


    private static NetworkDeviceDto ToDto(NetworkDeviceRow row) => new()
    {
        Id = row.Id, Name = row.Name, Ip = row.Ip, Role = Enum.TryParse<NetworkDeviceRole>(row.Role, out var role) ? role : NetworkDeviceRole.Gateway,
        Description = row.Description, UpdatedAt = row.UpdatedAt
    };

    private static NetworkTunnelRecordDto ToDto(NetworkTunnelRow row) => new()
    {
        Id = row.Id, Name = row.Name, EndpointA = row.EndpointA, EndpointB = row.EndpointB, NetworksA = NetworkAddress.Split(row.NetworksA),
        NetworksB = NetworkAddress.Split(row.NetworksB), Notes = row.Notes, UpdatedAt = row.UpdatedAt
    };
}
