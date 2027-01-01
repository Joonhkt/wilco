using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Firewall tab of the VM page, against the fake Proxmox: read, enabled, a rule added at the top, an invalid rule refused
///     before Proxmox; each write audited.
/// </summary>
[TestFixture]
public sealed class GuestFirewallIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private const int VmId = 103;

    [Test]
    public async Task Firewall_WhenEnabledAndARuleIsAdded_ShouldBeReadBackAndAudited()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var url = $"/api/datacenters/{dc.Id}/guests/{VmId}/firewall";

        var before = await GetAsync<GuestFirewallDto>(client, url);
        var enable = await client.PutAsJsonAsync(url, new GuestFirewallEnableRequest { Enabled = true }, ApiFactory.Json);
        var add = await client.PostAsJsonAsync($"{url}/rules",
            new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "8443", Comment = "admin" }, ApiFactory.Json);
        var invalid = await client.PostAsJsonAsync($"{url}/rules", new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Dport = "8443" }, ApiFactory.Json);
        var after = await GetAsync<GuestFirewallDto>(client, url);
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?datacenterId={dc.Id}&action={AuditActions.Firewall}");

        Assert.Multiple(() =>
        {
            Assert.That(enable.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((int)invalid.StatusCode, Is.InRange(400, 499), "port sans protocole : refusé avant Proxmox");
            Assert.That(after.Enabled, Is.True);
            Assert.That(after.Rules, Has.Count.EqualTo(before.Rules.Count + 1));
            Assert.That(after.Rules[0].Dport, Is.EqualTo("8443"), "ajoutée en tête");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(2), "activation et règle tracées");
        });
    }

    [Test]
    public async Task Firewall_WhenTheDatacenterFirewallIsOff_ShouldSayTheVmFirewallHasNoEffect()
    {
        // Datacenter firewall off: Proxmox applies no rule, VM rules included; the tab must no longer say "Enabled" alone.
        // Writing the datacenter firewall goes through the maintenance key (rollback by the node).
        var factory = await _Hosts.GetAsync(settings: ApiFactory.NodeShell);
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await factory.JoinNodesAsync(client, dc.Id);
        var url = $"/api/datacenters/{dc.Id}/guests/{VmId}/firewall";

        var on = await GetAsync<GuestFirewallDto>(client, url);
        var off = await client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/firewall/options",
            new FirewallOptionsRequest { Enabled = false, PolicyIn = "DROP", PolicyOut = "ACCEPT" }, ApiFactory.Json);
        var after = await GetAsync<GuestFirewallDto>(client, url);

        Assert.Multiple(() =>
        {
            Assert.That(on.DatacenterEnabled, Is.True);
            Assert.That(off.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.DatacenterEnabled, Is.False);
        });
    }

    [Test]
    public async Task FirewallRules_WhenModifiedDisabledAndDeleted_ShouldKeepOrderAndRefuseAStaleDigest()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var url = $"/api/datacenters/{dc.Id}/guests/{VmId}/firewall";
        foreach (var port in new[] { "22", "443" })
            await client.PostAsJsonAsync($"{url}/rules", new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = port }, ApiFactory.Json);
        var read = await GetAsync<GuestFirewallDto>(client, url);
        var blindUpdate = await client.PutAsJsonAsync($"{url}/rules/0", new FirewallRuleRequest { Type = "in", Action = "DROP", Proto = "tcp", Dport = "443" }, ApiFactory.Json);
        var blindDelete = await client.DeleteAsync($"{url}/rules/0");

        // Firewall disabled (VM 103 with no firewall enabled here): the top rule (443) is modified then turned off without being deleted.
        var update = await client.PutAsJsonAsync($"{url}/rules/0",
            new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "8443", Comment = "web", Enabled = false, Digest = read.Digest },
            ApiFactory.Json);
        var stale = await client.DeleteAsync($"{url}/rules/1?digest={read.Digest}");
        var updated = await GetAsync<GuestFirewallDto>(client, url);
        var delete = await client.DeleteAsync($"{url}/rules/1?digest={updated.Digest}");
        var after = await GetAsync<GuestFirewallDto>(client, url);

        Assert.Multiple(() =>
        {
            Assert.That(read.Digest, Is.Not.Null.And.Not.Empty, "version lue avec la liste");
            Assert.That((blindUpdate.StatusCode, blindDelete.StatusCode), Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)), "sans version lue : refus");
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(updated.Rules[0], Has.Property(nameof(FirewallRuleDto.Dport)).EqualTo("8443").And.Property(nameof(FirewallRuleDto.Enabled)).False);
            Assert.That(updated.Rules[0].Comment, Is.EqualTo("web"));
            Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "liste changée depuis sa lecture : refus");
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Rules, Has.Count.EqualTo(read.Rules.Count - 1));
            Assert.That(after.Rules[0].Dport, Is.EqualTo("8443"), "les autres règles gardent leur ordre");
            Assert.That(after.Rules.Any(r => r.Dport == "22"), Is.False, "la règle n° 2 (22) est supprimée");
        });
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
