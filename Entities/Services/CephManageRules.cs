using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Ceph page (pure core, tested): Ceph log once read, "Edit the pool" (changed fields only, audit, alert
///     when the copies go down), and the refusals to "Destroy" a pool or a CephFS (system pool, pool of a CephFS, VMs on it, remaining
///     storage, name typed wrong). Nothing is written here.
/// </summary>
public static partial class CephManageRules
{
    /// <summary>Autoscaler modes offered.</summary>
    public static IReadOnlyList<string> AutoscaleModes { get; } = ["on", "warn", "off"];

    /// <summary>
    ///     Lines of GET /nodes/{node}/ceph/log ([{ n, t }]): "2026-11-11T09:12:03.123+0100 mon.pve1 (mon.0) 123 : cluster [WRN] texte";
    ///     DBG ones (pgmap…) left out, the <paramref name="max" /> most recent, most recent first. A line in another format: its raw
    ///     text as INF.
    /// </summary>
    public static IReadOnlyList<CephLogLineDto> ParseLog(JsonElement list, int max)
    {
        if (list.ValueKind != JsonValueKind.Array)
            return [];
        var lines = new List<CephLogLineDto>();
        foreach (var item in list.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()
                : item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(text))
                continue;
            if (LogRegex().Match(text) is { Success: true } m)
            {
                if (m.Groups["level"].Value == "DBG")
                    continue;
                lines.Add(new CephLogLineDto
                {
                    // Ceph writes the offset without a colon ("+0100"): put back into ISO format before parsing.
                    At = DateTimeOffset.TryParse(OffsetRegex().Replace(m.Groups["at"].Value, "$1:$2"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                        ? at : null,
                    Level = m.Groups["level"].Value, Source = m.Groups["source"].Value, Text = m.Groups["text"].Value.Trim()
                });
            }
            else
            {
                lines.Add(new CephLogLineDto { Text = text.Trim() });
            }
        }

        // File order not always chronological (several monitors, clocks out of sync): stable sort by date, most recent first;
        // a line without a date keeps that of the line before it.
        var last = DateTimeOffset.MinValue;
        var keyed = lines.Select((line, index) =>
        {
            last = line.At ?? last;
            return (Line: line, At: last, Index: index);
        }).ToList();
        return [.. keyed.OrderByDescending(k => k.At).ThenByDescending(k => k.Index).Take(Math.Max(1, max)).Select(k => k.Line)];
    }

    /// <summary>"Edit the pool" invalid (null: valid): copies from 1 to 7, minimum between 1 and the copies, ratio from 0 to 1, known mode, one change.</summary>
    /// <summary>Rule of another type than the pool (erasure for a replicated pool, or the reverse): refusal; rule unknown to the map: null.</summary>
    public static string? RuleTypeError(string? poolType, CephCrushRuleDto? rule) =>
        rule is null || (rule.Type == CephCrushTypes.Erasure) == (poolType == CephCrushTypes.Erasure) ? null : F(Messages.CephCrush_WrongType, rule.Name);

    public static string? EditError(CephPoolEditRequest request, CephPoolDto current)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(current);
        if (request.Size is < 1 or > 7)
            return Messages.CephPoolEdit_Size;
        if (ProxmoxValidator.CephMinCopies(request.MinSize, request.Size) is { } min)
            return min;
        // Minimum above the copies there are today: the pool would stop until Ceph has made the others.
        if (current.Size > 0 && request.MinSize > current.Size)
            return CephHealthFixRules.MinAboveCopies(current, request.MinSize);
        // Minimum to write raised to the number of copies: the slightest failure would freeze writes (a single copy: warned, allowed).
        if (request.Size >= 2 && request.MinSize >= request.Size && (request.MinSize != current.MinSize || request.Size != current.Size))
            return F(Messages.CephPoolEdit_MinIsSize, request.Size, request.Size - 1);
        if (request.TargetRatio is { } ratio && (double.IsNaN(ratio) || ratio is < 0 or > 1))
            return Messages.CephPoolEdit_Ratio;
        if (!AutoscaleModes.Contains(request.Autoscale, StringComparer.Ordinal))
            return Messages.CephPoolEdit_Autoscale;
        if (request.CrushRule is not null && !ProxmoxValidator.IsCrushName(request.CrushRule))
            return Messages.CephCreate_Rule;
        return Form(request, current).Count == 0 ? Messages.CephPoolEdit_Nothing : null;
    }

    /// <summary>
    ///     Form of PUT /nodes/{node}/ceph/pool/{name}: only what changes (ratio 0: removed). When size changes, min_size is sent
    ///     too, after it: Proxmox resets min_size to the Ceph default as soon as size is set.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(CephPoolEditRequest request, CephPoolDto current)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(current);
        var form = new List<KeyValuePair<string, string?>>();
        if (request.Size != current.Size)
            form.Add(new("size", request.Size.ToString(CultureInfo.InvariantCulture)));
        if (request.MinSize != current.MinSize || request.Size != current.Size)
            form.Add(new("min_size", request.MinSize.ToString(CultureInfo.InvariantCulture)));
        var ratio = Math.Round(request.TargetRatio ?? 0, 3);
        if (Math.Abs(ratio - Math.Round(current.TargetRatio ?? 0, 3)) > 0.0001)
            form.Add(new("target_size_ratio", ratio.ToString("0.###", CultureInfo.InvariantCulture)));
        if (!string.Equals(request.Autoscale, current.Autoscale, StringComparison.Ordinal))
            form.Add(new("pg_autoscale_mode", request.Autoscale));
        if (request.CrushRule is { } rule && rule != current.CrushRule)
            form.Add(new("crush_rule", rule));
        return form;
    }

    /// <summary>What changes, for the audit and the title ("size 3 → 2, pg_autoscale_mode warn → on").</summary>
    public static string Describe(CephPoolEditRequest request, CephPoolDto current)
    {
        string Old(string key) => key switch
        {
            "size" => current.Size.ToString(CultureInfo.InvariantCulture),
            "min_size" => current.MinSize.ToString(CultureInfo.InvariantCulture),
            "target_size_ratio" => (current.TargetRatio ?? 0).ToString("0.###", CultureInfo.InvariantCulture),
            "crush_rule" => current.CrushRule ?? "—",
            _ => current.Autoscale ?? "—"
        };
        return string.Join(", ", Form(request, current).Where(p => Old(p.Key) != p.Value).Select(p => $"{p.Key} {Old(p.Key)} → {p.Value}"));
    }

    /// <summary>The copies go down: less fault tolerance (window alert).</summary>
    public static bool LowersCopies(CephPoolEditRequest request, CephPoolDto current) =>
        request.Size < current.Size || request.MinSize < current.MinSize;

    /// <summary>
    ///     Refusal to destroy the pool (null: allowed): system pool, pool of a CephFS (destroy the CephFS), not found, or VMs that have a
    ///     disk on one of its storages.
    /// </summary>
    public static string? PoolRefusal(string name, CephPoolDto? pool, IReadOnlyCollection<string> fileSystemPools, IReadOnlyList<string> vms)
    {
        ArgumentNullException.ThrowIfNull(fileSystemPools);
        ArgumentNullException.ThrowIfNull(vms);
        if (pool is null)
            return F(Messages.CephDestroy_Unknown, name);
        if (pool.System || name.StartsWith('.'))
            return F(Messages.CephDestroy_System, name);
        if (fileSystemPools.Contains(name, StringComparer.Ordinal))
            return F(Messages.CephDestroy_FsPool, name);
        return vms.Count == 0 ? null
            : F(vms.Count == 1 ? Messages.CephDestroy_UsedOne : Messages.CephDestroy_Used, name, vms.Count.ToString(CultureInfo.CurrentCulture), ObjectList.Block(vms.Take(3)));
    }

    /// <summary>Refusal to destroy the CephFS (null: allowed): a storage still declares it, or another CephFS shares the metadata servers.</summary>
    public static string? FsRefusal(string name, IReadOnlyList<string> storages, int otherFileSystems)
    {
        ArgumentNullException.ThrowIfNull(storages);
        if (storages.Count > 0)
            return F(Messages.CephDestroy_FsStorage, name, ObjectList.Block(storages));
        return otherFileSystems > 0 ? F(Messages.CephDestroy_FsShared, name) : null;
    }

    /// <summary>
    ///     Does this storage of another datacenter (GET /storage) use the pool or the CephFS from outside? Only an external storage can
    ///     ("monhost": monitors of another cluster). In doubt, yes: monitors written as names, addresses of this Ceph unknown, CephFS not named.
    /// </summary>
    public static bool UsesFromOutside(IReadOnlyDictionary<string, string> storage, string name, bool fileSystem, IReadOnlyCollection<string?> monitors)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(monitors);
        var type = storage.GetValueOrDefault("type");
        var uses = fileSystem
            ? type == "cephfs" && (storage.GetValueOrDefault("fs-name") ?? name) == name
            : type == "rbd" && ((storage.GetValueOrDefault("pool") ?? "rbd") == name || storage.GetValueOrDefault("data-pool") == name);
        if (!uses || string.IsNullOrWhiteSpace(storage.GetValueOrDefault("monhost")))
            return false;
        var known = monitors.OfType<string>().Select(MonitorAddress).OfType<IPAddress>().ToHashSet();
        var declared = storage["monhost"].Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(MonitorAddress).ToList();
        return known.Count == 0 || declared.Any(address => address is null || known.Contains(address));
    }

    /// <summary>Address of a monitor as Ceph or a storage writes it ("192.0.2.11", "192.0.2.11:6789/0", "[v2:[2001:db8::1]:3300/0"); null for a name.</summary>
    private static IPAddress? MonitorAddress(string written)
    {
        var text = written.Trim().TrimStart('[');
        if (text.StartsWith("v1:", StringComparison.Ordinal) || text.StartsWith("v2:", StringComparison.Ordinal))
            text = text[3..].TrimStart('[');
        text = text.Split('/')[0];
        var host = text.Contains(']', StringComparison.Ordinal) ? text.Split(']')[0] : text.Count(c => c == ':') == 1 ? text.Split(':')[0] : text;
        return IPAddress.TryParse(host, out var address) ? address : null;
    }

    /// <summary>Refusal because of the other datacenters (null: allowed): their storages on this pool or CephFS, or those that cannot be read.</summary>
    public static string? OutsideRefusal(string name, IReadOnlyList<string> users, IReadOnlyList<string> unread)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(unread);
        if (users.Count > 0)
            return F(Messages.CephDestroy_OtherDatacenter, name, ObjectList.Block(users));
        return unread.Count > 0 ? F(Messages.CephDestroy_OtherUnread, name, ObjectList.Block(unread)) : null;
    }

    /// <summary>Would the destruction take more with it than what was confirmed (storage or pool appeared since)?</summary>
    public static bool Grown(CephDestroyPlanDto confirmed, CephDestroyPlanDto now)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentNullException.ThrowIfNull(now);
        return now.Storages.Except(confirmed.Storages, StringComparer.Ordinal).Any() || now.Pools.Except(confirmed.Pools, StringComparer.Ordinal).Any();
    }

    /// <summary>Destruction over without having withdrawn "destruction allowed" (usually cut by an API restart): the step that allows it had started.</summary>
    public static bool LeftAllowed(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Tool is ToolIds.CephPoolDestroy or ToolIds.CephFsDestroy && job.IsFinished
               && LanguageScope.InAnyLanguage(() => job.Steps.Any(s => s.Label == Messages.CephDestroy_AllowStep && Started(s)))
               && !LanguageScope.InAnyLanguage(() => job.Steps.Any(s => s.Label == Messages.CephDestroy_DisallowStep && s.State == JobState.Ok));
    }

    /// <summary>Metadata servers that this finished destruction stopped and did not start again.</summary>
    public static IReadOnlyList<string> LeftStopped(JobDto job, IEnumerable<string> servers)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(servers);
        return job.Tool != ToolIds.CephFsDestroy || !job.IsFinished ? [] :
        [
            .. servers.Where(mds => LanguageScope.InAnyLanguage(() => job.Steps.Any(s => s.Label == F(Messages.CephDestroy_MdsStep, mds) && Started(s)))
                                    && !LanguageScope.InAnyLanguage(() => job.Steps.Any(s => s.Label == F(Messages.CephDestroy_MdsBackStep, mds) && s.State == JobState.Ok)))
        ];
    }

    /// <summary>Is this job the destruction of this CephFS?</summary>
    public static bool Destroys(JobDto job, string fileSystem)
    {
        ArgumentNullException.ThrowIfNull(job);
        return LanguageScope.InAnyLanguage(() => job.Steps.Any(s => s.Label == F(Messages.CephDestroy_FsStep, fileSystem)));
    }

    private static bool Started(JobStepDto step) => step.State is not (JobState.Pending or JobState.Skipped);

    /// <summary>Destruction refused (null: allowed): reason from the plan, name typed wrong, or pool that still has a storage without "remove it too".</summary>
    public static string? Refusal(CephDestroyPlanDto plan, CephDestroyRequest request)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);
        if (plan.Refusal is { } refusal)
            return refusal;
        if (!string.Equals(request.Confirm.Trim(), plan.Name, StringComparison.Ordinal))
            return F(Messages.CephDestroy_Confirm, plan.Name);
        return !plan.FileSystem && plan.Storages.Count > 0 && !request.RemoveStorages ? F(Messages.CephDestroy_RemoveStorages, ObjectList.Block(plan.Storages)) : null;
    }

    [GeneratedRegex(@"^(?<at>\S+)\s+(?<source>\S+)\s+\([^)]*\)\s+\d+\s*:\s*\S+\s+\[(?<level>DBG|INF|WRN|ERR|SEC)\]\s*(?<text>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex LogRegex();

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex OffsetRegex();
}
