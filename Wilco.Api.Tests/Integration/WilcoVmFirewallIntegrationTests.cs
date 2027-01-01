using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Firewall of a VM written so that nothing closes it by accident: the VM of wilco keeps its own port open, and a profile applied again
///     never removes its old rules before the new ones are in place.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class WilcoVmFirewallIntegrationTests
{
    private const int VmId = 103;
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task<(ApiFactory Factory, HttpClient Client, string DcId, string Url)> SetUpAsync(bool wilco)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        if (wilco)
        {
            var network = factory.Services.GetRequiredService<INetworkService>();
            await network.RefreshAllAsync(CancellationToken.None);
            var settings = factory.Services.GetRequiredService<ISettingsService>();
            await settings.SetAsync(ServicesSettings.LinksWilcoAddress.Key, network.LatestGuestIps(dc.Id).First(g => g.VmId == VmId).Ips[0], AppUser.System, CancellationToken.None);
            await settings.SetAsync(SecuritySettings.PublicAddress.Key, "https://wilco.example.com", AppUser.System, CancellationToken.None);
        }

        var url = $"/api/datacenters/{dc.Id}/guests/{VmId}/firewall";
        using var off = await client.PutAsJsonAsync(url, new GuestFirewallEnableRequest { Enabled = false }, ApiFactory.Json);
        while (await client.GetDataAsync<GuestFirewallDto>(url) is { Rules.Count: > 0 } read)
            using (var gone = await client.DeleteAsync($"{url}/rules/0?digest={read.Digest}"))
                gone.EnsureSuccessStatusCode();

        return (factory, client, dc.Id, url);
    }

    private static async Task<HttpStatusCode> EnableAsync(HttpClient client, string url)
    {
        using var response = await client.PutAsJsonAsync(url, new GuestFirewallEnableRequest { Enabled = true }, ApiFactory.Json);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> AddAsync(HttpClient client, string url, FirewallRuleRequest rule)
    {
        using var response = await client.PostAsJsonAsync($"{url}/rules", rule, ApiFactory.Json);
        return response.StatusCode;
    }

    private static readonly FirewallRuleRequest _Https = new() { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "443" };

    [Test]
    public async Task Enable_WhenTheVmCarriesWilcoAndNothingOpensItsPort_ShouldRefuseUntilARuleDoes()
    {
        var (_, client, _, url) = await SetUpAsync(wilco: true);
        using var _ = client;

        var bare = await EnableAsync(client, url);
        await AddAsync(client, url, new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "SSH" });
        await AddAsync(client, url, new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "Ping" });
        var sshOnly = await EnableAsync(client, url);
        await AddAsync(client, url, _Https);
        var open = await EnableAsync(client, url);
        using var removed = await client.DeleteAsync($"{url}/rules/0?digest={(await client.GetDataAsync<GuestFirewallDto>(url)).Digest}");
        var blocked = await AddAsync(client, url, new FirewallRuleRequest { Type = "in", Action = "DROP" });
        var after = await client.GetDataAsync<GuestFirewallDto>(url);

        Assert.Multiple(() =>
        {
            Assert.That(bare, Is.EqualTo(HttpStatusCode.Conflict), "politique DROP sans aucune règle");
            Assert.That(sshOnly, Is.EqualTo(HttpStatusCode.Conflict), "SSH et ping n'ouvrent pas wilco");
            Assert.That(open, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "la règle qui ouvre wilco ne part pas");
            Assert.That(blocked, Is.EqualTo(HttpStatusCode.Conflict), "ni une règle qui bloque tout avant elle");
            Assert.That(after.Rules, Has.Count.EqualTo(3));
        });
    }

    [Test]
    public async Task Enable_WhenAGroupIsTheOnlyRule_ShouldLookInsideTheGroup()
    {
        var (_, client, _, url) = await SetUpAsync(wilco: true);
        using var _ = client;
        // Group "web" of the fake Proxmox: 80 and 443 open to all.
        var added = await AddAsync(client, url, new FirewallRuleRequest { Type = "group", Action = "web" });

        Assert.That((added, await EnableAsync(client, url)), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
    }

    [Test]
    public async Task Group_WhenItIsWhatOpensTheVmOfWilco_ShouldKeepItsRule()
    {
        var (_, client, dc, url) = await SetUpAsync(wilco: true);
        using var _ = client;
        await AddAsync(client, url, new FirewallRuleRequest { Type = "group", Action = "web" });
        await EnableAsync(client, url);
        var root = $"/api/datacenters/{dc}/firewall";
        var before = await client.GetDataAsync<ClusterFirewallDto>(root);

        using var blocked = await client.PostAsJsonAsync($"{root}/groups/web/rules", new FirewallRuleRequest { Type = "in", Action = "DROP" }, ApiFactory.Json);
        var refusal = await blocked.Content.ReadAsStringAsync();
        var after = await client.GetDataAsync<ClusterFirewallDto>(root);

        Assert.Multiple(() =>
        {
            Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refusal, Does.Contain("8443"), "le refus nomme les ports de wilco");
            Assert.That(after.Groups.Single(g => g.Name == "web").RuleCount, Is.EqualTo(before.Groups.Single(g => g.Name == "web").RuleCount));
        });
    }

    [Test]
    public async Task Enable_WhenTheVmDoesNotCarryWilco_ShouldBeFree()
    {
        var (_, client, _, url) = await SetUpAsync(wilco: false);
        using var _ = client;

        Assert.That(await EnableAsync(client, url), Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Profile_WhenItWouldCloseTheVmOfWilco_ShouldFailAndWriteNothing()
    {
        var (_, client, dc, url) = await SetUpAsync(wilco: true);
        using var _ = client;

        var job = await ApplyAsync(client, dc, "ssh-seul");
        var after = await client.GetDataAsync<GuestFirewallDto>(url);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(after.Enabled, Is.False);
            Assert.That(after.Rules, Is.Empty);
        });
    }

    [Test]
    public async Task Profile_WhenProxmoxRefusesTheNewRules_ShouldLeaveTheOldOnesInPlace()
    {
        var (factory, client, dc, url) = await SetUpAsync(wilco: false);
        using var _ = client;
        var profile = await client.PostDataAsync<FirewallProfileDto>("/api/firewall-profiles", Probe("9100", "9200"));
        var first = await ApplyAsync(client, dc, profile.Key);

        // The second new rule is refused: the profile is only half written.
        var posts = 0;
        factory.FakePveState.OnWrite = (method, path) =>
            method == "POST" && path.EndsWith("/firewall/rules", StringComparison.Ordinal) && ++posts == 2 ? WriteFault.Refused : WriteFault.None;
        var update = await UpdateAsync(client, profile.Key, Probe("9101", "9201"));
        factory.FakePveState.OnWrite = null;
        var half = await client.GetDataAsync<GuestFirewallDto>(url);
        var again = await ApplyAsync(client, dc, profile.Key);
        var after = await client.GetDataAsync<GuestFirewallDto>(url);

        Assert.Multiple(() =>
        {
            Assert.That(first.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", first.Steps.Select(s => s.Message)));
            Assert.That(update.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(half.Rules.Select(r => r.Dport), Does.Contain("9100").And.Contain("9200"), "les anciennes règles ouvrent encore la VM");
            Assert.That(again.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", again.Steps.Select(s => s.Message)));
            Assert.That(after.Rules.Select(r => r.Dport), Is.EqualTo(new[] { "9101", "9201" }), "appliqué de nouveau : plus aucun doublon");
        });
    }

    [Test]
    public async Task Profile_WhenARuleIsAddedByHandMeanwhile_ShouldNotDeleteAnotherRuleInItsPlace()
    {
        var (factory, client, dc, url) = await SetUpAsync(wilco: false);
        using var _ = client;
        await AddAsync(client, url, _Https with { Comment = "à la main" });
        var profile = await client.PostDataAsync<FirewallProfileDto>("/api/firewall-profiles", Probe("9100"));
        await ApplyAsync(client, dc, profile.Key);

        // Somebody adds a rule in Proxmox while the profile is written: every position moves by one.
        var state = factory.FakePveState;
        var node = (await client.GetDataAsync<GuestDetailDto>($"/api/datacenters/{dc}/guests/{VmId}")).Summary.Node;
        var added = false;
        state.OnWrite = (method, path) =>
        {
            if (method == "POST" && path.EndsWith("/firewall/rules", StringComparison.Ordinal) && !added)
            {
                added = true;
                state.AddGuestFirewallRule(state.Guest(node, "qemu", VmId), new Dictionary<string, string> { ["type"] = "in", ["action"] = "ACCEPT", ["proto"] = "tcp", ["dport"] = "7000" });
            }

            return WriteFault.None;
        };
        await UpdateAsync(client, profile.Key, Probe("9101"));
        state.OnWrite = null;

        var ports = (await client.GetDataAsync<GuestFirewallDto>(url)).Rules.Select(r => r.Dport).ToList();
        Assert.That(ports, Does.Contain("7000").And.Contain("443").And.Contain("9101"));
    }

    private static FirewallProfileRequest Probe(params string[] ports) => new()
    {
        Name = "Sonde", EnableFirewall = true, Rules = [.. ports.Select(p => new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = p })]
    };

    private static async Task<JobDto> ApplyAsync(HttpClient client, string dc, string key)
    {
        var name = (await client.GetDataAsync<GuestDetailDto>($"/api/datacenters/{dc}/guests/{VmId}")).Summary.Name;
        var jobs = await client.PostDataAsync<FirewallProfileJobsDto>("/api/firewall-profiles/apply", new FirewallProfileApplyRequest
        {
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc, VmId = VmId, GuestName = name }],
            Profiles = [new FirewallProfileChoice { Key = key }]
        });
        return await EndedAsync(client, jobs.Jobs.Single().Id);
    }

    private static async Task<JobDto> UpdateAsync(HttpClient client, string key, FirewallProfileRequest request)
    {
        using var saved = await client.PutAsJsonAsync($"/api/firewall-profiles/{key}", request, ApiFactory.Json);
        var body = await saved.Content.ReadFromJsonAsync<ApiResponse<FirewallProfileSaveDto>>(ApiFactory.Json);
        return await EndedAsync(client, body!.Data!.Jobs.Single().Id);
    }

    private static Task<JobDto> EndedAsync(HttpClient client, string job) =>
        client.PollJobAsync(job, 60, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
}
