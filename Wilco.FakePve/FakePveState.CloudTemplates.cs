using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Linux cloud-init templates of the demo (ISOs and images page): a ready Debian 13 (agent, drive, serial console, 3 GB disk) and an
///     AlmaLinux 9 without a QEMU agent ("Complete"), next to the Windows templates (cloudbase-init). Showcase (demo): templates of the Templates page
///     (no. 9201 to 9203, "wilco-modele" mark in the description), up to date or behind depending on the datacenter.
/// </summary>
public sealed partial class FakePveState
{
    private void SeedCloudTemplates(string node)
    {
        (int VmId, string Name, bool Agent, string User)[] templates = [(9010, "tpl-debian13-cloud", true, "debian"), (9011, "tpl-alma9-cloud", false, "almalinux")];
        foreach (var (vmid, name, agent, user) in templates)
        {
            var template = new FakeGuest { VmId = vmid, Type = "qemu", Node = node, Status = "stopped", Template = true };
            template.Config["name"] = name;
            template.Config["template"] = "1";
            template.Config["cores"] = "2";
            template.Config["memory"] = "2048";
            template.Config["ostype"] = "l26";
            template.Config["cpu"] = "x86-64-v2-AES";
            template.Config["scsihw"] = "virtio-scsi-single";
            template.Config["scsi0"] = string.Create(CultureInfo.InvariantCulture, $"{SharedVmStorage}:base-{vmid}-disk-0,discard=on,size=3G");
            template.Config["ide2"] = $"{SharedVmStorage}:vm-{vmid}-cloudinit,media=cdrom";
            template.Config["boot"] = "order=scsi0";
            template.Config["serial0"] = "socket";
            template.Config["vga"] = "serial0";
            template.Config["ciuser"] = user;
            template.Config["ipconfig0"] = "ip=dhcp";
            template.Config["net0"] = string.Create(CultureInfo.InvariantCulture, $"virtio=BC:24:11:91:{vmid % 100:X2}:01,bridge=vmbr0");
            if (agent)
                template.Config["agent"] = "enabled=1";
            template.Config["tags"] = "template";
            _Guests.Add(template);
        }

        if (Options.Showcase)
            SeedCloudModels(node);
    }

    /// <summary>
    ///     Cloud-init templates of the demo (default catalogue: debian-12=9201, ubuntu-2404=9202, rocky-9=9203; demo images published
    ///     6, 3 and 11 days ago): Paris has an outdated Ubuntu, Lyon (Lab) Debian 12, Ubuntu and Debian 13 (9204, as the Templates page adds it) up
    ///     to date, Metz Debian and Rocky up to date; the rest is absent.
    /// </summary>
    private void SeedCloudModels(string node)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        (int VmId, string Image, string User, int AgeDays)[] models = Options.Seed switch
        {
            1 => [(9201, "debian-12", "debian", 6), (9202, "ubuntu-2404", "ubuntu", 18)],
            2 => [(9201, "debian-12", "debian", 6), (9202, "ubuntu-2404", "ubuntu", 3), (9204, "debian-13", "debian", 5)],
            MetzSeed => [(9201, "debian-12", "debian", 6), (9203, "rocky-9", "rocky", 11)],
            _ => []
        };
        foreach (var (vmid, image, user, age) in models)
        {
            var template = new FakeGuest { VmId = vmid, Type = "qemu", Node = node, Status = "stopped", Template = true };
            template.Config["name"] = $"tpl-{image}";
            template.Config["template"] = "1";
            template.Config["cores"] = "2";
            template.Config["memory"] = "4096";
            template.Config["ostype"] = "l26";
            template.Config["cpu"] = "x86-64-v2-AES";
            template.Config["scsihw"] = "virtio-scsi-single";
            template.Config["scsi0"] = string.Create(CultureInfo.InvariantCulture, $"{SharedVmStorage}:base-{vmid}-disk-0,discard=on,size=3G");
            template.Config["ide2"] = $"{SharedVmStorage}:vm-{vmid}-cloudinit,media=cdrom";
            template.Config["boot"] = "order=scsi0";
            template.Config["serial0"] = "socket";
            template.Config["vga"] = "serial0";
            template.Config["agent"] = "enabled=1";
            template.Config["ciuser"] = user;
            template.Config["description"] = string.Create(CultureInfo.InvariantCulture, $"wilco-modele={image};image={today.AddDays(-age):yyyy-MM-dd}");
            _Guests.Add(template);
        }
    }
}
