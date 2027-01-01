using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive Docker actions through MCP against the fake Proxmox and the played Docker hosts (hence this separate host): connecting
///     a host does not arm, as on screen; an armed action acts on the test datacenter and returns the request link in production (action,
///     host VM and stack or containers named); a group action first shows its preview; a token without the right and a wrong retyped name are
///     refused with a "MCP outil" trace; an account password never comes out, not even in the audit.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed partial class McpDockerIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Production = null!;
    private DockerCandidateDto _TestVm = null!;
    private string _Token = null!;
    private string _CommandsToken = null!;
    private string _ReaderToken = null!;

    [GeneratedRegex("previewId = ([0-9a-f]{12})")]
    private static partial Regex PreviewId();

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:SimulatedDocker"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        await ArmingApproval.AddPasskeyAsync(_Factory);
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Test.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var candidates = (await _Client.GetFromJsonAsync<ApiResponse<DockerOverviewDto>>("/api/docker", ApiFactory.Json))!.Data!.Candidates;
        _TestVm = await WebVmAsync(candidates, _Test);
        // Production on the same fake cluster, added after the Network report was read: its IPs are not in it, so those of the test remain
        // on a single VM (an address seen on two VMs is refused at connection). Its actions return the link before any call.
        _Production = await ApiFactory.CreateDatacenterAsync(_Client);
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "claude-docker", Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        _Token = (await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        // Writing the files of a stack, creating or applying it, is root in the guest: "Write everything" does not open it, the "commands" right is ticked on purpose.
        var withCommands = await _Client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "claude-docker-commandes", Scope = global::Entities.Services.ApiTokenScopes.WriteAll + "," + global::Entities.Services.ApiTokenScopes.CommandsGrant });
        _CommandsToken = (await withCommands.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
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
    public async Task DockerWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var key = await TextAsync(mcp, "key_docker", []);
        var tried = await TextAsync(mcp, "try_docker_host", Host(_Test));
        // Connect, test: without arming, as on screen.
        var saved = await TextAsync(mcp, "save_docker_host", Host(_Test));
        var tested = await TextAsync(mcp, "test_docker_host", On(_Test));
        // The key goes through the guest agent (without a password): armed in production, under the right to connect a Docker host.
        var asked = await TextAsync(mcp, "install_guest_command_docker_key", On(_Production, ("user", "wilco")));
        var request = await PendingAsync(_Production.Id);
        var wrong = await mcp.CallToolAsync("forget_docker_host", On(_Test, ("confirmName", "autre")));
        var refused = await reader.CallToolAsync("save_docker_host", Host(_Test));
        var forgotten = await TextAsync(mcp, "forget_docker_host", On(_Test, ("confirmName", _TestVm.VmName)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(key, Does.Contain("ssh-"), "clé publique, jamais la privée");
            Assert.That(tried, Is.Not.Empty);
            Assert.That(saved + tested, Does.Not.StartWith("Rien n'est fait"));
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/"), "poser la clé en production : le lien");
            Assert.That(request is { Gestures: "guest-docker-key" } && request.VmIds.Contains(_TestVm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
                Is.True, "la VM hôte dans la demande");
            Assert.That(wrong.IsError, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(forgotten, Does.Contain(_TestVm.VmName));
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP forget_docker_host"), Is.True, "nom faux : refus tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_docker_host"), Is.True, "sans le droit : refus tracé");
        });
    }

    [Test]
    public async Task DockerHostWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_CommandsToken);
        await using var reader = await ConnectAsync(_ReaderToken);
        await TextAsync(mcp, "save_docker_host", Host(_Test));
        var read = (await _Client.GetFromJsonAsync<ApiResponse<DockerHostReadDto>>(
            $"/api/datacenters/{_Test.Id}/guests/{_TestVm.VmId}/docker/read", ApiFactory.Json))!.Data!;
        string[] two = [.. read.Containers.Where(c => c.State == "running").Take(2).Select(c => c.Name)];

        var preview = await TextAsync(mcp, "bulk_docker_host_power", On(_Test, ("action", "Restart"), ("containers", two)));
        var id = PreviewId().Match(preview).Groups[1].Value;
        var stale = await TextAsync(mcp, "bulk_docker_host_power", On(_Test, ("action", "Restart"), ("containers", two), ("previewId", "000000000000")));
        var done = await TextAsync(mcp, "bulk_docker_host_power", On(_Test, ("action", "Restart"), ("containers", two), ("previewId", id)));
        var unconfirmed = await mcp.CallToolAsync("change_docker_host", On(_Test, ("kind", "Stack"), ("name", "web"), ("action", "Remove")));
        var asked = await TextAsync(mcp, "apply_docker_host", On(_Production, ("stack", "web")));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("clean_docker_host", On(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(two, Has.Length.EqualTo(2));
            Assert.That(preview, Does.StartWith("Rien n'est fait").And.Contain(two[0]).And.Contain("running"), "aperçu d'abord : conteneurs et état");
            Assert.That(stale, Does.Contain("ont changé"), "identifiant d'un autre aperçu : nouvel aperçu, rien n'est lancé");
            Assert.That(done, Does.Contain("wait_job"), "test : le job est lancé");
            Assert.That(unconfirmed.IsError, Is.True, "supprimer sans le nom recopié");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/"), "appliquer en production : le lien");
            Assert.That(request is { Gestures: "docker-apply" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP change_docker_host"), Is.True, "nom absent : refus tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP clean_docker_host"), Is.True, "sans le droit : refus tracé");
        });
    }

    [Test]
    public async Task DockerRootWrites_WhenTheKeyHoldsWriteAllWithoutTheCommandsGrant_ShouldBeRefusedAndAudited()
    {
        await using var mcp = await ConnectAsync(_Token);

        var applied = await mcp.CallToolAsync("apply_docker_host", On(_Production, ("stack", "web")));
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(applied.IsError, Is.True, "appliquer une pile (root dans l'invité) sans le droit « commandes »");
            Assert.That(string.Concat(applied.Content.OfType<TextContentBlock>().Select(c => c.Text)), Does.Contain("n'a pas ce droit"));
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP apply_docker_host"), Is.True, "refus tracé");
        });
    }

    /// <summary>
    ///     Free command by an agent in production: the person approves the exact command (text and SHA-256 fingerprint on the request page), and
    ///     the approval covers this command only, once; another command, or the same one again, is a new request.
    /// </summary>
    [Test]
    public async Task RunGuestCommand_WhenOneCommandIsGranted_ShouldRunThatCommandOnceAndNothingElse()
    {
        const string command = "systemctl restart nginx\nrm -f /tmp/verrou";
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Production.Id}/{node}", null);
        await using var mcp = await ConnectAsync(_CommandsToken);

        var asked = await TextAsync(mcp, "run_guest_command", On(_Production, ("command", command)));
        var request = await PendingAsync(_Production.Id);
        var seen = (await _Client.GetFromJsonAsync<ApiResponse<TokenArmingRequestDto>>($"/api/datacenters/{_Production.Id}/arming-requests/{request.Id}", ApiFactory.Json))!.Data!;
        await ArmingApproval.GrantAsync(_Client, $"/api/datacenters/{_Production.Id}/arming-requests/{request.Id}/grant");
        var other = await AnswerAsync("rm -rf /srv");
        var ran = await AnswerAsync(command);
        var again = await AnswerAsync(command);

        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(other, Does.StartWith("Rien n'est fait"), "autre commande sur la même VM : nouvelle demande");
            Assert.That(ran, Does.Contain("guest-run"), "la commande accordée part vers le nœud");
            Assert.That(again, Does.StartWith("Rien n'est fait"), "accord valable une fois");
            Assert.That(seen.Summary, Does.Contain("systemctl restart nginx").And.Contain("rm -f /tmp/verrou")
                .And.Contain(global::Entities.Services.GuestCommandRules.Fingerprint(command)), "la commande entière et son empreinte, dans la page de la demande");
        });

        // The simulated node does not play a free command: its error ("guest-run … code 2") shows that the command was sent.
        async Task<string> AnswerAsync(string text)
        {
            var result = await mcp.CallToolAsync("run_guest_command", On(_Production, ("command", text)));
            return string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        }
    }

    [Test]
    public async Task DockerStackCopy_WhenTheKeyHoldsWriteAllWithoutTheCommandsGrant_ShouldBeRefusedByTheRouteAndByTheMcpTool()
    {
        var route = $"/api/datacenters/{_Test.Id}/guests/{_TestVm.VmId}/docker/stacks/copy";
        var body = new DockerStackCopyRequest { FromDatacenterId = _Production.Id, FromVmId = _TestVm.VmId, Stack = "web", Name = "web-2", Compose = "services: {}\n" };
        using var plain = _Factory.CreateClient();
        plain.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _Token);
        using var withCommands = _Factory.CreateClient();
        withCommands.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _CommandsToken);
        await using var mcp = await ConnectAsync(_Token);

        var refused = await plain.PostAsJsonAsync(route, body);
        var passed = await withCommands.PostAsJsonAsync(route, body);
        var tool = await mcp.CallToolAsync("copy_docker_host_stack",
            On(_Test, ("fromDatacenter", _Production.Id), ("fromVmId", _TestVm.VmId), ("stack", "web"), ("name", "web-2")));
        var refusedText = await refused.Content.ReadAsStringAsync();
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Forbidden), "copier une pile (root dans l'invité) sans le droit « commandes »");
            Assert.That(refusedText, Does.Contain("n'a pas ce droit"));
            Assert.That(passed.StatusCode, Is.Not.EqualTo(System.Net.HttpStatusCode.Forbidden), "avec le droit « commandes » la route n'est plus refusée pour ce motif");
            Assert.That(tool.IsError, Is.True);
            Assert.That(string.Concat(tool.Content.OfType<TextContentBlock>().Select(c => c.Text)), Does.Contain("n'a pas ce droit"), "l'outil MCP suit la même règle");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP copy_docker_host_stack"), Is.True, "refus tracé");
        });
    }

    /// <summary>Proposed VM of the datacenter whose played host carries the web stacks, its address read by the Network report (the screen accepts no other).</summary>
    /// <summary>"Read" host: neither save_docker_host nor install_guest_command_docker_key without a level turns it into "Read and written".</summary>
    [Test]
    public async Task ReadOnlyHost_WhenMcpSavesOrInstallsTheKeyWithoutLevel_ShouldStayReadOnly()
    {
        var url = $"/api/datacenters/{_Test.Id}/guests/{_TestVm.VmId}/docker";
        await _Client.PutAsJsonAsync(url, new DockerHostRequest { Address = _TestVm.Address, User = "wilco", StacksDir = "/opt/stacks", Access = DockerAccessLevel.Read });
        await using var mcp = await ConnectAsync(_Token);
        async Task<DockerAccessLevel> AccessAsync() => (await _Client.GetFromJsonAsync<ApiResponse<DockerHostDto>>(url, ApiFactory.Json))!.Data!.Access;

        await TextAsync(mcp, "save_docker_host", Host(_Test));
        var afterSave = await AccessAsync();
        var installed = await TextAsync(mcp, "install_guest_command_docker_key", On(_Test, ("user", "wilco")));
        var afterInstall = await AccessAsync();
        var audit = await AuditAsync();
        await TextAsync(mcp, "forget_docker_host", On(_Test, ("confirmName", _TestVm.VmName)));

        Assert.Multiple(() =>
        {
            Assert.That(afterSave, Is.EqualTo(DockerAccessLevel.Read), "save_docker_host garde « Lu »");
            Assert.That(afterInstall, Is.EqualTo(DockerAccessLevel.Read), installed);
            Assert.That(audit.Any(a => (a.Details + a.DetailParts).Contains("en lecture seule", StringComparison.Ordinal)
                || (a.Details + a.DetailParts).Contains(nameof(global::Entities.Resources.Messages.DockerAgent_AuditRead), StringComparison.Ordinal)), Is.True, "pose en lecture seule, au niveau de l'hôte");
        });
    }

    private async Task<DockerCandidateDto> WebVmAsync(IEnumerable<DockerCandidateDto> candidates, DatacenterDto dc)
    {
        var ips = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<GuestIpsDto>>>($"/api/datacenters/{dc.Id}/guest-ips", ApiFactory.Json))!.Data!;
        return candidates.First(c => c.DatacenterId == dc.Id && SimulatedDockerShell.SeedsWebStacks(c.Address)
                                     && ips.Any(i => i.VmId == c.VmId && i.Ips.Contains(c.Address, StringComparer.Ordinal)));
    }

    /// <summary>Arguments on the host VM of the test, in this datacenter (same fake cluster: same VMID in production).</summary>
    private Dictionary<string, object?> On(DatacenterDto dc, params (string Key, object? Value)[] more)
    {
        var arguments = new Dictionary<string, object?> { ["datacenter"] = dc.Id, ["vmId"] = _TestVm.VmId };
        foreach (var (key, value) in more)
            arguments[key] = value;
        return arguments;
    }

    private Dictionary<string, object?> Host(DatacenterDto dc, params (string Key, object? Value)[] more) =>
        On(dc, [("address", _TestVm.Address), ("user", "wilco"), .. more]);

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

    private async Task<List<AuditEntryRow>> AuditAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id).Take(2000).ToListAsync();
    }
}
