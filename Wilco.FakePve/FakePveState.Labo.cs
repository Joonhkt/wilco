using System.Globalization;

namespace Wilco.FakePve;

/// <summary>Lab: QEMU agent (end of the clones' first boot, before the clean state) and VMs of the demo Lab.</summary>
public sealed partial class FakePveState
{
    /// <summary>Shared VMs of the demo "labo" pool (common AD and SQL, set up by the infra): VMID, name, RAM (MiB).</summary>
    internal static readonly (int VmId, string Name, int Memory)[] LaboSharedVms = [(150, "labo-ad-commun", 2048), (151, "labo-sql-2022", 4096)];

    /// <summary>Demo template not yet opened to the Lab (the templates page counts one more than those selected).</summary>
    internal const int LaboSpareTemplate = 9006;

    /// <summary>
    ///     POST .../agent/ping: <c>{ data: { result: {} } }</c> when the agent answers; 500 error "VM N is not running" if the VM
    ///     is off, "QEMU guest agent is not running" without an agent, like Proxmox.
    /// </summary>
    internal Dictionary<string, object?> AgentPing(FakeGuest g)
    {
        lock (_Lock)
        {
            if (g.Status != "running")
                throw new FakePveException(500, $"VM {g.VmId} is not running");
            if (!AgentOn(g))
                throw new FakePveException(500, "QEMU guest agent is not running");
            return new Dictionary<string, object?> { ["result"] = new Dictionary<string, object?>() };
        }
    }

    /// <summary>GET .../agent/exec-status: the command is already finished, code 0.</summary>
    internal Dictionary<string, object?> AgentExecStatus(FakeGuest g, long pid)
    {
        lock (_Lock)
        {
            AgentPing(g);
            return new Dictionary<string, object?> { ["exited"] = 1, ["exitcode"] = 0, ["pid"] = pid };
        }
    }

    /// <summary>
    ///     QEMU agent enabled in the configuration ("1", "1,…" or "enabled=1", as Proxmox accepts them) and answering: not on a new
    ///     VM still booting from its installation ISO (system not installed yet).
    /// </summary>
    private static bool AgentOn(FakeGuest g) =>
        g.Config.GetValueOrDefault("agent") is { } agent && (agent.StartsWith('1') || agent.Split(',').Contains("enabled=1", StringComparer.Ordinal))
        && !OnInstallIso(g);

    /// <summary>New VM whose installation ISO is still in a drive.</summary>
    private static bool OnInstallIso(FakeGuest g) =>
        g.InstallIso is { } iso && g.Config.Values.Any(v => v.Split(',')[0] == iso && v.Contains("media=cdrom", StringComparison.Ordinal));

    /// <summary>
    ///     guest-exec blocked by the agent (/etc/sysconfig/qemu-ga, as on Red Hat): one VM in nine in the demo, a new VM if it is
    ///     of the Red Hat family (AlmaLinux, Rocky Linux), unless the Wilco cloud-init snippet unblocked it ("cicustom: vendor=").
    /// </summary>
    private static bool ExecBlocked(FakeGuest g) =>
        g.Fresh ? FakeSoftware.Family(LinuxOs(g).Id) == "almalinux" && !HasAgentVendor(g) : g.VmId % 9 == 4;

    /// <summary>The VM carries the Wilco QEMU agent snippet as "vendor=": on first boot it unblocks guest-exec.</summary>
    private static bool HasAgentVendor(FakeGuest g) =>
        (g.Config.GetValueOrDefault("cicustom") ?? "").Contains($"vendor=", StringComparison.Ordinal)
        && (g.Config.GetValueOrDefault("cicustom") ?? "").Contains($"snippets/{AgentSnippetFile}", StringComparison.Ordinal);

    /// <summary>Linux system of the VM: that of its ISO, image or template, otherwise derived from its number.</summary>
    private static (string Id, string Name, string Pretty, string Version) LinuxOs(FakeGuest g) => g.LinuxSystem ?? FakeSoftware.LinuxOs(g.VmId);

    /// <summary>Forgets a VM, as a restart of the fake Proxmox does (its state only lives in memory): a test simulates it.</summary>
    internal void Forget(int vmId)
    {
        lock (_Lock)
            _Guests.RemoveAll(g => g.VmId == vmId);
    }

    /// <summary>Demo Lab (<see cref="FakePveOptions.LaboDemo" />): shared VMs of the "labo" pool, on two nodes, and one more template.</summary>
    private void SeedLaboDemo(DateTimeOffset now)
    {
        for (var i = 0; i < LaboSharedVms.Length; i++)
        {
            var (vmid, name, memory) = LaboSharedVms[i];
            var vm = new FakeGuest
            {
                VmId = vmid, Type = "qemu", Node = _Nodes[i % _Nodes.Count].Name, Status = "running", StartedAt = now.AddDays(-20 - i), Pool = "labo"
            };
            vm.Config["name"] = name;
            vm.Config["cores"] = "2";
            vm.Config["sockets"] = "1";
            vm.Config["memory"] = memory.ToString(CultureInfo.InvariantCulture);
            vm.Config["ostype"] = "win11";
            vm.Config["agent"] = "1";
            vm.Config["onboot"] = "1";
            vm.Config["scsihw"] = "virtio-scsi-single";
            vm.Config["scsi0"] = $"{SharedVmStorage}:vm-{vmid}-disk-0,iothread=1,size=80G";
            vm.Config["net0"] = $"virtio=BC:24:11:{Options.Seed:X2}:{vmid % 100:X2}:30,bridge=vmbr0,firewall=1,tag=30";
            vm.Config["tags"] = "labo;partage";
            vm.Config["description"] = "Commun aux environnements du labo.";
            _Guests.Add(vm);
        }

        var template = new FakeGuest { VmId = LaboSpareTemplate, Type = "qemu", Node = _Nodes[0].Name, Status = "stopped", Template = true };
        template.Config["name"] = "tpl-w2022-sql";
        template.Config["template"] = "1";
        template.Config["cores"] = "4";
        template.Config["sockets"] = "1";
        template.Config["memory"] = "8192";
        template.Config["ostype"] = "win11";
        template.Config["agent"] = "1";
        template.Config["bios"] = "ovmf";
        template.Config["scsihw"] = "virtio-scsi-single";
        template.Config["scsi0"] = $"{SharedVmStorage}:base-{LaboSpareTemplate}-disk-0,iothread=1,size=100G";
        template.Config["ide2"] = $"{SharedVmStorage}:vm-{LaboSpareTemplate}-cloudinit,media=cdrom";
        template.Config["net0"] = $"virtio=BC:24:11:90:{LaboSpareTemplate % 100:X2}:01,bridge=vmbr0,firewall=1";
        template.Config["tags"] = "template";
        _Guests.Add(template);
    }
}

/// <summary>Lab routes of the fake Proxmox (real format: <c>{ data }</c>, 500 errors with an HTTP reason).</summary>
internal static class FakePveLaboApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/nodes/{node}/qemu/{vmid:int}/agent/ping", (string node, int vmid) => FakePveApp.Data(state.AgentPing(state.Guest(node, "qemu", vmid))));
        // Like Proxmox: { data: { result: {} } } (nothing is kept); same 500 errors as the ping (VM off, without an agent).
        api.MapPost("/nodes/{node}/qemu/{vmid:int}/agent/set-user-password", (string node, int vmid) => FakePveApp.Data(state.AgentPing(state.Guest(node, "qemu", vmid))));
        // As on PVE 9: the token role does not have VM.GuestAgent.Unrestricted, "agent/exec" is refused (403). Commands inside the
        // VMs go through the SSH key (qm guest exec), never through the token API; the follow-up must not depend on it.
        api.MapPost("/nodes/{node}/qemu/{vmid:int}/agent/exec", (int vmid) =>
            Results.Json(new Dictionary<string, object?> { ["data"] = null, ["message"] = $"Permission check failed (/vms/{vmid}, VM.GuestAgent.Unrestricted)" },
                statusCode: StatusCodes.Status403Forbidden));
        api.MapGet("/nodes/{node}/qemu/{vmid:int}/agent/exec-status", (string node, int vmid, long pid) =>
            FakePveApp.Data(state.AgentExecStatus(state.Guest(node, "qemu", vmid), pid)));
    }
}
