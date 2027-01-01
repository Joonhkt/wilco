using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive firewall actions through MCP against the fake Proxmox and its simulated key (the automatic rollback of the
///     firewall requires the maintenance key, hence this separate host): each action acts on the test datacenter, asks for the arming link in
///     production (scope and rule named), is refused without the right (refusal traced); the automatic rollback also protects the tool;
///     deleting without the retyped name is refused before any call; profile and access of the Network report stay in wilco, key never
///     returned.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class McpFirewallIntegrationTests
{
    private const string Node = "pve-node-01";
    private const string UnifiKey = "Mcp-cle-7c1";
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Production = null!;
    private string _Token = null!;
    private string _ReaderToken = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: ApiFactory.NodeShell);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        await ArmingApproval.AddPasskeyAsync(_Factory);
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Production = await ApiFactory.CreateDatacenterAsync(_Client);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{ServicesSettings.LinksWilcoAddress.Key}", new SettingUpdateRequest { Value = "172.21.3.2" });
        Assert.That(saved.IsSuccessStatusCode, Is.True);
        await _Factory.JoinNodesAsync(_Client, _Test.Id);
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "claude-pare-feu", Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        _Token = (await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        _ReaderToken = (await _Factory.Services.GetRequiredService<IApiTokenService>().CreateAsync(
            new AccessInputs("dev-lecteur@example.com", "lecteur@example.com", [UserRoles.Support], []), "Lecteur",
            new ApiTokenCreateRequest { Name = "lecteur", Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System,
            CancellationToken.None)).Token;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task ClusterFirewallWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        Dictionary<string, object?> Harmless(DatacenterDto dc, string comment, params (string Key, object? Value)[] more) =>
            On(dc, [("proto", "tcp"), ("dport", "9100"), ("source", "172.21.9.0/24"), ("comment", comment), .. more]);

        var set = await TextAsync(mcp, "add_firewall_ip_set", On(_Test, ("name", "mcp-ipset")));
        var nodeRule = await TextAsync(mcp, "add_firewall_node_rule", Harmless(_Test, "mcp-garde", ("node", Node)));
        var nodeRules = HostRules(Node);
        // wilco access lost after the write: the automatic rollback restores the old firewall, through MCP as on screen.
        var before = HostRules("pve-node-02");
        _Factory.FakePveState.FirewallCutsApi.Add("pve-node-02");
        var lost = await mcp.CallToolAsync("add_firewall_node_rule", Harmless(_Test, "mcp-retour", ("node", "pve-node-02")));
        _Factory.FakePveState.FirewallCutsApi.Remove("pve-node-02");
        var after = HostRules("pve-node-02");
        var asked = await TextAsync(mcp, "add_firewall_rule", Harmless(_Production, "mcp-prod"));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("add_firewall_ip_set", On(_Test, ("name", "mcp-ipset-r")));
        var firewall = (await _Client.GetFromJsonAsync<ApiResponse<ClusterFirewallDto>>($"/api/datacenters/{_Test.Id}/firewall", ApiFactory.Json))!.Data!;

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(set, Does.Contain("cluster").And.Contain(": fait."), set);
            Assert.That(firewall.IpSets.Select(s => s.Name), Does.Contain("mcp-ipset"), "liste créée dans Proxmox");
            Assert.That(nodeRule, Does.Contain("nodes/" + Node).And.Not.StartWith("Rien n'est fait"));
            Assert.That(nodeRules, Does.Contain("mcp-garde"), "règle gardée, accès de wilco revérifié");
            Assert.That(lost.IsError, Is.True, "accès perdu : refus");
            Assert.That(after, Is.EqualTo(before), "ancien pare-feu du nœud remis");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request.Gestures, Is.EqualTo("fw-rule-add"));
            Assert.That(request.VmNames, Is.EqualTo("cluster IN ACCEPT 172.21.9.0/24 → tcp/9100 « mcp-prod »"), "portée et règle voulue nommées dans la demande");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP add_firewall_ip_set"), Is.True, "refus tracé");
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.Firewall && a.Success), Is.True, "geste audité");
        });
    }

    private async Task<string> DigestAsync() => (await _Client.GetDataAsync<ClusterFirewallDto>($"/api/datacenters/{_Test.Id}/firewall")).Digest!;

    [Test]
    public async Task UpdateGroupRule_WhenTheListReadIsNotSaid_ShouldRefuseThenAcceptIt()
    {
        await using var mcp = await ConnectAsync(_Token);
        await _Factory.JoinNodesAsync(_Client, _Test.Id);
        (string, object?)[] change = [("group", "web"), ("pos", 0), ("comment", "mcp-groupe")];

        var blind = await mcp.CallToolAsync("update_firewall_group_rule", On(_Test, change));
        var stale = await mcp.CallToolAsync("update_firewall_group_rule", On(_Test, [.. change, ("digest", "ancienne")]));
        var done = await TextAsync(mcp, "update_firewall_group_rule", On(_Test, [.. change, ("digest", await DigestAsync())]));

        Assert.That((blind.IsError, stale.IsError), Is.EqualTo(((bool?)true, (bool?)true)));
        Assert.That(done, Does.Contain(": fait."));
    }

    [Test]
    public async Task UpdateRule_WhenAnotherRuleTookItsPlaceSinceTheApproval_ShouldLeaveItAsIs()
    {
        await using var mcp = await ConnectAsync(_Token);
        await _Factory.JoinNodesAsync(_Client, _Production.Id);
        // Both datacenters read the same fake cluster: a rule added through the test one also moves those of the production one.
        Dictionary<string, object?> Added(string comment, string port) => On(_Test, ("proto", "tcp"), ("dport", port), ("source", "172.21.9.0/24"), ("comment", comment));
        await TextAsync(mcp, "add_firewall_rule", Added("mcp-visee", "9201"));
        var digest = await DigestAsync();
        var wanted = On(_Production, ("digest", digest), ("pos", 0), ("type", "in"), ("action", "ACCEPT"), ("enabled", true), ("proto", "tcp"), ("dport", "9203"), ("source", "172.21.9.0/24"), ("comment", "mcp-changee"));
        await TextAsync(mcp, "update_firewall_rule", wanted);
        var request = await PendingAsync(_Production.Id);
        await TextAsync(mcp, "add_firewall_rule", Added("mcp-arrivee", "9202"));
        var granted = await ArmingApproval.GrantAsync(_Client, $"/api/datacenters/{_Production.Id}/arming-requests/{request.Id}/grant");

        var again = await mcp.CallToolAsync("update_firewall_rule", wanted);
        var rules = await CommentsAsync();
        // The rule approved, back at its position: the approval applies to it.
        await TextAsync(mcp, "delete_firewall_rule", On(_Test, ("pos", 0), ("confirmName", _Test.Name), ("digest", await DigestAsync())));
        var listed = await TextAsync(mcp, "get_firewall", On(_Production));
        var applied = await TextAsync(mcp, "update_firewall_rule", wanted);
        var after = await CommentsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted));
            Assert.That(request.VmNames, Does.Contain("mcp-visee").And.Contain("mcp-changee"), "règle remplacée et règle voulue nommées");
            Assert.That(rules.Take(2), Is.EqualTo(new[] { "mcp-arrivee", "mcp-visee" }), string.Concat(again.Content.OfType<TextContentBlock>().Select(c => c.Text)));
            Assert.That(listed, Does.Contain(digest), "version donnée par la lecture");
            Assert.That(applied, Does.Contain(": fait."));
            Assert.That(after[0], Is.EqualTo("mcp-changee"));
        });
    }

    private async Task<IReadOnlyList<string?>> CommentsAsync() =>
        [.. (await _Client.GetFromJsonAsync<ApiResponse<ClusterFirewallDto>>($"/api/datacenters/{_Test.Id}/firewall", ApiFactory.Json))!.Data!.Rules.Select(r => r.Comment)];

    [Test]
    public async Task ClusterFirewallDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        await TextAsync(mcp, "add_firewall_ip_set", On(_Test, ("name", "mcp-ipset-del")));
        var requests = await RequestCountAsync();

        var wrongSet = await mcp.CallToolAsync("delete_firewall_ip_set", On(_Production, ("name", "mcp-ipset-del"), ("confirmName", "mcp-ipset")));
        var wrongRule = await mcp.CallToolAsync("delete_firewall_rule", On(_Production, ("pos", 0), ("confirmName", "autre"), ("digest", "d")));
        var wrongGroup = await mcp.CallToolAsync("delete_firewall_group_rule", On(_Production, ("group", "web"), ("pos", 0), ("confirmName", "webs"), ("digest", "d")));
        var requestsAfter = await RequestCountAsync();
        var deleted = await TextAsync(mcp, "delete_firewall_ip_set", On(_Test, ("name", "mcp-ipset-del"), ("confirmName", "mcp-ipset-del")));
        var firewall = (await _Client.GetFromJsonAsync<ApiResponse<ClusterFirewallDto>>($"/api/datacenters/{_Test.Id}/firewall", ApiFactory.Json))!.Data!;

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(new[] { wrongSet, wrongRule, wrongGroup }.Select(r => r.IsError), Is.All.True, "nom recopié faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_firewall_group_rule"), Is.True, "refus tracé");
            Assert.That(deleted, Does.Contain(": fait."));
            Assert.That(firewall.IpSets.Select(s => s.Name), Does.Not.Contain("mcp-ipset-del"), "nom juste : supprimée");
        });
    }

    [Test]
    public async Task NetworkAccessAndProfileWrites_WhenSavedOrDeleted_ShouldStayInWilcoNeverReturnTheKeyAndAskTheTypedName()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var profile = await TextAsync(mcp, "create_firewall_profile", new Dictionary<string, object?>
        {
            ["name"] = "Profil MCP", ["rules"] = """[{"type":"in","action":"ACCEPT","proto":"tcp","dport":"8443","comment":"mcp"}]"""
        });
        var badJson = await mcp.CallToolAsync("create_firewall_profile", new Dictionary<string, object?> { ["name"] = "Profil faux", ["rules"] = "{pas du json" });
        var added = await TextAsync(mcp, "add_network_access_unifi", new Dictionary<string, object?> { ["name"] = "UniFi MCP", ["url"] = "https://unifi.example.com", ["apiKey"] = UnifiKey });
        var id = (await _Factory.Services.GetRequiredService<INetworkAccessStore>().GetUnifiAsync(CancellationToken.None)).Single(c => c.Name == "UniFi MCP").Id;
        var updated = await TextAsync(mcp, "update_network_access_unifi", new Dictionary<string, object?> { ["id"] = id, ["site"] = "bureau" });
        var wrong = await mcp.CallToolAsync("delete_network_access_unifi", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "UniFi" });
        var refused = await reader.CallToolAsync("add_network_access_unifi", new Dictionary<string, object?> { ["name"] = "UniFi R", ["url"] = "https://unifi.example.com", ["apiKey"] = "x" });
        var deleted = await TextAsync(mcp, "delete_network_access_unifi", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "UniFi MCP" });
        var left = await _Factory.Services.GetRequiredService<INetworkAccessStore>().GetUnifiAsync(CancellationToken.None);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(profile, Does.Contain("Profil MCP : fait.").And.Contain("8443"));
            Assert.That(badJson.IsError, Is.True, "règles illisibles : refusé");
            Assert.That(added + updated, Does.Contain("UniFi MCP : fait.").And.Not.Contain(UnifiKey), "clé jamais rendue");
            Assert.That(updated, Does.Contain("bureau"), "site changé, clé gardée");
            Assert.That(wrong.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_network_access_unifi"), Is.True, "nom faux : refus tracé");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP add_network_access_unifi"), Is.True, "droit manquant : refus tracé");
            Assert.That(deleted, Does.Contain(": fait."));
            Assert.That(left.Select(c => c.Name), Does.Not.Contain("UniFi MCP"));
        });
        Assert.That(audit.Where(a => (a.Details + a.EntityName + a.DetailParts).Contains(UnifiKey, StringComparison.Ordinal)), Is.Empty, "clé jamais notée à l'audit");
    }

    private IReadOnlyList<string?> HostRules(string node) => [.. _Factory.FakePveState.HostFirewallRules(node).Select(r => r["comment"] as string)];

    private static Dictionary<string, object?> On(DatacenterDto datacenter, params (string Key, object? Value)[] more)
    {
        var arguments = new Dictionary<string, object?> { ["datacenter"] = datacenter.Id };
        foreach (var (key, value) in more)
            arguments[key] = value;
        return arguments;
    }

    private async Task<McpClient> ConnectAsync(string token)
    {
        var http = _Factory.CreateClient();
        return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true));
    }

    private static async Task<string> TextAsync(McpClient mcp, string tool, Dictionary<string, object?> arguments)
    {
        var result = await mcp.CallToolAsync(tool, arguments);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.That(result.IsError, Is.Not.True, $"{tool} : {text}");
        return text;
    }

    private async Task<TokenArmingRequestRow> PendingAsync(string datacenterId)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.TokenArmingRequests.AsNoTracking().Where(r => r.DatacenterId == datacenterId && r.State == TokenArmingState.Pending)
            .OrderByDescending(r => r.Id).FirstAsync();
    }

    private async Task<int> RequestCountAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.TokenArmingRequests.CountAsync();
    }

    private async Task<List<AuditEntryRow>> AuditAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id).Take(2000).ToListAsync();
    }
}
