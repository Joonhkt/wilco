using System.Collections.Concurrent;
using System.Globalization;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Read of a node's non-Ceph storage through the maintenance SSH key ("disk-io", read-only: neither arming nor audit).</summary>
internal interface IStorageIoReader
{
    /// <summary>
    ///     ZFS pools and disks of the node over <paramref name="seconds" /> seconds (zpool iostat, iostat -x); null when the key cannot
    ///     read it (never tried on this node, script older than 28, connection or command failed). Nothing is installed on the node.
    /// </summary>
    Task<StorageIoReading?> ReadAsync(DatacenterRecord datacenter, string node, int seconds, CancellationToken ct);
}

internal sealed class StorageIoReader(NodeSshService ssh, ISettingsService settings, TimeProvider time) : IStorageIoReader
{
    /// <summary>Enrolled nodes of a datacenter and their script version, kept for this time: not a database query on every reading.</summary>
    private static readonly TimeSpan _JoinedFor = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyDictionary<string, int?> Joined)> _Joined = new(StringComparer.Ordinal);

    public async Task<StorageIoReading?> ReadAsync(DatacenterRecord datacenter, string node, int seconds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var now = time.GetUtcNow();
        if (!_Joined.TryGetValue(datacenter.Id, out var known) || now - known.At > _JoinedFor)
        {
            known = (now, await ssh.JoinedAsync(datacenter.Id, ct));
            _Joined[datacenter.Id] = known;
        }

        // Never the first contact with a node, and never before its script knows the command: nothing to read, silently.
        if (!known.Joined.TryGetValue(node, out var version) || version is not { } v || v < NodeSshRules.StorageIoSince)
            return null;

        // Timeout: the measurement, the connection, and some margin; beyond that the read is abandoned (the Proxmox reading never waits for it).
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds + Math.Max(1, settings.GetInteger(MaintenanceSettings.SshConnectSeconds)) + 15));
        var argument = seconds.ToString(CultureInfo.InvariantCulture);
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.DiskIo, AppUser.System, static _ => Task.CompletedTask, limit.Token, argument);
        return run.Success ? StorageIoParser.Parse(run.Output) : null;
    }
}
