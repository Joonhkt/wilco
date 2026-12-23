using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: Infrastructure": short text of the readings of availability, cloud templates, HA and cluster options,
///     connections, datacenters, wilco status, rights of a host, ISO, links, pools and Proxmox alerts. One line per object,
///     "key: value", nothing secret.
/// </summary>
public static partial class InfraMcpRules
{

    private static string? LectFact(string label, object? value) =>
        value switch
        {
            null => null,
            string { Length: 0 } => null,
            _ => Words.Labeled(label, value)
        };

    private static string LectFacts(params string?[] parts) => string.Join(" · ", parts.Where(p => p is { Length: > 0 }));

    private static string LectYesNo(bool value) => value ? Messages.Mcp_Lect_Yes : Messages.Mcp_Lect_No;

    private static string LectAt(DateTimeOffset? value) => value is { } at ? DisplayFormat.DateTime(at) : Dash;

    private static string LectList(IEnumerable<string> items) => string.Join(", ", items) is { Length: > 0 } text ? text : Dash;

    private static string LectNumber(double value) => value.ToString("0.##", C);

    /// <summary>A title then the lines of the list ("No result." if it is empty, "And N more" beyond the limit).</summary>
    private static string LectHeaded<T>(string head, IReadOnlyCollection<T> items, Func<T, string> line, int limit) =>
        head + Environment.NewLine + Lines(items, line, limit);

    // ---------------------------------------------------------------- Availability

    public static string AvailabilityReport(AvailabilityReportDto report, int limit)
    {
        ArgumentNullException.ThrowIfNull(report);
        return LectHeaded(string.Format(C, Messages.Mcp_Lect_AvailHead, LectNumber(report.Objective), LectNumber(report.Critical), LectAt(report.At)),
            report.Rows, AvailabilityRow, limit);
    }

    public static string AvailabilityRow(AvailabilityRowDto row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var name = row.Node is { Length: > 0 } node ? $"{row.Kind} {row.Name} ({node})" : $"{row.Kind} {row.Name}";
        return Words.Labeled(name, LectFacts(LectFact(Messages.Mcp_Lect_Days30, AvailabilityFigures(row.Days30)),
            LectFact(Messages.Mcp_Lect_Days90, AvailabilityFigures(row.Days90)), LectFact(Messages.Mcp_Lect_Months12, AvailabilityFigures(row.Months12))));
    }

    private static string AvailabilityFigures(AvailabilityFiguresDto figures) =>
        (figures.Percent is { } percent ? LectNumber(percent) + DisplayFormat.PercentSign : Dash)
        + (figures.Outages > 0 ? " (" + Words.Format(figures.Outages, Messages.Mcp_Lect_Outages_One, Messages.Mcp_Lect_Outages_Many) + ")" : "");

    // ---------------------------------------------------------------- Cloud-init templates

    public static string CloudModelColumn(CloudModelColumnDto column, int limit)
    {
        ArgumentNullException.ThrowIfNull(column);
        var head = LectFacts(LectFact(Messages.Mcp_Lect_Datacenter, column.Datacenter?.Name), LectFact(Messages.Mcp_Lect_AutoRefresh, LectYesNo(column.AutoRefresh)),
            LectFact(Messages.Mcp_Lect_NextRefresh, column.NextRefresh is { } next ? LectAt(next) : null), LectFact(Messages.Mcp_Lect_KeepDays, column.KeepDays));
        var cells = column.Cells.ToLookup(c => c.ImageId, StringComparer.Ordinal);
        return LectHeaded(head, column.Images, image => Words.Labeled($"{image.Label} ({image.Id})", cells[image.Id].FirstOrDefault() is { } cell
            ? LectFacts(LectFact(Messages.Mcp_Lect_Model, cell.VmId > 0 ? cell.VmId : null), LectFact(Messages.Mcp_Lect_State, cell.State),
                LectFact(Messages.Mcp_Lect_ImageDate, cell.ImageDate is { } date ? DisplayFormat.Date(date) : null), LectFact(Messages.Mcp_Lect_Node, cell.Node),
                LectFact(Messages.Mcp_Lect_LinkedClones, cell.LinkedClones > 0 ? cell.LinkedClones : null))
            : Messages.Mcp_Lect_NoModel), limit);
    }

    public static string CloudImageLatest(CloudImageLatestDto image) =>
        Words.Labeled(image.Id, LectFacts(LectFact(Messages.Mcp_Lect_Version, image.Version), LectFact(Messages.Mcp_Lect_ImageDate, image.Date is { } date ? DisplayFormat.Date(date) : null),
            LectFact(Messages.Mcp_Lect_Datacenters, $"{image.Datacenters}/{image.Total}")));

    // ---------------------------------------------------------------- HA, folders and cluster options

    public static string HaRules(HaRulesDto rules, int limit)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var head = LectFact(Messages.Mcp_Lect_Mode, rules.UsesRules ? Messages.Mcp_Lect_HaRules : Messages.Mcp_Lect_HaGroups)!
                   + Environment.NewLine + Words.Labeled(Messages.Mcp_Lect_HaResources, LectList(rules.Resources));
        return LectHeaded(head, rules.Placements, HaPlacement, limit);
    }

    public static string HaPlacement(HaPlacementDto placement) =>
        Words.Labeled($"{placement.Kind} {placement.Name}", LectFacts(
            LectFact(Messages.Mcp_Lect_Nodes, LectList(placement.Nodes.OrderByDescending(n => n.Priority).Select(n => $"{n.Node} ({n.Priority})"))),
            placement.Restricted ? Messages.Mcp_Lect_Strict : null, placement.NoFailback ? Messages.Mcp_Lect_NoFailback : null,
            placement.Disabled ? Messages.Mcp_Lect_Disabled : null, LectFact(Messages.Mcp_Lect_Resources, placement.Resources.Count > 0 ? LectList(placement.Resources) : null),
            LectFact(Messages.Mcp_Lect_Affinity, placement.Affinity), LectFact(Messages.Mcp_Lect_Comment, placement.Comment)));

    public static string HostFolders(HostFoldersDto read, int limit)
    {
        ArgumentNullException.ThrowIfNull(read);
        var head = Words.Labeled($"{read.Node}:{read.Path}", LectFacts(LectFact(Messages.Mcp_Lect_Exists, LectYesNo(read.Exists)),
            LectFact(Messages.Mcp_Lect_Free, read.FreeBytes is { } free ? DisplayFormat.Bytes(free) : null), LectFact(Messages.Mcp_Lect_Disk, read.Disk),
            read.LowSpace ? Messages.Mcp_Lect_LowSpace : null, LectFact(Messages.Mcp_Lect_Problem, read.Error)));
        return read.Folders.Count == 0 ? head : LectHeaded(head, read.Folders, f => Words.Labeled(f.Name, LectFacts(LectFact(Messages.Mcp_Lect_Disk, f.Disk),
            LectFact(Messages.Mcp_Lect_Free, f.FreeBytes is { } free ? DisplayFormat.Bytes(free) : null))), limit);
    }

    /// <summary>Datacenter options, under their Proxmox name (datacenter.cfg); those that are not set are not mentioned.</summary>
    public static string ClusterOptions(ClusterOptionsDto options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var v = options.Values;
        string? Row(string key, object? value) => value switch
        {
            null => null,
            string { Length: 0 } => null,
            bool flag => Words.Labeled(key, LectYesNo(flag)),
            _ => Words.Labeled(key, value)
        };

        string?[] rows =
        [
            Row("migration.type", v.MigrationType), Row("migration.network", v.MigrationNetwork), Row("bwlimit.default", v.BwDefault),
            Row("bwlimit.migration", v.BwMigration), Row("bwlimit.move", v.BwMove), Row("bwlimit.restore", v.BwRestore), Row("bwlimit.clone", v.BwClone),
            Row("ha.shutdown_policy", v.HaShutdownPolicy), Row("crs.ha", v.CrsHa), Row("crs.ha-auto-rebalance", v.CrsAutoRebalance),
            Row("crs.ha-rebalance-on-start", v.CrsRebalanceOnStart), Row("crs.other", v.CrsOther), Row("fencing", v.Fencing),
            Row("next-id.lower", v.NextIdLower), Row("next-id.upper", v.NextIdUpper), Row("tag-style.shape", v.TagShape), Row("tag-style.ordering", v.TagOrdering),
            Row("tag-style.case-sensitive", v.TagCaseSensitive), Row("tag-style.color-map", v.TagColorMap),
            Row("registered-tags", v.RegisteredTags.Count > 0 ? LectList(v.RegisteredTags) : null), Row("user-tag-access", v.UserTagAllow),
            Row("user-tag-access.list", v.UserTagAllowList.Count > 0 ? LectList(v.UserTagAllowList) : null), Row("console", v.Console), Row(PropertyLabel("Keyboard") ?? "keyboard", v.Keyboard),
            Row("email_from", v.EmailFrom), Row("mac_prefix", v.MacPrefix), Row("max_workers", v.MaxWorkers), Row("description", v.Description),
            Row("http_proxy", v.HttpProxy), Row("replication.network", v.ReplicationNetwork), Row("replication.type", v.ReplicationType),
            Row(Messages.Mcp_Lect_Networks, options.Networks.Count > 0 ? LectList(options.Networks) : null)
        ];
        var lines = rows.Where(r => r is not null).Select(r => r!).ToList();
        return lines.Count == 0 ? Messages.Mcp_Lect_NoOptions : string.Join(Environment.NewLine, lines);
    }

    // ---------------------------------------------------------------- Connections, datacenters, wilco status

    public static string Connection(InfraStatusDto status) =>
        Words.Labeled($"{status.Kind} {status.Name}", LectFacts(ConnectivityRules.Label(status.State), status.Reason,
            LectFact("ping", status.LatencyMs is { } ping ? $"{ping} ms" : null),
            LectFact(Messages.Mcp_Lect_PingAverage, status.AverageLatencyMs is { } average ? $"{average} ms" : null),
            LectFact(Messages.Mcp_Lect_Cluster, status.ClusterName), LectFact("quorum", status.Quorate is { } quorate ? LectYesNo(quorate) : null),
            status.NodesTotal > 0 ? LectFact(Messages.Mcp_Lect_NodesOnline, $"{status.NodesOnline}/{status.NodesTotal}") : null,
            LectFact(Messages.Mcp_Lect_NodesOffline, status.NodesOffline.Count > 0 ? LectList(status.NodesOffline) : null),
            LectFact("version", status.Version), LectFact(Messages.Mcp_Lect_ActiveUrl, status.ActiveUrl), LectFact(Messages.Mcp_Lect_Checked, status.CheckedAt is { } at ? LectAt(at) : null),
            LectFact(Messages.Mcp_Lect_Problems, status.Issues.Count > 0 ? string.Join(Words.Semicolon, status.Issues.Select(i => i.Text)) : null)));

    /// <summary>Datacenter sheet: the address, the token and its fingerprint are not told (the API returns them to whoever is entitled, not to an agent).</summary>
    public static string DatacenterSheet(DatacenterDto dc)
    {
        ArgumentNullException.ThrowIfNull(dc);
        var lines = new List<string?>
        {
            Datacenter(dc), LectFact(Messages.Mcp_Lect_Kind, dc.Kind), LectFact(Messages.Mcp_Lect_Description, dc.Description),
            LectFact(Messages.Mcp_Lect_Armed, LectYesNo(dc.Arming.IsArmed) + (dc.Arming.ArmedUntil is { } until ? $" ({LectAt(until)})" : "")),
            LectFact(Messages.Mcp_Lect_VerifyTls, LectYesNo(dc.VerifyTls)), LectFact(Messages.Mcp_Lect_ActiveUrl, dc.ActiveUrl),
            LectFact(Messages.Mcp_Lect_EntryPoints, dc.EntryPoints.Count > 0 ? string.Join(", ", dc.EntryPoints.Select(e => e.Active ? $"{e.Url} *" : e.Url)) : null),
            dc.BackupDefaults.IsEmpty ? null : Words.Labeled(Messages.Mcp_Lect_BackupDefaults, LectFacts(dc.BackupDefaults.Storage, dc.BackupDefaults.Mode?.ToString(), dc.BackupDefaults.Compression?.ToString())),
            dc.HealthThresholds.IsEmpty ? null : Words.Labeled(Messages.Mcp_Lect_RamThresholds,
                $"{dc.HealthThresholds.RamWarningPercent?.ToString(C) ?? Dash} / {dc.HealthThresholds.RamCriticalPercent?.ToString(C) ?? Dash}"),
            LectFact(Messages.Mcp_Lect_Created, LectAt(dc.CreatedAt))
        };
        return string.Join(Environment.NewLine, lines.Where(l => l is { Length: > 0 }));
    }

    public static string DatacenterOverview(DatacenterOverviewDto overview, int limit, IReadOnlyList<GuestSummary>? visibleGuests = null)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var t = overview.Totals;
        var lines = new List<string>
        {
            Datacenter(overview.Datacenter),
            Words.Labeled(Messages.Mcp_Lect_Totals, LectFacts(LectFact(Messages.Mcp_Lect_NodesOnline, $"{t.NodesOnline}/{t.NodesTotal}"),
                LectFact(Messages.Mcp_Lect_GuestsRunning, $"{t.GuestsRunning}/{t.GuestsTotal}"), LectFact("CPU", $"{DisplayFormat.WholePercent(t.CpuUsage)} ({t.CpuCores})"),
                LectFact("RAM", $"{DisplayFormat.Bytes(t.MemUsed)} / {DisplayFormat.Bytes(t.MemTotal)}"),
                LectFact(Messages.Mcp_Lect_Storage, $"{DisplayFormat.Bytes(t.StorageUsed)} / {DisplayFormat.Bytes(t.StorageTotal)}"), LectFact("version", overview.Version),
                overview.Partial ? Messages.Mcp_Lect_Partial : null)),
            Words.Labeled("HA", LectFacts(overview.Ha.Enabled ? Messages.Mcp_Lect_Enabled : Messages.Mcp_Lect_Disabled, LectFact(Messages.Mcp_Lect_Master, overview.Ha.MasterNode),
                LectFact("quorum", overview.Ha.Quorate is { } quorate ? LectYesNo(quorate) : null),
                LectFact(Messages.Mcp_Lect_HaCounts, $"{overview.Ha.Started}/{overview.Ha.Stopped}/{overview.Ha.Error}")))
        };
        lines.AddRange(overview.Nodes.ShownSelect(limit, n => NodeLine(n, visibleGuests is null ? null : MineOf(n, visibleGuests))));
        lines.AddRange(overview.Storages.ShownSelect(limit, s => Words.Labeled($"{s.Storage} ({s.Node})",
            LectFacts(s.Type, s.Shared ? Messages.Mcp_Lect_Shared : null, s.Active ? null : Messages.Mcp_Lect_Inactive, $"{DisplayFormat.Bytes(s.Used)} / {DisplayFormat.Bytes(s.Total)}",
                LectFact(Messages.Mcp_Lect_Content, s.Content)))));
        return string.Join(Environment.NewLine, lines);
    }

    public static string GuestIps(GuestIpsDto guest) => Words.Labeled(guest.VmId, LectList(guest.Ips));

    public static string GuestVnets(GuestVnetsDto guest) => Words.Labeled(guest.VmId, LectList(guest.Vnets));

    public static string GuestAgentGap(GuestAgentGapDto gap) => Words.Labeled(gap.VmId, gap.Gap);

    public static string GuestAgentTriage(GuestAgentTriageDto triage, int limit)
    {
        ArgumentNullException.ThrowIfNull(triage);
        var head = LectFacts(LectFact(Messages.Mcp_Lect_ReadAt, LectAt(triage.ReadAt)), LectFact(Messages.Mcp_Lect_Problem, triage.Error));
        // The group label (like the page), never its raw code "arretee".
        return LectHeaded(head, triage.Guests, g => Words.Labeled(g.VmId, GuestAgentTriageRules.GroupTitle(g.Group)), limit);
    }

    public static string TokenRightsProgress(TokenRightsProgressDto progress, int limit)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var functions = (progress.Result?.Functions ?? progress.Functions).ToList();
        var granted = functions.Count(f => f.State == TokenRightState.Granted);
        var head = LectFacts(LectFact(Messages.Mcp_Lect_Run, progress.RunId), progress.Done ? Messages.Mcp_Lect_Done : Messages.Mcp_Lect_Running,
            LectFact(Messages.Mcp_Lect_Granted, $"{granted}/{functions.Count}"), LectFact(Messages.Mcp_Lect_Token, progress.Result?.TokenId),
            LectFact(Messages.Mcp_Lect_Problem, progress.Result?.PermissionsError));
        return LectHeaded(head, functions, f => Words.Labeled($"{f.Function} ({f.Family})", LectFacts(f.State.ToString(),
            LectFact(Messages.Mcp_Lect_Missing, f.Missing.Count > 0 ? string.Join(", ", f.Missing.Select(m => $"{m.Privilege} {m.Path}")) : null))), limit);
    }

    public static string EtatWilco(EtatWilcoDto state, int limit)
    {
        ArgumentNullException.ThrowIfNull(state);
        var head = LectFacts(LectFact(Messages.Mcp_Lect_ReadAt, LectAt(state.At)), LectFact(Messages.Mcp_Lect_PublicUrl, state.PublicUrl),
            LectFact(Messages.Mcp_Lect_Portal, LectYesNo(state.PortalConfigured)));
        var lines = new List<string> { head };
        lines.AddRange(state.Pieces.ShownSelect(limit, p => Words.Labeled($"{p.Kind} {p.Name}", LectFacts(p.Level.ToString(), LectFact("version", p.Version),
            LectFact("ping", p.PingMs is { } ping ? $"{ping} ms" : null), LectFact(Messages.Mcp_Lect_Uptime, p.UptimeSeconds is { } up ? DisplayFormat.Uptime(up) : null),
            LectFact(Messages.Mcp_Lect_LastContact, p.LastContact is { } contact ? LectAt(contact) : null),
            LectFact(Messages.Mcp_Lect_CertificateExpires, p.CertificateExpires is { } expires ? LectAt(expires) : null), LectFact(Messages.Mcp_Lect_Sessions, p.Sessions),
            LectFact(Messages.Mcp_Lect_Datacenters, p.Datacenters.Count > 0 ? LectList(p.Datacenters) : null),
            p.Update is { Pending.Length: > 0 } update ? LectFact(Messages.Mcp_Lect_UpdatePending, update.Pending) : null))));
        lines.AddRange(state.Alerts.ShownSelect(limit, a => Words.Labeled($"{Messages.Mcp_Lect_Alert} {a.Kind}",
            LectFacts(a.Severity.ToString(), LectFact(Messages.Mcp_Lect_Subject, a.Subject ?? a.PieceId), LectFact(Messages.Mcp_Lect_Value, a.Value), LectFact(Messages.Mcp_Lect_At, a.At is { } at ? LectAt(at) : null)))));
        return string.Join(Environment.NewLine, lines);
    }

    // ---------------------------------------------------------------- Rights of a host, ISO, links, pools, alerts

    public static string HostRights(HostRightsDto rights, int limit)
    {
        ArgumentNullException.ThrowIfNull(rights);
        var head = Words.Labeled($"{rights.Kind} {rights.Subject}", LectFacts($"{rights.GrantedCount}/{rights.Checks.Count} ({rights.Percent}{DisplayFormat.PercentSign})",
            LectFact(Messages.Mcp_Lect_Checked, LectAt(rights.CheckedAt))));
        var lines = new List<string> { LectHeaded(head, rights.Checks, c => Words.Labeled($"{c.Function} ({c.Family})", LectFacts(c.State.ToString(), c.Label,
            LectFact(Messages.Mcp_Lect_Missing, c.Missing.Count > 0 ? LectList(c.Missing) : null), LectFact(Messages.Mcp_Lect_Path, c.Path))), limit) };
        if (rights.FixCommands.Count > 0)
            lines.Add(Words.Labeled(Messages.Mcp_Lect_FixCommands, string.Join(Words.Semicolon, rights.FixCommands)));
        return string.Join(Environment.NewLine, lines);
    }

    public static string IsoLibrary(IsoLibraryDto library, int limit)
    {
        ArgumentNullException.ThrowIfNull(library);
        var head = LectFacts(LectFact(Messages.Mcp_Lect_Storage, library.Storage), library.Shared ? Messages.Mcp_Lect_Shared : null,
            LectFact(Messages.Mcp_Lect_Space, $"{DisplayFormat.Bytes(library.StorageUsed)} / {DisplayFormat.Bytes(library.StorageTotal)}"),
            LectFact(Messages.Mcp_Lect_MaxUpload, DisplayFormat.Bytes(library.MaxUploadBytes)), LectFact(Messages.Mcp_Lect_Nodes, library.Nodes.Count > 0 ? LectList(library.Nodes) : null));
        return LectHeaded(head, library.Files, f => Words.Labeled(f.VolId, LectFacts(DisplayFormat.Bytes(f.Size), LectFact(Messages.Mcp_Lect_Node, f.Shared ? null : f.Node),
            LectFact(Messages.Mcp_Lect_UsedBy, f.UsedBy.Count > 0 ? string.Join(", ", f.UsedBy.Select(u => $"{u.VmId} {u.Name}")) : null))), limit);
    }

    public static string Pools(ResourcePoolsDto pools, int limit)
    {
        ArgumentNullException.ThrowIfNull(pools);
        return Lines(pools.Pools, p => Words.Labeled(p.Id, LectFacts(
            LectFact("VM", p.Vms.Count > 0 ? string.Join(", ", p.Vms.Select(v => $"{v.VmId} {v.Name}")) : null),
            LectFact(Messages.Mcp_Lect_Storages, p.Storages.Count > 0 ? LectList(p.Storages) : null), LectFact(Messages.Mcp_Lect_Comment, p.Comment))), limit);
    }

    public static string ProxmoxAlerts(ProxmoxAlertsDto alerts)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        return Words.Labeled(alerts.DatacenterName, LectFacts(alerts.Enabled ? Messages.Mcp_Lect_Enabled : Messages.Mcp_Lect_Disabled, LectFact(Messages.Mcp_Lect_MailTo, alerts.MailTo),
            LectFact(Messages.Mcp_Lect_DefaultAddress, alerts.DefaultAddress), LectFact(Messages.Mcp_Lect_Problem, alerts.Error), LectFact(Messages.Mcp_Lect_TestProblem, alerts.TestError)));
    }

    /// <summary>Links between services: sources read, then one link per line (from, to, port, service), then the published sites.</summary>
    public static string ServiceLinks(LinksDto links, int limit)
    {
        ArgumentNullException.ThrowIfNull(links);
        var lines = new List<string>();
        lines.AddRange(links.Sources.Select(s => Words.Labeled($"{Messages.Mcp_Lect_Source} {s.Kind}", LectFacts(LectFact(Messages.Mcp_Lect_Links, s.Count), LectFact(Messages.Mcp_Lect_ReadAt, s.ReadAt is { } at ? LectAt(at) : null),
            s.NeedsRight ? Messages.Mcp_Lect_NeedsRight : null, s.Missing ? Messages.Mcp_Lect_Missing : null, LectFact(Messages.Mcp_Lect_Problem, s.Problem)))));
        lines.Add(Lines(links.Links, LinkLine, limit));
        lines.AddRange(links.Sites.ShownSelect(limit, s => Words.Labeled($"{Messages.Mcp_Lect_Site} {s.Site.Host}", LectFacts(s.ProxyName, s.ProxyKind.ToString(),
            LectFact(Messages.Mcp_Lect_Targets, s.Site.Targets.Count > 0 ? LectList(s.Site.Targets) : null), LectFact(Messages.Mcp_Lect_Application, s.Site.Application),
            s.LetsEncrypt ? "Let's Encrypt" : null, LectFact(Messages.Mcp_Lect_Vm, s.Target?.Name)))));
        return string.Join(Environment.NewLine, lines);
    }

    private static string LinkEnd(LinkEndDto end) =>
        end.Kind == LinkEndKind.Vm ? $"{end.Name}{(end.VmId is { } vm ? $" ({vm})" : "")}{(end.Container is { Length: > 0 } c ? $"/{c}" : "")}" : end.Name is { Length: > 0 } ? end.Name : end.Address ?? end.Kind.ToString();

    private static string LinkLine(GuestLinkDto link) =>
        Words.Labeled($"{LinkEnd(link.From)} → {LinkEnd(link.To)}", LectFacts($"{link.Port}", link.Service, link.Family.ToString(), link.Source.ToString(), LectFact(Messages.Mcp_Lect_Database, link.Database),
            LectFact(Messages.Mcp_Lect_Firewall, link.Firewall?.Verdict.ToString()), LectFact(Messages.Mcp_Lect_LastSeen, LectAt(link.LastSeen))));
}
