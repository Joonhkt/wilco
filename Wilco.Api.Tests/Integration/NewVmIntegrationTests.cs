using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "New VM…" against the fake Metz cluster: client VNets without an SDN subnet (network derived from their VMs' addresses) and vnet20
///     with a subnet, ISO, proposed values; creation of an empty VM (new disk, ISO, number derived from the IP); short refusals.
/// </summary>
[TestFixture]
public sealed class NewVmIntegrationTests
{
    private const string Debian = "local:iso/debian-12.7.0-amd64-netinst.iso";
    private const string Windows = "local:iso/fr-fr_windows_server_2022.iso";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/new-vm";

    private async Task<NewVmOptionsDto> OptionsAsync()
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<NewVmOptionsDto>>($"{Root}/options", ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static NewVmRequest Request(NewVmOptionsDto options, string vnet, int octet, string iso = Debian) => new()
    {
        Name = $"nv-{vnet}-{octet}", Vnet = vnet, Octet = octet, Node = NewVmRules.RecommendNode(options.Nodes)!, Storage = "ceph-vm", DiskGb = 32,
        Iso = iso, Cores = 2, MemoryGb = 4, Start = false
    };

    [Test]
    public async Task Options_ShouldOfferVnetsWithAKnownNetworkIsosAndPreselections()
    {
        var options = await OptionsAsync();
        var node = NewVmRules.RecommendNode(options.Nodes)!;
        var acme = options.Vnets.Single(v => v.Name == "v200");
        var dmz = options.Vnets.Single(v => v.Name == "vnet20");

        Assert.Multiple(() =>
        {
            Assert.That(acme is { Prefix: "172.23.200", Gateway: 1, Guests: 3, SuggestedOctet: 2, SuggestedVmId: 23200002 }, Is.True,
                "VNet sans sous-réseau SDN : réseau tiré des adresses de ses VM");
            Assert.That(dmz is { Prefix: "172.23.20", Tag: 20, Alias: "dmz", SuggestedOctet: 2, SuggestedVmId: 2320002 }, Is.True, "sous-réseau SDN");
            Assert.That(NewVmRules.DefaultVnet(options.Vnets)?.Name, Is.EqualTo("v200"), "le VNet qui a le plus de VM");
            Assert.That(options.Nodes.Count(n => n.Recommended), Is.EqualTo(1));
            Assert.That(NewVmRules.InstallIsos(options.Isos, node).Select(i => i.Name), Does.Not.Contain("virtio-win-0.1.262.iso"));
            Assert.That(NewVmSourceRules.IsoGroups(options.Isos, node).Select(g => g.Kind), Is.EqualTo(new[] { IsoKind.Linux, IsoKind.Windows, IsoKind.Other }),
                "ISO rangées Linux, Windows, Autres (pfSense)");
            Assert.That(options.Storages.Single(s => s.Node == node && s.Storage == NewVmRules.DefaultStorage(options.Storages, node, 50)).Shared,
                Is.True, "stockage partagé proposé d'office");
            Assert.That(options.Defaults is { Cores: 2, MemoryGb: 4, DiskGb: 50, IpFrom: 2, IpTo: 254, DhcpStart: 151, DhcpEnd: 199 }, Is.True);
            Assert.That(options.Cpu is { Best: "EPYC-Milan", Unread: null }, Is.True, "EPYC 7313P sur tous les hôtes : leur modèle nommé");
            Assert.That(options.Cpu.Hosts, Is.EqualTo(options.Nodes.Count));
            Assert.That(options.Cpu.Choices, Does.Contain("x86-64-v3").And.Not.Contain("x86-64-v4").And.Not.Contain(CpuTypeRules.Host));
        });
    }

    [Test]
    public async Task Create_WhenLinuxIso_ShouldCreateAnEmptyVmOnTheVnetAndStartIt()
    {
        var options = await OptionsAsync();
        var vnet = options.Vnets.Single(v => v.Name == "v201");
        var request = Request(options, vnet.Name, vnet.SuggestedOctet!.Value) with { Start = true };

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 23201002);
        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/23201002", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(vnet.SuggestedVmId, Is.EqualTo(23201002), "172.23.201.2 → 23201002");
            Assert.That(guest.Summary.Name, Is.EqualTo(request.Name));
            Assert.That(guest.Summary.Status, Is.EqualTo("running"));
            Assert.That(config["net0"], Does.Contain("bridge=v201").And.Not.Contain("tag="));
            Assert.That(config["scsi0"], Does.StartWith("ceph-vm:vm-23201002-disk-0").And.Contain("size=32G"), "disque neuf sur le stockage choisi");
            Assert.That(config["ide2"], Does.StartWith($"{Debian},media=cdrom"));
            Assert.That(config["ostype"], Is.EqualTo("l26"));
            Assert.That(config["cpu"], Is.EqualTo("EPYC-Milan"), "le meilleur type commun aux hôtes, jamais kvm64");
            Assert.That(config["boot"], Is.EqualTo("order=scsi0;ide2"));
            Assert.That((config["cores"], config["memory"]), Is.EqualTo(("2", "4096")));
            Assert.That(config.ContainsKey("ide0"), Is.False);
        });
    }

    [Test]
    public async Task Create_WhenPoolAndTags_ShouldPlaceTheVmInThePoolWithItsTags()
    {
        _Factory.FakePveState.CreatePool("pool-nv", "test");
        var options = await OptionsAsync();
        var request = Request(options, "v200", 40) with { Pool = "pool-nv", Tags = ["prod", "web-1"] };

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 23200040);
        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/23200040", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(guest.Summary.Pool, Is.EqualTo("pool-nv"));
            Assert.That(config["tags"], Is.EqualTo("prod;web-1"));
            Assert.That(config.ContainsKey("pool"), Is.False, "le pool n'est pas une clé de la configuration");
        });
    }

    [Test]
    public async Task Create_WhenTagOrPoolInvalid_ShouldRefuse()
    {
        var options = await OptionsAsync();

        var (badTag, _) = await PostAsync(Request(options, "v200", 41) with { Tags = ["Pas Valide"] });
        var (unknownPool, _) = await PostAsync(Request(options, "v200", 42) with { Pool = "pool-inconnu" });

        Assert.Multiple(() =>
        {
            Assert.That(badTag, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(unknownPool, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task Create_WhenWindowsIso_ShouldAttachTheVirtioDrivers()
    {
        var options = await OptionsAsync();
        var request = Request(options, "v202", 2, Windows);

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 23202002);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["ostype"], Is.EqualTo("win11"));
            Assert.That(config["ide0"], Does.StartWith("local:iso/virtio-win-0.1.262.iso,media=cdrom"));
            Assert.That(config["scsi0"], Does.StartWith("ceph-vm:vm-23202002-disk-0"));
        });
    }

    [Test]
    public async Task Create_WhenTheNumberIsInTheDhcpRange_ShouldRefuse()
    {
        var options = await OptionsAsync();

        var check = (await _Client.GetFromJsonAsync<ApiResponse<NewVmCheckDto>>($"{Root}/check?vnet=v203&octet=160", ApiFactory.Json))!.Data!;
        var (status, message) = await PostAsync(Request(options, "v203", 160));

        Assert.Multiple(() =>
        {
            Assert.That(check.Refusal, Is.EqualTo("Plage DHCP"));
            Assert.That((status, message), Is.EqualTo((HttpStatusCode.BadRequest, "Plage DHCP")));
        });
    }

    [Test]
    public async Task Options_WhenTheSdnIsNotAppliedYet_ShouldGreyTheNewVnetHideTheDeletedOneAndRefuseToCreate()
    {
        var before = await OptionsAsync();
        var deleted = before.Vnets.Where(v => v.Tag >= 100).MaxBy(v => v.Tag)!;
        using var pve = _Factory.CreateFakePveClient();

        async Task SendAsync(HttpMethod method, string path, Dictionary<string, string>? form = null)
        {
            using var request = new HttpRequestMessage(method, $"api2/json/{path}") { Content = form is null ? null : new FormUrlEncodedContent(form) };
            using var response = await pve.SendAsync(request);
            Assert.That(response.IsSuccessStatusCode, Is.True, $"{method} {path} : {await response.Content.ReadAsStringAsync()}");
        }

        // VNet created with its subnet and VNet deleted, SDN not applied: Proxmox returns them as "new" and "deleted" with pending=1.
        await SendAsync(HttpMethod.Post, "cluster/sdn/vnets", new() { ["vnet"] = "vnet41", ["zone"] = "vlans", ["tag"] = "41", ["alias"] = "neuf" });
        await SendAsync(HttpMethod.Post, "cluster/sdn/vnets/vnet41/subnets", new() { ["subnet"] = "172.23.41.0/24", ["type"] = "subnet", ["gateway"] = "172.23.41.1" });
        await SendAsync(HttpMethod.Delete, $"cluster/sdn/vnets/{deleted.Name}");
        try
        {
            using var refresh = await _Client.GetAsync("/api/network?refresh=true");
            var options = await OptionsAsync();
            var (status, message) = await PostAsync(Request(options, "vnet41", 10));

            Assert.Multiple(() =>
            {
                Assert.That(options.Vnets.Select(v => v.Name), Does.Not.Contain("vnet41"), "pas encore appliqué : pas choisissable");
                Assert.That(options.UnusableVnets.SingleOrDefault(v => v.Name == "vnet41") is { Tag: 41, Alias: "neuf", NotApplied: true, Reason: "SDN pas encore appliqué : Appliquer" },
                    Is.True, "grisé avec sa raison");
                Assert.That(options.Vnets.Concat<object>(options.UnusableVnets).Count(), Is.EqualTo(before.Vnets.Count + before.UnusableVnets.Count),
                    "le VNet supprimé en attente disparaît, le nouveau s'ajoute");
                Assert.That(options.Vnets.Select(v => v.Name).Concat(options.UnusableVnets.Select(v => v.Name)), Does.Not.Contain(deleted.Name));
                Assert.That((status, message), Is.EqualTo((HttpStatusCode.BadRequest, "SDN pas encore appliqué : Appliquer")), "l'API revalide");
            });
        }
        finally
        {
            await SendAsync(HttpMethod.Post, "cluster/sdn/vnets",
                new() { ["vnet"] = deleted.Name, ["zone"] = "vlans", ["tag"] = $"{deleted.Tag}", ["alias"] = deleted.Alias! });
            await SendAsync(HttpMethod.Delete, "cluster/sdn/vnets/vnet41/subnets/vlans-172.23.41.0-24");
            await SendAsync(HttpMethod.Delete, "cluster/sdn/vnets/vnet41");
            using var restored = await _Client.GetAsync("/api/network?refresh=true");
        }
    }

    [Test]
    public async Task Create_WhenIpIsAlreadyUsed_ShouldRefuseWithAShortMessage()
    {
        var options = await OptionsAsync();

        // 172.23.200.10: acme-app-01 (VM 5000) on acme's VLAN.
        var check = (await _Client.GetFromJsonAsync<ApiResponse<NewVmCheckDto>>($"{Root}/check?vnet=v200&octet=10", ApiFactory.Json))!.Data!;
        var (status, message) = await PostAsync(Request(options, "v200", 10));

        Assert.Multiple(() =>
        {
            Assert.That(check.VmId, Is.EqualTo(23200010));
            Assert.That(check.Refusal, Does.StartWith("prise par acme-app-01 sur "), "qui tient l'adresse");
            Assert.That((status, message), Is.EqualTo((HttpStatusCode.Conflict, check.Refusal)));
        });
    }

    [Test]
    public async Task Check_WhenTheVmIpRangeIsNarrowed_ShouldRefuseOutsideItAndNeverLetItsBoundsCross()
    {
        var from = $"/api/settings/{NouvelleVmSettings.VmIpFrom.Key}";
        var to = $"/api/settings/{NouvelleVmSettings.VmIpTo.Key}";
        try
        {
            (await _Client.PutAsJsonAsync(to, new SettingUpdateRequest { Value = "149" })).EnsureSuccessStatusCode();
            (await _Client.PutAsJsonAsync(from, new SettingUpdateRequest { Value = "50" })).EnsureSuccessStatusCode();
            using var crossed = await _Client.PutAsJsonAsync(from, new SettingUpdateRequest { Value = "200" });
            using var crossedBack = await _Client.PutAsJsonAsync(to, new SettingUpdateRequest { Value = "40" });
            var options = await OptionsAsync();
            var below = (await _Client.GetFromJsonAsync<ApiResponse<NewVmCheckDto>>($"{Root}/check?vnet=v204&octet=20", ApiFactory.Json))!.Data!;
            var above = (await _Client.GetFromJsonAsync<ApiResponse<NewVmCheckDto>>($"{Root}/check?vnet=v204&octet=160", ApiFactory.Json))!.Data!;
            var (status, message) = await PostAsync(Request(options, "v204", 20));

            Assert.Multiple(() =>
            {
                Assert.That((crossed.StatusCode, crossedBack.StatusCode), Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)), "de jamais après à");
                Assert.That(options.Defaults is { IpFrom: 50, IpTo: 149 }, Is.True);
                Assert.That(options.Vnets.Select(v => v.SuggestedOctet).OfType<int>(), Has.All.InRange(50, 149), "1re IP libre dans la plage");
                Assert.That((below.Refusal, above.Refusal), Is.EqualTo(("De 50 à 149", "De 50 à 149")));
                Assert.That((status, message), Is.EqualTo((HttpStatusCode.BadRequest, "De 50 à 149")), "l'API refuse aussi");
            });
        }
        finally
        {
            await _Client.DeleteAsync(from);
            await _Client.DeleteAsync(to);
        }
    }

    [Test]
    public async Task Create_WhenTheIsoIsMissingOrTheStorageTooSmall_ShouldRefuse()
    {
        var options = await OptionsAsync();

        var missing = await PostAsync(Request(options, "v204", 2, "local:iso/absente.iso"));
        var tooSmall = await PostAsync(Request(options, "v204", 2) with { Storage = "local-lvm", DiskGb = 4000 });

        Assert.Multiple(() =>
        {
            Assert.That(missing, Is.EqualTo((HttpStatusCode.BadRequest, "ISO introuvable sur ce nœud.")));
            Assert.That(tooSmall, Is.EqualTo((HttpStatusCode.Conflict, "Place insuffisante, il manque 3410 Go sur local-lvm")));
        });
    }

    [Test]
    public async Task Check_WhenTheLastNetworkReadWasUnreachable_ShouldReadAgainBeforeTrustingIt()
    {
        // Network report read while the datacenter was unreachable: no known address, 172.23.200.10 would pass as free.
        _Factory.Network.Kill("fake-pve.test");
        try
        {
            using var stale = await _Client.GetAsync("/api/network?refresh=true");
        }
        finally
        {
            _Factory.Network.Revive("fake-pve.test");
        }

        var check = (await _Client.GetFromJsonAsync<ApiResponse<NewVmCheckDto>>($"{Root}/check?vnet=v200&octet=10", ApiFactory.Json))!;

        Assert.That(check.Data?.Refusal, Does.StartWith("prise par acme-app-01"), check.Error?.Message);
    }

    [Test]
    public async Task Create_WhenFromACloudTemplate_ShouldCloneSetTheNetworkWriteTheFirstConfigurationAndGrowTheDisk()
    {
        const string key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl equipe";
        var options = await OptionsAsync();
        var request = Request(options, "vnet20", 30) with
        {
            Iso = "", Template = 9010, DiskGb = 20, CloudInitUser = "debian", CloudInitKeys = [key], CloudInitDns = "172.23.0.53", CloudInitUpgrade = false
        };

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 2320030);

        Assert.Multiple(() =>
        {
            Assert.That(options.Templates.Select(t => t.Name), Does.Contain("tpl-debian13-cloud"));
            Assert.That(options.Templates.Single(t => t.Name == "tpl-alma9-cloud").Ready, Is.False, "incomplet : montré grisé, pas écarté");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps.Select(s => s.Label), Has.Some.StartsWith("Cloner tpl-debian13-cloud"));
            Assert.That(config["net0"], Does.Contain("bridge=vnet20"));
            Assert.That(config["ipconfig0"], Is.EqualTo("ip=172.23.20.30/24,gw=172.23.20.1"));
            Assert.That((config["ciuser"], config["nameserver"], config["ciupgrade"]), Is.EqualTo(("debian", "172.23.0.53", "0")));
            Assert.That(Uri.UnescapeDataString(config["sshkeys"]), Does.Contain("AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl"));
            Assert.That(config["scsi0"], Does.Contain("size=20G"), "3 Go du template agrandis à 20");
            Assert.That(config.ContainsKey("template"), Is.False);
        });
    }

    /// <summary>A clone of a ready-to-use template keeps neither the pret-a-l-emploi tag, nor the note, nor the template mark.</summary>
    [Test]
    public async Task Create_WhenFromAReadyTemplate_ShouldDropItsTagAndMark()
    {
        var options = await OptionsAsync();
        var node = options.Templates.Single(t => t.VmId == 9010).Node;
        using var pve = _Factory.CreateFakePveClient();
        var before = await ReadConfigAsync(node, 9010);
        await SetTemplateAsync(pve, node, "web;pret-a-l-emploi", "Debian prête\nwilco-pret=debian-13;date=2026-11-05");
        try
        {
            var request = Request(await OptionsAsync(), "vnet20", 47) with { Iso = "", Template = 9010, DiskGb = 20, CloudInitUser = "debian", CloudInitUpgrade = false };
            var job = await CreateAsync(request);
            var config = await ReadConfigAsync(request.Node, 2320047);

            Assert.Multiple(() =>
            {
                Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
                Assert.That(config.GetValueOrDefault("tags"), Is.EqualTo("web"), "étiquette du modèle retirée, les autres gardées");
                Assert.That(config.GetValueOrDefault("description") ?? "", Is.Empty, "note et marque du modèle jamais copiées");
            });
        }
        finally
        {
            await SetTemplateAsync(pve, node, before.GetValueOrDefault("tags") ?? "", before.GetValueOrDefault("description") ?? "");
        }
    }

    private static async Task SetTemplateAsync(HttpClient pve, string node, string tags, string description)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["tags"] = tags, ["description"] = description });
        (await pve.PutAsync($"api2/json/nodes/{node}/qemu/9010/config", form)).EnsureSuccessStatusCode();
    }

    /// <summary>Cloud-init account omitted (create_vm of the MCP server, optional parameter): the one the window offers, no more refusal.</summary>
    [Test]
    public async Task Create_WhenFromACloudTemplateWithoutAccount_ShouldUseTheAccountTheWindowProposes()
    {
        var options = await OptionsAsync();
        var request = Request(options, "vnet20", 33) with { Iso = "", Template = 9010, DiskGb = 20, CloudInitUser = "", CloudInitUpgrade = false };

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 2320033);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["ciuser"], Is.EqualTo(CloudImages.TemplateUser(options.Templates.Single(t => t.VmId == 9010), "debian")));
        });
    }

    [Test]
    public async Task Create_WhenTheTemplateHasNoAgentAndDhcpIsAsked_ShouldCloneItWithADhcpFirstConfiguration()
    {
        var options = await OptionsAsync();
        var request = Request(options, "vnet20", 31) with { Iso = "", Template = 9011, DiskGb = 20, CloudInitUser = "almalinux", CloudInitUpgrade = false, Dhcp = true };

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 2320031);

        // Cloud-init drive = ready to use (IP and name set by Wilco); without an agent, no waiting for the IP.
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["ipconfig0"], Is.EqualTo("ip=dhcp"));
            Assert.That(job.Steps.Select(s => s.Label), Has.None.StartsWith("Attendre l'IP"));
        });
    }

    [Test]
    public async Task Create_WhenExtraDisksAreAsked_ShouldAddThemBeforeStartingAndRefuseWhenTheyDoNotFit()
    {
        var options = await OptionsAsync();
        var request = Request(options, "v204", 3) with
        {
            Start = true, ExtraDisks = [new NewVmDiskRequest("ceph-vm", 20), new NewVmDiskRequest("ceph-vm", 10)]
        };

        var tooBig = await PostAsync(request with { ExtraDisks = [new NewVmDiskRequest("local-lvm", 4000)] });
        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 23204003);

        Assert.Multiple(() =>
        {
            Assert.That(tooBig.Status, Is.Not.EqualTo(HttpStatusCode.OK), "un disque en plus qui ne tient pas : refusé avant le job");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["scsi1"], Does.Contain("size=20G"));
            Assert.That(config["scsi2"], Does.Contain("size=10G"));
            Assert.That(job.Steps[^1].Label, Does.StartWith("Démarrer"), "disques ajoutés avant le démarrage");
        });
    }

    [Test]
    public async Task CreateContainer_WhenTheTemplateIsThere_ShouldCreateItOnTheVnetWithItsMountsAndStartIt()
    {
        var options = await OptionsAsync();
        var node = options.Nodes.First(n => n.Online).Name;
        var template = options.ContainerTemplates.First(t => t.Node == node);
        var request = new NewLxcRequest
        {
            Name = "netbox", Template = template.VolId, Vnet = "v204", Octet = 4, Node = node, Storage = "ceph-vm", DiskGb = 8, Cores = 1, MemoryMb = 1536,
            Mounts = [new NewLxcMountRequest("ceph-vm", 20, "/data")], Password = "secret-root", Start = true
        };

        var badMount = await PostContainerAsync(request with { Mounts = [new NewLxcMountRequest("ceph-vm", 20, "/etc")] });
        var noAccess = await PostContainerAsync(request with { Password = null });
        var job = await CreateContainerAsync(request);
        var config = await ReadConfigAsync(node, 23204004, "lxc");

        Assert.Multiple(() =>
        {
            Assert.That(options.Appliances, Is.Not.Empty, "modèles du dépôt");
            Assert.That(badMount.Status, Is.EqualTo(HttpStatusCode.BadRequest), "point de montage dans un dossier du système");
            Assert.That(noAccess.Status, Is.EqualTo(HttpStatusCode.BadRequest), "ni mot de passe ni clé");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["hostname"], Is.EqualTo("netbox"));
            Assert.That(config["net0"], Does.Contain("bridge=v204").And.Contain("ip=172.23.204.4/"));
            Assert.That(config["mp0"], Does.Contain("mp=/data").And.Contain("size=20G").And.Contain("backup=1"));
            Assert.That((config["unprivileged"], config["memory"]), Is.EqualTo(("1", "1536")));
            Assert.That(config.ContainsKey("password"), Is.False, "le mot de passe ne reste pas dans la configuration");
        });
    }

    [Test]
    public async Task CreateContainer_WhenTheTemplateIsMissing_ShouldDownloadItFirst()
    {
        var options = await OptionsAsync();
        var node = options.Nodes.First(n => n.Online).Name;
        var appliance = options.Appliances.First(a => options.ContainerTemplates.All(t => !t.VolId.EndsWith(a.Template, StringComparison.Ordinal)));
        var request = new NewLxcRequest
        {
            Name = "alpine1", Appliance = appliance.Template, DownloadStorage = "local", Vnet = "v204", Octet = 5, Node = node, Storage = "ceph-vm", DiskGb = 4,
            Cores = 1, MemoryMb = 512, SshKeys = ["ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl alice"], Start = false
        };

        var job = await CreateContainerAsync(request);
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
        var config = await ReadConfigAsync(node, 23204005, "lxc");

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps[0].Label, Does.StartWith("Télécharger le modèle"));
            Assert.That(config["hostname"], Is.EqualTo("alpine1"));
        });
    }

    /// <summary>Production armed by passkey: one signature of the window, and the whole job goes through (VM, clone, container).</summary>
    [Test]
    public async Task Create_WhenTheWindowIsSigned_ShouldGoThroughToTheStart()
    {
        var options = await OptionsAsync();
        var node = options.Nodes.First(n => n.Online).Name;
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            async Task<string> CreateAsync(string tool, string path, object request)
            {
                await ProductionPasskeyTestSetup.SignAsync(_Client, production.Id, PasskeyPlan.ForTool(tool));
                var response = await _Client.PostAsJsonAsync($"/api/datacenters/{production.Id}/new-vm{path}", request, ApiFactory.Json);
                var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
                if (body.Data is not { } launched)
                    return body.Error!.Message;
                var job = await WaitForJobAsync(launched.Id);
                return $"{job.State} {string.Join(" | ", job.Steps.Where(s => s.State != JobState.Ok).Select(s => $"{s.Label} : {s.Message}"))}";
            }

            var vm = await CreateAsync(ToolIds.NewVm, "", Request(options, "v204", 41) with { Start = true, ExtraDisks = [new NewVmDiskRequest("ceph-vm", 20)] });
            var clone = await CreateAsync(ToolIds.NewVm, "", Request(options, "vnet20", 42) with
            {
                Iso = "", Template = 9010, DiskGb = 20, CloudInitUser = "debian", CloudInitUpgrade = false, Start = true
            });
            var container = await CreateAsync(ToolIds.NewLxc, "/lxc", new NewLxcRequest
            {
                Name = "signed", Template = options.ContainerTemplates.First(t => t.Node == node).VolId, Vnet = "v204", Octet = 43, Node = node, Storage = "ceph-vm",
                DiskGb = 8, Cores = 1, MemoryMb = 1536, Password = "secret-root", Start = true
            });

            Assert.That(new[] { vm, clone, container }, Is.All.EqualTo("Ok "));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }

    [Test]
    public async Task Create_WhenCpuTypeDoesNotWorkOnEveryHost_ShouldRefuseIt()
    {
        var options = await OptionsAsync();
        var vnet = options.Vnets.Single(v => v.Name == "vnet20");

        var (status, message) = await PostAsync(Request(options, vnet.Name, 77) with { CpuType = "x86-64-v4" });

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(message, Does.Contain("x86-64-v4"));
        });
    }

    [Test]
    public async Task GuestCpuType_WhenWorseThanTheBest_ShouldSuggestItThenChangeOnlyTheType()
    {
        var url = $"/api/datacenters/{_Datacenter.Id}/guests/5000/cpu-type";
        var before = (await _Client.GetFromJsonAsync<ApiResponse<GuestCpuTypeDto>>(url, ApiFactory.Json))!.Data!;

        var response = await _Client.PutAsJsonAsync(url, new GuestCpuTypeRequest("EPYC-Milan"), ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestCpuTypeDto>>(url, ApiFactory.Json))!.Data!;
        var refused = await _Client.PutAsJsonAsync(url, new GuestCpuTypeRequest("x86-64-v4"), ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(before with { Choice = null }, Is.EqualTo(new GuestCpuTypeDto("kvm64", "EPYC-Milan", 3)), "sans « cpu » : kvm64 de Proxmox");
            Assert.That(before.Choice?.Choices, Does.Contain("EPYC-Milan"), "la liste des types permis suit pour la fenêtre Changer");
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That(after with { Choice = null }, Is.EqualTo(new GuestCpuTypeDto("EPYC-Milan", null, 3)), "plus rien à proposer");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "un type qui ne marche pas sur tous les hôtes");
        });
    }

    /// <summary>VMs in series: a job, one non-blocking subtask per VM, each with its name, IP and number.</summary>
    [Test]
    public async Task Create_WhenASeriesIsAsked_ShouldCreateEachVmInItsOwnSubTaskOfOneJob()
    {
        var options = await OptionsAsync();
        var series = NewVmSeriesRules.Propose("web-01", 11, 3, options.UsedNames);
        var request = Request(options, "v202", 11) with { Name = "web-01", Series = series };

        var job = await CreateAsync(request);
        var configs = new List<Dictionary<string, string>>();
        foreach (var vmId in new[] { 23202011, 23202012, 23202013 })
            configs.Add(await ReadConfigAsync(request.Node, vmId));

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Title, Is.EqualTo("Créer 3 VM : web-01 à web-03"));
            Assert.That(job.Phases.Select(p => (p.Label, p.Blocking)),
                Is.EqualTo(new[] { ("Créer web-01", false), ("Créer web-02", false), ("Créer web-03", false) }), "une VM en échec n'arrête pas les autres");
            Assert.That(configs.Select(c => c["name"]), Is.EqualTo(new[] { "web-01", "web-02", "web-03" }));
            Assert.That(configs.Select(c => c["net0"]), Has.All.Contain("bridge=v202"));
            Assert.That(job.Origin, Is.EqualTo($"/datacenters/{_Datacenter.Id}/vms/23202011?serie=23202011,23202012,23202013"));
            Assert.That(NewVmSeriesRules.Created(job)?.VmIds, Is.EqualTo(new[] { 23202011, 23202012, 23202013 }), "« Ajouter à » une sauvegarde pour les trois");
        });
    }

    [Test]
    public async Task Create_WhenASeriesIsWrong_ShouldRefuseBeforeTheJobAndFreeEveryNumber()
    {
        var options = await OptionsAsync();
        var request = Request(options, "v200", 20) with { Name = "api-01" };

        var repeated = await PostAsync(request with { Series = [new NewVmSeriesItem("api-01", 20), new("API-01", 21)] });
        var tooMany = await PostAsync(request with { Series = NewVmSeriesRules.Propose("api-01", 20, options.Defaults.SeriesMax + 1, []) });
        // 172.23.200.10: acme-app-01; the first one (.20) already reserved must be released.
        var taken = await PostAsync(request with { Series = [new NewVmSeriesItem("api-01", 20), new("api-02", 10)] });
        var check = (await _Client.GetFromJsonAsync<ApiResponse<NewVmCheckDto>>($"{Root}/check?vnet=v200&octet=20", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(repeated, Is.EqualTo((HttpStatusCode.BadRequest, "« api-01 » est deux fois dans la liste.")));
            Assert.That(tooMany, Is.EqualTo((HttpStatusCode.BadRequest, $"De 2 à {options.Defaults.SeriesMax} VM d'un coup.")));
            Assert.That(options.Defaults.SeriesMax, Is.EqualTo(10), "valeur neutre des Paramètres");
            Assert.That(taken.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(taken.Message, Does.StartWith("prise par acme-app-01"));
            Assert.That(check.Refusal, Is.Null, "numéro de la première libéré : aucun job lancé");
        });
    }

    private async Task<JobDto> CreateContainerAsync(NewLxcRequest request)
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/lxc", request, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Tool, Is.EqualTo(ToolIds.NewLxc));
        return await WaitForJobAsync(body.Data.Id);
    }

    private async Task<(HttpStatusCode Status, string? Message)> PostContainerAsync(NewLxcRequest request)
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/lxc", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        return (response.StatusCode, body?.Error?.Message);
    }

    private async Task<JobDto> CreateAsync(NewVmRequest request)
    {
        var response = await _Client.PostAsJsonAsync(Root, request, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Tool, Is.EqualTo(ToolIds.NewVm));
        return await WaitForJobAsync(body.Data.Id);
    }

    private async Task<(HttpStatusCode Status, string? Message)> PostAsync(NewVmRequest request)
    {
        var response = await _Client.PostAsJsonAsync(Root, request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        return (response.StatusCode, body?.Error?.Message);
    }

    private async Task<Dictionary<string, string>> ReadConfigAsync(string node, int vmId, string type = "qemu")
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/{type}/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 30);
}
