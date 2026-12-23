using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: Infrastructure": short text of the readings of ready templates, replication, reverse proxies, VM services and
///     web links. One line per object, "key: value", no password.
/// </summary>
public static partial class InfraMcpRules
{
    public static string ReadyTemplateOptions(ReadyTemplateOptionsDto options, int limit)
    {
        ArgumentNullException.ThrowIfNull(options);
        var lines = new List<string>
        {
            LectFacts(LectFact(Messages.Mcp_Lect_NextVmId, options.NextVmId > 0 ? options.NextVmId : null), LectFact(Messages.Mcp_Lect_SnippetStorage, options.SnippetStorage),
                LectFact(Messages.Mcp_Lect_WindowsIsos, options.WindowsIsos.Count > 0 ? LectList(options.WindowsIsos) : null))
        };
        lines.AddRange(options.Images.ShownSelect(limit, i => Words.Labeled($"{Messages.Mcp_Lect_Image} {i.Id}", LectFacts(i.Label, LectFact(Messages.Mcp_Lect_Host, i.Host),
            LectFact(Messages.Mcp_Lect_User, i.User), i.Agent ? "agent" : null, LectFact(Messages.Mcp_Lect_Published, i.Published is { } date ? DisplayFormat.Date(date) : null)))));
        lines.AddRange(options.Vms.ShownSelect(limit, v => Words.Labeled($"VM {v.VmId}", LectFacts(v.Name, v.Node, v.Running ? Messages.Mcp_Lect_RunningNow : null, v.Windows ? "Windows" : null))));
        lines.AddRange(options.Nodes.ShownSelect(limit, n => Words.Labeled($"{Messages.Mcp_Lect_Node} {n.Name}", LectFacts(n.Online ? "online" : "offline", LectFact(Messages.Mcp_Lect_Maintenance, n.Maintenance),
            n.NoKvm ? Messages.Mcp_Lect_NoKvm : null, n.Recommended ? Messages.Mcp_Lect_Recommended : null, $"RAM {DisplayFormat.Bytes(n.MemUsed)} / {DisplayFormat.Bytes(n.MemTotal)}",
            LectFact("CPU", $"{n.AllocatedCores}/{n.Cores}")))));
        lines.AddRange(options.Storages.ShownSelect(limit, s => Words.Labeled($"{Messages.Mcp_Lect_Storage} {s.Storage} ({s.Node})",
            LectFacts(s.Type, s.Shared ? Messages.Mcp_Lect_Shared : null, $"{DisplayFormat.Bytes(s.Used)} / {DisplayFormat.Bytes(s.Total)}"))));
        return string.Join(Environment.NewLine, lines.Where(l => l.Length > 0));
    }

    public static string Replication(ReplicationJobsDto read, int limit)
    {
        ArgumentNullException.ThrowIfNull(read);
        var lines = new List<string>();
        if (read.Error is { Length: > 0 } error)
            lines.Add(Words.Labeled(Messages.Mcp_Lect_Problem, error));
        lines.Add(Lines(read.Jobs, ReplicationJob, limit));
        return string.Join(Environment.NewLine, lines);
    }

    public static string ReplicationJob(ReplicationJobDto job) =>
        Words.Labeled(job.Id, LectFacts($"VM {job.VmId}", $"{job.Source ?? Dash} → {job.Target ?? Dash}", job.Status.ToString(), LectFact(Messages.Mcp_Lect_Schedule, job.Schedule),
            LectFact(Messages.Mcp_Lect_LastSync, job.LastSync is { } last ? LectAt(last) : null), LectFact(Messages.Mcp_Lect_NextSync, job.NextSync is { } next ? LectAt(next) : null),
            LectFact(Messages.Mcp_Lect_Failures, job.FailCount > 0 ? job.FailCount : null), LectFact(Messages.Mcp_Lect_Problem, job.Error),
            job.Disabled ? Messages.Mcp_Lect_Disabled : null, job.Removing ? Messages.Mcp_Lect_Removing : null, LectFact(Messages.Mcp_Lect_Comment, job.Comment)));

    /// <summary>Last lines of the log of a replication job (most recent at the end).</summary>
    /// <summary>The job named by its VM and target ("VM 108 → pve-demo2 (108-0)"); unknown in the list: its number alone.</summary>
    public static string ReplicationLog(string id, ReplicationJobDto? job, ReplicationLogDto log, int limit)
    {
        ArgumentNullException.ThrowIfNull(log);
        var name = job is null ? id : $"VM {job.VmId} → {job.Target ?? Dash} ({id})";
        if (log.Lines.Count == 0)
            return string.Format(C, Messages.Mcp_Lect_ReplicationNoLog, name);
        var shown = log.Lines.TakeLast(limit).ToList();
        return Words.Labeled(name, shown.Count) + Environment.NewLine + string.Join(Environment.NewLine, shown);
    }

    public static string ReverseProxyPage(ReverseProxyPageDto page, int limit)
    {
        ArgumentNullException.ThrowIfNull(page);
        var lines = new List<string>();
        foreach (var reading in page.Proxies)
        {
            lines.Add(Words.Labeled($"{reading.Proxy.Kind} {reading.Proxy.Name}", LectFacts(reading.State.ToString(), LectFact(Messages.Mcp_Lect_Problem, reading.Error),
                LectFact(Messages.Mcp_Lect_Domains, reading.Domains.Count > 0 ? LectList(reading.Domains) : null), reading.LetsEncrypt ? "Let's Encrypt" : null,
                LectFact(Messages.Mcp_Lect_OpenPorts, reading.OpenPorts.Count > 0 ? string.Join(", ", reading.OpenPorts) : null),
                LectFact(Messages.Mcp_Lect_ReadAt, reading.ReadAt is { } at ? LectAt(at) : null))));
            lines.AddRange(reading.Sites.ShownSelect(limit, s => "  " + Words.Labeled(s.Host, LectFacts(string.Join(", ", s.Targets), LectFact(Messages.Mcp_Lect_Application, s.Application),
                s.Tls ? null : Messages.Mcp_Lect_NoTls, LectFact(Messages.Mcp_Lect_Vm, s.TargetVm is { } vm ? vm.VmId : null)))));
        }

        if (page.Proxies.Count == 0)
            lines.Add(Messages.Mcp_List_Empty);
        if (page.PublicKey is { Length: > 0 } key)
            lines.Add(Words.Labeled(Messages.Mcp_Lect_PublicKey, key));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Declared proxies: never a password, only whether there is one.</summary>
    public static string ReverseProxy(ReverseProxyDto proxy) =>
        Words.Labeled($"{proxy.Kind} {proxy.Name}", LectFacts($"id {proxy.Id}", $"{proxy.Address}{(proxy.Port is { } port ? $":{port}" : "")}", LectFact(Messages.Mcp_Lect_User, proxy.Username),
            LectFact(Messages.Mcp_Lect_Secret, LectYesNo(proxy.HasSecret)), LectFact(Messages.Mcp_Lect_Path, proxy.ConfigPath), proxy.SkipTlsVerification ? Messages.Mcp_Lect_NoTlsCheck : null,
            LectFact(Messages.Mcp_Lect_Comment, proxy.Note), LectFact(Messages.Mcp_Lect_Updated, $"{LectAt(proxy.UpdatedAt)} {proxy.UpdatedBy}".Trim())));

    /// <summary>Services read in the VMs of a datacenter: one line per VM (ports and names), then the stopped VMs.</summary>
    public static string DatacenterServices(DatacenterServicesDto read, int limit)
    {
        ArgumentNullException.ThrowIfNull(read);
        var head = Words.Labeled(read.DatacenterName, LectFacts(read.Enabled ? Messages.Mcp_Lect_Enabled : Messages.Mcp_Lect_Disabled, LectFact(Messages.Mcp_Lect_GuestsRunning, read.Running),
            LectFact(Messages.Mcp_Lect_Stopped, read.Stopped.Count > 0 ? read.Stopped.Count : null)));
        return LectHeaded(head, read.Guests, GuestServicesLine, limit);
    }

    public static string DatacenterServicesAll(IReadOnlyList<DatacenterServicesDto> all, int limit)
    {
        ArgumentNullException.ThrowIfNull(all);
        return all.Count == 0 ? Messages.Mcp_List_Empty : string.Join(Environment.NewLine, all.Select(d => DatacenterServices(d, limit)));
    }

    public static string GuestServicesLine(GuestServicesDto guest) =>
        Words.Labeled($"{guest.VmId} {guest.Name}", LectFacts(guest.Address, LectFact(Messages.Mcp_Lect_Services, guest.Services.Count > 0 ? string.Join(", ", guest.Services.Select(ServiceText)) : Dash),
            LectFact(Messages.Mcp_Lect_Gone, guest.Gone.Count > 0 ? string.Join(", ", guest.Gone.Select(ServiceText)) : null), LectFact(Messages.Mcp_Lect_Problem, guest.Error),
            LectFact(Messages.Mcp_Lect_ReadAt, LectAt(guest.ReadAt))));

    private static string ServiceText(GuestServiceDto service) =>
        $"{service.Port} {service.Name}{(service.New ? " (" + Messages.Mcp_Lect_New + ")" : "")}{(service.Exposed ? " (" + Messages.Mcp_Lect_Exposed + ")" : "")}";

    public static string ServicesProgress(ServicesProgressDto progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return LectFacts(progress.Running ? Messages.Mcp_Lect_Running : Messages.Mcp_Lect_Idle, LectFact(Messages.Mcp_Lect_Read, $"{progress.Done}/{progress.Total}"));
    }

    public static string ServicesDetectStarted(ServicesDetectStartDto start) => string.Format(C, Messages.Mcp_Lect_DetectStarted, start.JobId);

    public static string WebLinks(EndpointLinksDto links) =>
        Words.Labeled($"{links.Endpoint.Kind} {links.Endpoint.Name}", LectFacts(LectFact(Messages.Mcp_Lect_Generated, links.GeneratedAt is { } at ? LectAt(at) : null),
            LectFact(Messages.Mcp_Lect_Links, links.Targets.Count > 0 ? string.Join(", ", links.Targets.Select(t => t.Address is { Length: > 0 } a ? $"{t.Name} {a}" : t.Name)) : Dash)));
}
