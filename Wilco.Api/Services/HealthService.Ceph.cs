using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Ceph checks of the Health page (rules and thresholds described in docs/sante.md).</summary>
internal sealed partial class HealthService
{
    /// <summary>Detail lines of a Ceph alert taken by default (default value of the setting).</summary>
    private static int DefaultCephDetailLines => (int)SettingRules.AsInteger(HealthSettings.CephMaxDetailLines, HealthSettings.CephMaxDetailLines.Default);

    /// <summary>One "Checks not done" line per part of Ceph not read (pools, OSD tree…).</summary>
    internal static IReadOnlyList<LocalText> CephUnreadSkipped(string datacenter, CephOverviewDto ceph)
    {
        ArgumentNullException.ThrowIfNull(ceph);
        return ceph.Unread.Select(part => LocalText.Format(() => Messages.Ceph_Health_Skipped, datacenter, part)).ToList();
    }

    private async Task CheckCephAsync(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        var snapshot = await CephReader.ReadAsync(clients.CreateReader(dc), nodes, CephParts.All, ct);
        if (cephQuotas is not null)
            snapshot = await cephQuotas.WithQuotasAsync(dc, snapshot, ct);
        var ceph = CephOverviewBuilder.Build(dc.ToRef(), snapshot, time.GetUtcNow());
        // Stable latency (median with the last background readings), the same as the Ceph page: an isolated peak no longer makes "6 slow OSDs".
        if (cephLatency is not null)
            ceph = cephLatency.WithSteadyLatency(ceph, time.GetUtcNow());
        if (ceph.Error is not null)
        {
            skipped.Add(LocalText.Format(() => Messages.Ceph_Health_Skipped, dc.Name, snapshot.ErrorText ?? ceph.Error));
            return;
        }

        // Parts not read (pools, OSD tree, flags, CRUSH map): their checks are not done, never a silent green.
        skipped.AddRange(CephUnreadSkipped(dc.Name, ceph));

        // Capacity thresholds read at each check (public settings, shared with the color of the Ceph page).
        var thresholds = CephCapacityThresholds.From(settings.GetInteger);
        var detailLines = (int)settings.GetInteger(HealthSettings.CephMaxDetailLines);
        // Same latency threshold as the Ceph page ("Slow OSD latency"): a slow OSD shows there, it must show here too.
        var slowOsdMs = settings.GetInteger(FicheDatacenterSettings.CephSlowOsdMs);
        var quotaWarning = settings.GetInteger(CephSettings.PoolQuotaWarningPercent) / 100.0;
        // noout set: the last "CephFlag" audit line says when and by which maintenance; unreadable log: the item stays without that line.
        NooutOrigin? nooutOrigin = null;
        if (auditLog is not null && ceph.Flags.Any(f => f.Name == "noout"))
        {
            try
            {
                var page = await auditLog.QueryAsync(new AuditQuery { Action = AuditActions.CephFlag, DatacenterId = dc.Id, PageSize = 20 }, ct);
                nooutOrigin = NooutOriginOf(page.Items);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Santé Ceph de {Datacenter} : journal d'audit illisible, origine de noout non dite", dc.Name);
            }
        }

        // Since when: the audit line that set it, otherwise the first time Health saw it (noout set outside the application).
        var now = time.GetUtcNow();
        DateTimeOffset? nooutSince = null;
        if (ceph.Flags.Any(f => f.Name == "noout"))
            nooutSince = nooutOrigin?.At ?? _NooutSeen.GetOrAdd(dc.Id, now);
        else
            _NooutSeen.TryRemove(dc.Id, out _);
        var nooutMaxHours = settings.GetInteger(HealthSettings.CephNooutMaxHours);
        LogSitesUnread(dc, ceph);
        AddAll(add, () => CephFindings(ceph, AppLinks.Ceph(dc.Id), thresholds, detailLines, slowOsdMs, quotaWarning, nooutOrigin,
            NooutTooOld(nooutSince, now, nooutMaxHours) ? nooutMaxHours : null));
        if (settings.GetBoolean(HealthSettings.CephNetworkEncryptionEnabled))
            AddAll(add, () => CephNetworkFinding(dc, ceph) is { } finding ? [finding] : []);
    }

    /// <summary>Datacenters of which a pool rule could not be read down to the sites (log written once: no alert on missing data).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _SitesUnread = new(StringComparer.Ordinal);

    private void LogSitesUnread(DatacenterRecord dc, CephOverviewDto ceph)
    {
        if (CephSiteRules.SiteCount(ceph.Hosts) < 2)
            return;
        var unread = ceph.Pools.Where(p => p.Type != "erasure" && p.SpreadsSites is null).Select(p => p.Name).ToList();
        if (unread.Count > 0 && _SitesUnread.TryAdd(dc.Id, 0))
            logger.LogWarning("Santé Ceph de {Datacenter} : règle CRUSH illisible jusqu'aux sites pour {Pools}, pas d'alerte « même site »", dc.Name,
                string.Join(", ", unread));
    }

    /// <summary>First time Health saw noout set, per datacenter (noout set outside the application: no audit line).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _NooutSeen = new(StringComparer.Ordinal);

    /// <summary>noout set for more than <paramref name="maxHours" /> hours (pure core); unknown date: no.</summary>
    internal static bool NooutTooOld(DateTimeOffset? since, DateTimeOffset now, long maxHours) =>
        since is { } at && now - at > TimeSpan.FromHours(Math.Max(1, maxHours));

    private static string NooutSince(NooutOrigin origin) => string.Format(CultureInfo.CurrentCulture,
        origin.MaintenanceNode is null ? Messages.Ceph_Health_NooutAt : Messages.Ceph_Health_NooutBy,
        DisplayFormat.DateTimeMinutes(origin.At), origin.MaintenanceNode);

    /// <summary>When noout was set, and for which maintenance (node); the node is null if the action does not come from a maintenance.</summary>
    internal sealed record NooutOrigin(DateTimeOffset At, string? MaintenanceNode);

    /// <summary>
    ///     Origin of noout (pure core): among the "CephFlag" audit lines (recent first), the last successful one that mentions noout; it only
    ///     counts if it set it ("noout = 1"). Set by a maintenance: the node ("AuditText_Maint_Noout" piece). Never the person's account
    ///     (an identifier of another account is not shown).
    /// </summary>
    internal static NooutOrigin? NooutOriginOf(IEnumerable<AuditEntryDto> entries)
    {
        foreach (var entry in entries.Where(e => e.Success && e.Action == AuditActions.CephFlag))
        {
            var match = NooutValue().Match(entry.Details ?? "");
            if (!match.Success)
                continue;
            if (match.Groups[1].Value != "1")
                return null;
            string? node = null;
            if (AuditDetail.FromJson(entry.DetailParts)?.Parts.FirstOrDefault(p => p.Key == nameof(Messages.AuditText_Maint_Noout)) is { Args: { Count: > 1 } args })
                node = args[1].ToString();
            return new NooutOrigin(entry.Timestamp, node);
        }

        return null;
    }

    [GeneratedRegex(@"noout = ([01])", RegexOptions.CultureInvariant)]
    private static partial Regex NooutValue();

    /// <summary>
    ///     Badges of a Ceph alert that cites nodes: clock skew, one monitor "mon.pve2" per line, leading to the page of its node
    ///     (the "Update the time" action opens the NTP dialog there). The other alerts have none.
    /// </summary>
    internal static IReadOnlyList<HealthItemDto> CheckItems(string datacenterId, CephCheckDto check) =>
        check.Code == "MON_CLOCK_SKEW"
            ? [.. CephHealthFixRules.MonitorNames(check.Details).Select(n => new HealthItemDto { Label = n, Link = AppLinks.Node(datacenterId, n) })]
            : [];

    /// <summary>
    ///     Ceph health rules (pure core):
    ///     <list type="bullet">
    ///         <item>OSD stopped (down, destroyed) or out (out): critical; replaces the OSD_DOWN / OSD_HOST_DOWN alerts of Ceph;</item>
    ///         <item>noout flag: information (maintenance); other flags: warning; replace the OSDMAP_FLAGS alert;</item>
    ///         <item>every other active check (not muted): title = Ceph message, detail = its lines, warning in
    ///         HEALTH_WARN, critical in HEALTH_ERR;</item>
    ///         <item>raw capacity at the warning threshold (75 % by default): warning; at the critical threshold (85 %): critical
    ///         (<c>sante.seuils.ceph-*</c> settings, without given thresholds: their default values);</item>
    ///         <item>at least 2 sites (datacenter buckets) and a replicated pool whose rule does not spread across them: warning per pool
    ///         (<see cref="CephSiteRules.NeedsSpread" />).</item>
    ///     </list>
    ///     <paramref name="maxDetailLines" />: detail lines taken per alert ("sante.limites.ceph-details" setting, its default
    ///     without a given value).
    /// </summary>
    internal static IReadOnlyList<HealthFindingDto> CephFindings(CephOverviewDto ceph, string link, CephCapacityThresholds? thresholds = null,
        int? maxDetailLines = null, double? slowOsdMs = null, double quotaWarning = 0.8, NooutOrigin? nooutOrigin = null, long? nooutOldHours = null)
    {
        thresholds ??= CephCapacityThresholds.Default;
        var detailLines = Math.Max(1, maxDetailLines ?? DefaultCephDetailLines);
        var findings = new List<HealthFindingDto>();
        if (!ceph.Available)
            return findings;

        void Add(string check, HealthSeverity severity, string title, string? detail = null, IReadOnlyList<HealthItemDto>? items = null) =>
            findings.Add(new HealthFindingDto
            {
                Severity = severity, Category = Messages.Sante_Category_Ceph, Title = title, Detail = detail, DatacenterName = ceph.Datacenter.Name, Link = link,
                Items = items ?? [], Check = check
            });

        var active = ceph.Checks.Where(c => !c.Muted).ToList();

        // OSD out of service: Ceph only classes it as a warning, but the data then no longer has all its copies.
        var osds = ceph.Hosts.SelectMany(h => h.Osds).ToList();
        var stopped = osds.Where(o => o.Status is "down" or "destroyed" || !o.In).ToList();
        var down = Math.Max(ceph.Osds.Down, osds.Count(o => o.Status is "down" or "destroyed"));
        var @out = Math.Max(ceph.Osds.Out, osds.Count(o => !o.In));
        var osdFinding = down > 0 || @out > 0;
        if (osdFinding)
        {
            Add(HealthCheckIds.CephOsd, HealthSeverity.Critical, string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_OsdDown, down, @out), Messages.Ceph_Health_OsdDownDetail,
                stopped.Select(o => new HealthItemDto { Label = o.Host is null ? o.Name : $"{o.Name} ({o.Host})", Link = link, Note = OsdState(o) }).ToList());
        }

        var flags = ceph.Flags.Select(f => f.Name).ToList();
        // Left set too long: a warning with "Remove", instead of the information.
        if (flags.Contains("noout") && nooutOldHours is { } oldHours)
            Add(HealthCheckIds.CephNooutOld, HealthSeverity.Warning, string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_NooutOld, oldHours),
                nooutOrigin is null ? Messages.Ceph_Health_NooutDetail : $"{NooutSince(nooutOrigin)} {Messages.Ceph_Health_NooutDetail}");
        else if (flags.Contains("noout"))
            Add(HealthCheckIds.CephNoout, HealthSeverity.Info, Messages.Ceph_Health_Noout,
                nooutOrigin is null ? Messages.Ceph_Health_NooutDetail : $"{NooutSince(nooutOrigin)} {Messages.Ceph_Health_NooutDetail}");
        var others = flags.Where(f => f != "noout").ToList();
        if (others.Count > 0)
            Add(HealthCheckIds.CephFlags, HealthSeverity.Warning, string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_Flags, string.Join(", ", others)), Messages.Ceph_Health_FlagsDetail);

        foreach (var check in active)
        {
            if ((osdFinding && IsOsdDownCheck(check.Code)) || (check.Code == "OSDMAP_FLAGS" && flags.Count > 0))
                continue;
            // Short French title when the code is known; the Ceph message then moves to the head of the detail.
            var label = CephReportView.CheckLabel($"{check.Code} : {check.Message}");
            var known = label != $"{check.Code} : {check.Message}";
            var lines = DetailLines(check.Details, detailLines);
            Add(HealthCheckIds.CephCheck(check.Code), check.Severity == "HEALTH_ERR" ? HealthSeverity.Critical : HealthSeverity.Warning,
                string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_Check, known ? label : CephWords.Check(check.Code) is var words && words != check.Code ? Text.T(words) : check.Message, check.Code),
                known ? string.Join(" · ", new[] { check.Message, lines }.OfType<string>()) : lines, CheckItems(ceph.Datacenter.Id, check));
        }

        // OSDs slow by latency (threshold of the Ceph page): taken up here, the Ceph page showed them alone. When Ceph has
        // raised its own slow operations alert, it is already in the list above: no duplicate.
        if (slowOsdMs is > 0 && !active.Any(c => CephPageRules.IsSlowCheck(c.Code)))
        {
            var slow = osds.Where(o => CephPageRules.IsSlow(o, slowOsdMs.Value)).OrderByDescending(CephPageRules.Latency).ToList();
            if (slow.Count > 0)
            {
                Add(HealthCheckIds.CephSlowOsd, HealthSeverity.Warning,
                    string.Format(CultureInfo.CurrentCulture, slow.Count == 1 ? Messages.Ceph_Health_SlowOsd_One : Messages.Ceph_Health_SlowOsd, slow.Count,
                        slowOsdMs.Value.ToString("0", CultureInfo.CurrentCulture)),
                    Messages.Ceph_SlowOsd_Advice,
                    slow.Select(o => new HealthItemDto
                    {
                        Label = o.Host is null ? o.Name : $"{o.Name} ({o.Host})", Link = link, Note = CephPageRules.LatencyText(o)
                    }).ToList());
            }
        }

        // Degraded status without a readable check (old version): the status alone.
        if (ceph.Health is "HEALTH_WARN" or "HEALTH_ERR" && active.Count == 0)
        {
            Add(HealthCheckIds.CephStatus, ceph.Health == "HEALTH_ERR" ? HealthSeverity.Critical : HealthSeverity.Warning,
                string.Format(CultureInfo.CurrentCulture, Messages.Health_Ceph, ceph.Health));
        }

        var sites = CephSiteRules.SiteCount(ceph.Hosts);
        foreach (var pool in ceph.Pools.Where(p => CephSiteRules.NeedsSpread(p, sites)))
        {
            findings.Add(new HealthFindingDto
            {
                Severity = HealthSeverity.Warning, Category = Messages.Sante_Category_Ceph, DatacenterName = ceph.Datacenter.Name, Link = link,
                Title = string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_PoolSites, pool.Name),
                Detail = pool.SitesWhy is { } why
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_PoolSitesWhy, why)
                    : string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_PoolSitesDetail, sites, pool.CrushRule),
                Check = HealthCheckIds.CephPoolSites, Subject = pool.Name
            });
        }

        // Size quota of a pool at the threshold (80 % by default): warning; reached, writes to the pool are refused: critical.
        foreach (var pool in ceph.Pools.Where(p => !p.System))
        {
            var level = CephPoolRules.QuotaLevel(pool, quotaWarning);
            if (level == CephQuotaLevel.Ok || CephPoolRules.QuotaFraction(pool) is not { } used)
                continue;
            var raw = CephPoolRules.NetUsed(pool);
            findings.Add(new HealthFindingDto
            {
                Severity = level == CephQuotaLevel.Full ? HealthSeverity.Critical : HealthSeverity.Warning, Category = Messages.Sante_Category_Ceph,
                DatacenterName = ceph.Datacenter.Name, Link = link, Check = HealthCheckIds.CephPoolQuota, Subject = pool.Name,
                Title = string.Format(CultureInfo.CurrentCulture, level == CephQuotaLevel.Full ? Messages.Ceph_Health_QuotaFull : Messages.Ceph_Health_Quota, pool.Name,
                    DisplayFormat.Percent(Math.Min(used, 1))),
                Detail = string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_QuotaDetail, DisplayFormat.Bytes(raw), DisplayFormat.Bytes(pool.QuotaBytes ?? 0))
            });
        }

        if (ceph.Capacity is { } capacity && thresholds.Severity(capacity.UsedRatio) is { } capacitySeverity)
        {
            Add(HealthCheckIds.CephCapacity, capacitySeverity,
                string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_Capacity, DisplayFormat.Percent(capacity.UsedRatio)),
                string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_CapacityDetailThresholds, DisplayFormat.Bytes(capacity.Available),
                    DisplayFormat.Bytes(capacity.Total), Math.Round(thresholds.Warning * 100), Math.Round(thresholds.Critical * 100)));
        }

        return findings;
    }

    /// <summary>OSD_DOWN and its variants per CRUSH level (OSD_HOST_DOWN, OSD_ROOT_DOWN, OSD_RACK_DOWN...).</summary>
    private static bool IsOsdDownCheck(string code) =>
        code == "OSD_DOWN" || (code.StartsWith("OSD_", StringComparison.Ordinal) && code.EndsWith("_DOWN", StringComparison.Ordinal));

    private static string OsdState(CephOsdDto osd)
    {
        var states = new List<string>();
        if (osd.Status == "destroyed")
            states.Add(Messages.Ceph_Osd_Destroyed);
        else if (osd.Status == "down")
            states.Add(Messages.Ceph_Osd_Down);
        if (!osd.In)
            states.Add(Messages.Ceph_Osd_Out);
        return string.Join(", ", states);
    }

    private static string? DetailLines(IReadOnlyList<string> details, int max)
    {
        if (details.Count == 0)
            return null;
        var shown = string.Join(" · ", details.Take(max));
        return details.Count <= max
            ? shown
            : $"{shown} {string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Health_MoreLines, details.Count - max)}";
    }
}
