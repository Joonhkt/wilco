using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Firewall profiles, against the fake Proxmox: seeded templates, applied to a VM as a job (only the marked rules
///     replaced, the hand-written rule kept), automatic update on save, refusal of a profile that would cut wilco's
///     access to a node.
/// </summary>
[TestFixture]
public sealed class FirewallProfilesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private const int VmId = 103;

    [Test]
    public async Task Profiles_WhenAppliedToAVmThenEdited_ShouldReplaceOnlyTheirMarkedRules()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var vmUrl = $"/api/datacenters/{dc.Id}/guests/{VmId}/firewall";
        await client.PostAsJsonAsync($"{vmUrl}/rules", new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "9000", Comment = "à la main" },
            ApiFactory.Json);

        var profiles = await GetAsync<IReadOnlyList<FirewallProfileDto>>(client, "/api/firewall-profiles");
        // Name shown to the person: required by the application (identity checked again at each step).
        var vmName = (await GetAsync<GuestDetailDto>(client, $"/api/datacenters/{dc.Id}/guests/{VmId}")).Summary.Name;
        var target = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = VmId, GuestName = vmName };
        var request = new FirewallProfileApplyRequest
        {
            Targets = [target],
            Profiles = [new FirewallProfileChoice { Key = "site-web", Values = new Dictionary<string, string> { ["admin"] = "10.9.0.0/24" } }, new FirewallProfileChoice { Key = "sortie-minimale" }]
        };
        var preview = await PostAsync<FirewallProfilePreviewDto>(client, "/api/firewall-profiles/preview", request);
        // "Administration from" = unknown alias: refused as early as the preview, with its name (Proxmox set part of the rules).
        var unknownAlias = await PostAsync<FirewallProfilePreviewDto>(client, "/api/firewall-profiles/preview", request with
        {
            Profiles = [new FirewallProfileChoice { Key = "site-web", Values = new Dictionary<string, string> { ["admin"] = "abc" } }]
        });
        var applied = await PostAsync<FirewallProfileJobsDto>(client, "/api/firewall-profiles/apply", request);
        var job = await WaitAsync(client, applied.Jobs.Single().Id);
        var after = await GetAsync<GuestFirewallDto>(client, vmUrl);

        var web = profiles.Single(p => p.Key == "site-web");
        var edited = new FirewallProfileRequest
        {
            Name = web.Name, Description = web.Description, PolicyIn = web.PolicyIn, PolicyOut = web.PolicyOut, EnableFirewall = true,
            Rules = [.. web.Rules.Where(r => r.Macro != "HTTP")], Variables = web.Variables
        };
        var saved = await client.PutAsJsonAsync("/api/firewall-profiles/site-web", edited, ApiFactory.Json);
        var save = (await saved.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileSaveDto>>(ApiFactory.Json))!.Data!;
        await WaitAsync(client, save.Jobs.Single().Id);
        var updated = await GetAsync<GuestFirewallDto>(client, vmUrl);

        Assert.Multiple(() =>
        {
            Assert.That(profiles.Count(p => p.BuiltinKey is not null), Is.EqualTo(9), "modèles semés par la migration");
            Assert.That(preview.Targets.Single().Error, Is.Null);
            Assert.That(unknownAlias.Targets.Single().Error, Does.Contain("abc"));
            Assert.That(preview.Targets.Single().Lines.Count(l => l.State == FirewallProfileLineState.Kept), Is.GreaterThanOrEqualTo(1));
            Assert.That(job.State == JobState.Ok, Is.True, string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(after.Enabled, Is.True);
            Assert.That(after.PolicyOut, Is.EqualTo("DROP"));
            Assert.That(after.Rules.Count(r => FirewallProfileRules.KeyOf(r.Comment) == "site-web"), Is.EqualTo(web.Rules.Count));
            Assert.That(after.Rules.Count(r => r.Comment == "à la main"), Is.EqualTo(1), "la règle à la main reste");
            Assert.That(save.Profile.Version, Is.EqualTo(2));
            Assert.That(updated.Rules.Count(r => FirewallProfileRules.KeyOf(r.Comment) == "site-web"), Is.EqualTo(web.Rules.Count - 1), "mise à jour automatique");
            Assert.That(updated.Rules.Count(r => FirewallProfileRules.KeyOf(r.Comment) == "sortie-minimale"), Is.EqualTo(5), "l'autre profil n'est pas touché");
            Assert.That(updated.Rules.Count(r => r.Comment == "à la main"), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Apply_WhenTheSameProfileIsChosenTwice_ShouldRefuseIt()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var name = (await GetAsync<GuestDetailDto>(client, $"/api/datacenters/{dc.Id}/guests/{VmId}")).Summary.Name;

        using var twice = await client.PostAsJsonAsync("/api/firewall-profiles/apply", new FirewallProfileApplyRequest
        {
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = VmId, GuestName = name }],
            Profiles = [new FirewallProfileChoice { Key = "sortie-minimale" }, new FirewallProfileChoice { Key = "sortie-minimale" }]
        }, ApiFactory.Json);

        Assert.That(twice.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Profiles_WhenANodeRuleWouldCutWilco_ShouldBeRefusedInThePreview()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var address = await client.PutAsJsonAsync($"/api/settings/{ServicesSettings.LinksWilcoAddress.Key}", new SettingUpdateRequest { Value = "172.21.3.2" });
        var created = await client.PostAsJsonAsync("/api/firewall-profiles", new FirewallProfileRequest
        {
            Name = "Coupe tout", PolicyIn = "DROP", EnableFirewall = true, Rules = [new FirewallProfileRuleDto { Action = "DROP", Proto = "tcp", Dport = "8006,22" }]
        }, ApiFactory.Json);
        var profile = (await created.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileDto>>(ApiFactory.Json))!.Data!;
        var nodes = (await GetAsync<IReadOnlyList<DatacenterNodesDto>>(client, "/api/nodes")).Single(d => d.Datacenter.Id == dc.Id).Nodes;
        var preview = await PostAsync<FirewallProfilePreviewDto>(client, "/api/firewall-profiles/preview", new FirewallProfileApplyRequest
        {
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Node, DatacenterId = dc.Id, Node = nodes[0].Summary.Name }],
            Profiles = [new FirewallProfileChoice { Key = profile.Key }]
        });

        Assert.Multiple(() =>
        {
            Assert.That(address.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(preview.Targets.Single().Error, Is.Not.Null, "accès de wilco aux nœuds coupé");
        });
    }

    [Test]
    public async Task Profiles_WhenAnUpdateChangesAPolicyAndReplacesMarkedRules_ShouldWriteTheOptionsLast()
    {
        // Proxmox: a single version (digest) for the whole firewall file; writing the options first changed it, and the removal of the
        // marked rules that followed, sent with the version read, was refused ("file changed by other user").
        var factory = await _Hosts.GetAsync(settings: ApiFactory.NodeShell);
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await factory.JoinNodesAsync(client, dc.Id);
        var rules = new List<FirewallProfileRuleDto> { new() { Action = "ACCEPT", Proto = "tcp", Dport = "9100" } };
        var created = await PostAsync<FirewallProfileDto>(client, "/api/firewall-profiles", new FirewallProfileRequest { Name = "Sonde", Rules = rules });
        var applied = await PostAsync<FirewallProfileJobsDto>(client, "/api/firewall-profiles/apply", new FirewallProfileApplyRequest
        {
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Datacenter, DatacenterId = dc.Id }], Profiles = [new FirewallProfileChoice { Key = created.Key }]
        });
        var first = await WaitAsync(client, applied.Jobs.Single().Id);

        var saved = await client.PutAsJsonAsync($"/api/firewall-profiles/{created.Key}", new FirewallProfileRequest
            {
                Name = "Sonde", PolicyOut = "DROP", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9101" }]
            },
            ApiFactory.Json);
        var save = (await saved.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileSaveDto>>(ApiFactory.Json))!;
        var update = await WaitAsync(client, save.Data!.Jobs.Single().Id);
        var after = await GetAsync<ClusterFirewallDto>(client, $"/api/datacenters/{dc.Id}/firewall");

        Assert.Multiple(() =>
        {
            Assert.That(first.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", first.Steps.Select(s => s.Message)));
            Assert.That(update.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", update.Steps.Select(s => s.Message)));
            Assert.That(after.PolicyOut, Is.EqualTo("DROP"));
            Assert.That(after.Rules.Where(r => FirewallProfileRules.KeyOf(r.Comment) == created.Key).Select(r => r.Dport), Is.EqualTo(new[] { "9101" }));
        });
    }

    [Test]
    public async Task Profiles_WhenASavedPolicyContradictsAnotherProfileOnTheSameTarget_ShouldRefuseBeforeWritingAnything()
    {
        // Two profiles applied one after the other did not check each other: saving a profile whose output switched to DROP overwrote the
        // ACCEPT one of the other profile of the same target. Same refusal as the "Apply" window, target by target.
        var factory = await _Hosts.GetAsync(settings: ApiFactory.NodeShell);
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await factory.JoinNodesAsync(client, dc.Id);
        var target = new FirewallProfileTarget { Kind = FirewallTargetKind.Datacenter, DatacenterId = dc.Id };
        var open = await PostAsync<FirewallProfileDto>(client, "/api/firewall-profiles", new FirewallProfileRequest
            { Name = "Sortie ouverte", PolicyOut = "ACCEPT", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9200" }] });
        var probe = await PostAsync<FirewallProfileDto>(client, "/api/firewall-profiles", new FirewallProfileRequest
            { Name = "Sonde 2", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9100" }] });
        foreach (var profile in new[] { open, probe })
            await WaitAsync(client, (await PostAsync<FirewallProfileJobsDto>(client, "/api/firewall-profiles/apply",
                new FirewallProfileApplyRequest { Targets = [target], Profiles = [new FirewallProfileChoice { Key = profile.Key }] })).Jobs.Single().Id);

        var refused = await client.PutAsJsonAsync($"/api/firewall-profiles/{probe.Key}", new FirewallProfileRequest
            { Name = "Sonde 2", PolicyOut = "DROP", Rules = probe.Rules }, ApiFactory.Json);
        var body = (await refused.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileSaveDto>>(ApiFactory.Json))!;
        var unchanged = (await GetAsync<IReadOnlyList<FirewallProfileDto>>(client, "/api/firewall-profiles")).Single(p => p.Key == probe.Key);
        var same = await client.PutAsJsonAsync($"/api/firewall-profiles/{probe.Key}", new FirewallProfileRequest
            { Name = "Sonde 2", PolicyOut = "ACCEPT", Rules = probe.Rules }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(body.Error?.Message, Does.Contain("Sortie ouverte").And.Contain("Sonde 2"));
            Assert.That(unchanged.Version, Is.EqualTo(probe.Version), "rien enregistré");
            Assert.That(unchanged.PolicyOut, Is.Null);
            Assert.That(same.IsSuccessStatusCode, Is.True, "la même politique ne contredit rien");
        });
    }

    [Test]
    public async Task Profiles_WhenASavedProfileIsPosedOnAVanishedGuest_ShouldDropThatApplicationAndUpdateTheOthers()
    {
        // A deleted VM kept its application: saving started a failing step for it.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var created = await PostAsync<FirewallProfileDto>(client, "/api/firewall-profiles", new FirewallProfileRequest
            { Name = "Sonde 3", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9100" }] });
        var alive = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = VmId };
        var gone = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = 9999 };
        var store = factory.Services.GetRequiredService<IFirewallProfileStore>();
        await store.RecordAsync(alive, created.Key, created.Version, new Dictionary<string, string>(), "test", CancellationToken.None);
        await store.RecordAsync(gone, created.Key, created.Version, new Dictionary<string, string>(), "test", CancellationToken.None);

        var response = await client.PutAsJsonAsync($"/api/firewall-profiles/{created.Key}", new FirewallProfileRequest
            { Name = "Sonde 3", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9101" }] }, ApiFactory.Json);
        var save = (await response.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileSaveDto>>(ApiFactory.Json))!.Data!;
        var job = await WaitAsync(client, save.Jobs.Single().Id);
        var left = await store.ApplicationsAsync(created.Key, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(save.RemovedTargets, Is.EqualTo(1));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps, Has.Count.EqualTo(1), "une étape pour la VM qui existe, aucune pour l'autre");
            Assert.That(left.Select(a => a.Target.Id), Is.EqualTo(new[] { alive.Id }));
        });
    }

    [Test]
    public async Task Profiles_WhenTheirVmIsDeleted_ShouldBeForgottenAtTheNextInventoryRead()
    {
        // The new VM that reused number 108 had the old one's profiles ticked, and a modified profile would have
        // pushed its rules to it. Leftovers from before startup (absent number) and VMs deleted outside wilco: forgotten when the inventory is read.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var created = await PostAsync<FirewallProfileDto>(client, "/api/firewall-profiles", new FirewallProfileRequest
            { Name = "Sonde 4", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9102" }] });
        var store = factory.Services.GetRequiredService<IFirewallProfileStore>();
        var vm = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = VmId };
        var orphan = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = 9998 };
        await store.RecordAsync(vm, created.Key, created.Version, new Dictionary<string, string>(), "test", CancellationToken.None);
        await store.RecordAsync(orphan, created.Key, created.Version, new Dictionary<string, string>(), "test", CancellationToken.None);

        var guests = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests;
        var afterFirstRead = await TargetsAsync(store, created.Key, ids => !ids.Contains(orphan.Id));
        var fake = factory.FakePveState.Guest(guests.Single(g => g.VmId == VmId).Node, "qemu", VmId);
        fake.Status = "stopped";
        factory.FakePveState.Destroy(fake);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline
               && (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == VmId))
            await Task.Delay(200);
        var afterDeletion = await TargetsAsync(store, created.Key, ids => ids.Count == 0);

        Assert.Multiple(() =>
        {
            Assert.That(afterFirstRead, Is.EqualTo(new[] { vm.Id }), "n° absent à la première lecture : oublié ; VM présente : gardée");
            Assert.That(afterDeletion, Is.Empty, "VM supprimée : rien ne reste pour la VM qui reprendra son n°");
        });
    }

    /// <summary>Targets of a profile, read again until <paramref name="done" /> (the forgetting runs in the background) or 30 s.</summary>
    private static async Task<IReadOnlyList<string>> TargetsAsync(IFirewallProfileStore store, string key, Func<IReadOnlyList<string>, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var ids = (await store.ApplicationsAsync(key, CancellationToken.None)).Select(a => a.Target.Id).ToList();
            if (done(ids) || DateTime.UtcNow > deadline)
                return ids;
            await Task.Delay(200);
        }
    }

    private static Task<JobDto> WaitAsync(HttpClient client, string id) => client.WaitJobAsync(id, 60);

    private static Task<T> PostAsync<T>(HttpClient client, string url, object body) => client.PostDataAsync<T>(url, body);

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    [Test]
    public async Task ApplyProfiles_WhenDatacenterFirewallOff_ShouldStillCheckLockout()
    {
        // Datacenter firewall off: the profile that would cut 8006 and 22 the day it is turned on is refused as with the firewall on.
        var factory = await _Hosts.GetAsync(settings: ApiFactory.NodeShell);
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await factory.JoinNodesAsync(client, dc.Id);
        await client.PutAsJsonAsync($"/api/settings/{ServicesSettings.LinksWilcoAddress.Key}", new SettingUpdateRequest { Value = "172.21.3.2" });
        var off = await client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/firewall/options",
            new FirewallOptionsRequest { Enabled = false, PolicyIn = "DROP", PolicyOut = "ACCEPT" }, ApiFactory.Json);
        var created = await client.PostAsJsonAsync("/api/firewall-profiles", new FirewallProfileRequest
        {
            Name = "Coupe tout", PolicyIn = "DROP", EnableFirewall = true, Rules = [new FirewallProfileRuleDto { Action = "DROP", Proto = "tcp", Dport = "8006,22" }]
        }, ApiFactory.Json);
        var profile = (await created.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileDto>>(ApiFactory.Json))!.Data!;
        var nodes = (await GetAsync<IReadOnlyList<DatacenterNodesDto>>(client, "/api/nodes")).Single(d => d.Datacenter.Id == dc.Id).Nodes;

        var preview = await PostAsync<FirewallProfilePreviewDto>(client, "/api/firewall-profiles/preview", new FirewallProfileApplyRequest
        {
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Node, DatacenterId = dc.Id, Node = nodes[0].Summary.Name }],
            Profiles = [new FirewallProfileChoice { Key = profile.Key }]
        });

        Assert.Multiple(() =>
        {
            Assert.That(off.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(preview.Targets.Single().Error, Does.Contain("172.21.3.2"), "accès de wilco aux nœuds coupé au jour où le pare-feu s'allume");
        });
    }

    [Test]
    public async Task UpdateProfile_WhenAProductionTargetIsNotArmed_ShouldRefuseBeforeSaving()
    {
        // Saving updates the targets through armed writes: without arming, nothing is saved (otherwise version N+1 with no target up to date).
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        var created = await PostAsync<FirewallProfileDto>(client, "/api/firewall-profiles", new FirewallProfileRequest
            { Name = "Sonde 4", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9100" }] });
        var store = factory.Services.GetRequiredService<IFirewallProfileStore>();
        await store.RecordAsync(new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = VmId }, created.Key, created.Version,
            new Dictionary<string, string>(), "test", CancellationToken.None);

        var response = await client.PutAsJsonAsync($"/api/firewall-profiles/{created.Key}", new FirewallProfileRequest
            { Name = "Sonde 4", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9101" }] }, ApiFactory.Json);
        var unchanged = (await GetAsync<IReadOnlyList<FirewallProfileDto>>(client, "/api/firewall-profiles")).Single(p => p.Key == created.Key);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(unchanged.Version, Is.EqualTo(created.Version), "rien enregistré");
        });
    }
}
