using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: Lab": Lab settings and quotas merged with the current values (a field not given keeps its value, like the screen
///     window that shows everything), VM lines of an environment template. Nothing is written here: the tools call the services of the
///     screen.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Fields of the Lab settings that the agent changes; a null field keeps the current value (empty text or 0 for a VLAN: removes the value).</summary>
    public sealed record LaboSettingsChanges
    {
        public string? DatacenterId { get; init; }
        public string? Pool { get; init; }
        public string? Storage { get; init; }
        public string? Bridge { get; init; }
        public int? VlanTag { get; init; }
        public bool? LinkedClone { get; init; }
        public int? ShutdownHour { get; init; }
        public int? NightlyResetHour { get; init; }
        public int? ReminderDays { get; init; }
        public int? GraceDays { get; init; }
        public string? AdminUser { get; init; }
        public int? ClusterRamMaxPercent { get; init; }
        public int? NodeRamMaxPercent { get; init; }
        public int? LaboRamMaxGb { get; init; }
        public int? LifetimeDays { get; init; }
        public int? ExtensionDays { get; init; }
        public int? MaxExtensions { get; init; }
        public bool? SnapshotWithRam { get; init; }
        public bool? ReminderTeams { get; init; }
        public bool? VlanPerEnvironment { get; init; }
        public int? VlanRangeStart { get; init; }
        public int? VlanRangeEnd { get; init; }
        public bool? GuacamoleEnabled { get; init; }
        public string? GuacamoleGroup { get; init; }
    }

    /// <summary>Settings to save: the current ones, and on top the fields given; empty text or VLAN 0 removes the value (storage, bridge, VLAN, range, group).</summary>
    public static LaboSettingsDto MergeLaboSettings(LaboSettingsDto current, LaboSettingsChanges changes)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(changes);
        return current with
        {
            DatacenterId = changes.DatacenterId?.Trim() ?? current.DatacenterId,
            Pool = changes.Pool?.Trim() ?? current.Pool,
            Storage = changes.Storage is null ? current.Storage : NullIfBlank(changes.Storage),
            Bridge = changes.Bridge is null ? current.Bridge : NullIfBlank(changes.Bridge),
            VlanTag = VlanOrKeep(changes.VlanTag, current.VlanTag),
            LinkedClone = changes.LinkedClone ?? current.LinkedClone,
            ShutdownHour = changes.ShutdownHour ?? current.ShutdownHour,
            NightlyResetHour = changes.NightlyResetHour ?? current.NightlyResetHour,
            ReminderDays = changes.ReminderDays ?? current.ReminderDays,
            GraceDays = changes.GraceDays ?? current.GraceDays,
            AdminUser = changes.AdminUser?.Trim() ?? current.AdminUser,
            ClusterRamMaxPercent = changes.ClusterRamMaxPercent ?? current.ClusterRamMaxPercent,
            NodeRamMaxPercent = changes.NodeRamMaxPercent ?? current.NodeRamMaxPercent,
            LaboRamMaxGb = changes.LaboRamMaxGb ?? current.LaboRamMaxGb,
            LifetimeDays = changes.LifetimeDays ?? current.LifetimeDays,
            ExtensionDays = changes.ExtensionDays ?? current.ExtensionDays,
            MaxExtensions = changes.MaxExtensions ?? current.MaxExtensions,
            SnapshotWithRam = changes.SnapshotWithRam ?? current.SnapshotWithRam,
            ReminderTeams = changes.ReminderTeams ?? current.ReminderTeams,
            VlanPerEnvironment = changes.VlanPerEnvironment ?? current.VlanPerEnvironment,
            VlanRangeStart = VlanOrKeep(changes.VlanRangeStart, current.VlanRangeStart),
            VlanRangeEnd = VlanOrKeep(changes.VlanRangeEnd, current.VlanRangeEnd),
            GuacamoleEnabled = changes.GuacamoleEnabled ?? current.GuacamoleEnabled,
            GuacamoleGroup = changes.GuacamoleGroup is null ? current.GuacamoleGroup : NullIfBlank(changes.GuacamoleGroup)
        };
    }

    /// <summary>Quotas to save: the ones read, with the quota of this role set (values not given: the ones read, defaults included); the other roles do not move.</summary>
    public static IReadOnlyList<LaboQuotaDto> MergeLaboQuota(IReadOnlyList<LaboQuotaDto> current, string profile, int? maxEnvironments, long? maxMemoryMb, int? maxDays)
    {
        ArgumentNullException.ThrowIfNull(current);
        var role = profile.Trim();
        var line = current.FirstOrDefault(q => string.Equals(q.Profile, role, StringComparison.Ordinal)) ?? new LaboQuotaDto { Profile = role };
        var set = line with
        {
            IsDefault = false, MaxEnvironments = maxEnvironments ?? line.MaxEnvironments, MaxMemoryMb = maxMemoryMb ?? line.MaxMemoryMb, MaxDays = maxDays ?? line.MaxDays
        };
        return [.. current.Where(q => !string.Equals(q.Profile, role, StringComparison.Ordinal)), set];
    }

    /// <summary>VMs of an environment template written "9000:serveur" (template, required role as on screen); null and the readable refusal if a line is unreadable.</summary>
    public static (IReadOnlyList<LaboModelVm>? Vms, string? Error) LaboModelVms(IEnumerable<string>? lines)
    {
        var list = new List<LaboModelVm>();
        foreach (var raw in lines ?? [])
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0)
                continue;
            var colon = text.IndexOf(':', StringComparison.Ordinal);
            var role = colon < 0 ? "" : text[(colon + 1)..].Trim();
            if (colon < 0 || role.Length == 0 || !int.TryParse(text[..colon].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
                return (null, string.Format(C, Messages.Mcp_EcrLabo_ModelVmInvalid, text));
            list.Add(new LaboModelVm { TemplateVmId = vmId, Role = role });
        }

        return (list, null);
    }

    private static int? VlanOrKeep(int? given, int? current) => given is { } n ? (n == 0 ? null : n) : current;

    private static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
