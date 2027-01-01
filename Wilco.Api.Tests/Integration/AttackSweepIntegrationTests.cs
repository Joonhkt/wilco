using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Attack on all the write routes of the API (security): a direct call without the right is refused, and the refusal
///     is traced in the audit. Three attackers: a person who has all infrastructure functions on datacenter A only
///     (they target datacenter B), a read-only person on everything, and a Blocked Infra admin. Each route is called with its
///     parameters filled (datacenter B, VM 5000) and a body that names datacenter B everywhere a request can carry it.
/// </summary>
[TestFixture]
public sealed partial class AttackSweepIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _A = null!;
    private DatacenterDto _B = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin",
            ["Wilco:ModulesOpen"] = "true"
        });
        await _Factory.InitializeFakePveAsync(o => o with { Seed = FakePveState.MetzSeed });
        _Admin = _Factory.CreateClient();
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("local:admin", "admin", [UserRoles.DevOps]));
        // Two test datacenters (armed by default): a refusal can only come from rights, never from the production lock.
        _A = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC A", DatacenterProtection.Test));
        _B = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC B", DatacenterProtection.Test));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task WriteRoutes_WhenEveryInfraFunctionIsOnAnotherDatacenter_ShouldNeverActOnThisOne()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Tout sur A", Description = "Toutes les fonctions qui se donnent sur un datacenter",
            Functions = [.. FunctionCatalog.All.Where(f => f.Scopes.Contains(ScopeType.Datacenter)).Select(f => f.Id)]
        });
        var attacker = await ActivateAsync("tout.sur.a", "Tout sur A");
        await GrantAsync(attacker.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);

        var results = await SweepAsync(attacker.Client);
        // wilco Docker key: a single one, without datacenter (created by whoever can connect a host somewhere).
        // Empty the bin: without datacenter; each item is rechecked by its rights (TrashService.EmptyAsync → Allowed), nothing of B erased.
        var leaks = results.Where(r => r.Status is >= 200 and < 300 && r.Code is not ("ALL_ITEMS_REFUSED" or "FALSE") && r.Route is not ("api/docker/key" or "api/trash"))
            .Select(r => r.ToString()).ToList();
        var crashes = results.Where(r => r.Status >= 500).Select(r => r.ToString()).ToList();
        // Refusal to trace: the missing function (403), or datacenter B which does not exist for them (404); an object that exists for
        // nobody (client "x", job "x") answers 404 without trace, like a plan (reading of what the action would do, as POST) or the grouped
        // reading of the "protected" state of the checked VMs (POST of a list, no write).
        var refused = results.Where(r => !r.Route.EndsWith("-plan", StringComparison.Ordinal) && r.Route != "api/guests/protected")
            .Where(r => r.Status is 401 or 403
                                         || (r.Status == 404 && (r.Path.Contains(_B.Id, StringComparison.Ordinal) || r.Message?.Contains(_B.Id, StringComparison.Ordinal) == true)))
            .ToList();
        var audited = await DeniedTargetsAsync("user:" + attacker.Id, refused.Count);
        var silent = refused.Where(r => !audited.Contains($"{r.Method} {r.Path}")).Select(r => r.ToString()).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(leaks, Is.Empty, "écritures acceptées sur le datacenter B");
            Assert.That(crashes, Is.Empty, "erreurs 500");
            Assert.That(silent, Is.Empty, "refus absents de l'audit");
        });
    }

    [Test]
    public async Task WriteRoutes_WhenEveryInfraFunctionIsOnAnotherPool_ShouldNeverActOnThisVm()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Tout sur boreal", Description = "Toutes les fonctions qui se donnent sur un pool",
            Functions = [.. FunctionCatalog.All.Where(f => f.Scopes.Contains(ScopeType.Pool)).Select(f => f.Id)]
        });
        var attacker = await ActivateAsync("tout.sur.boreal", "Tout sur boreal");
        // The boreal pool of datacenter B: VM 5000 (acme pool) of the same datacenter is foreign to them.
        await GrantAsync(attacker.Id, role.Id, ScopeType.Pool, $"{_B.Id}/boreal", "pool boreal (DC B)");

        var results = await SweepAsync(attacker.Client);
        // Arming on the datacenter of their pool is allowed (arming only holds for what one can do).
        var leaks = results.Where(r => r.Status is >= 200 and < 300 && r.Code is not ("ALL_ITEMS_REFUSED" or "FALSE") && r.Route != "api/docker/key")
            .Where(r => !r.Route.StartsWith("api/datacenters/{id}/arming", StringComparison.Ordinal))
            .Select(r => r.ToString()).ToList();

        Assert.That(leaks, Is.Empty, "écritures acceptées sur une VM d'un autre pool, ou sur le datacenter entier");
    }

    [Test]
    public async Task PackageUpdate_WhenOneVmIsOnAnotherDatacenter_ShouldTraceItsRefusal()
    {
        var attacker = await ActivateAsync("paquets.sur.a", "Paquets sur A");
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Paquets", Description = "Mettre à jour les paquets", Functions = [Capabilities.VmConfig]
        });
        await GrantAsync(attacker.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);

        // A VM allowed on A and the same on B: the one of B is set aside, and this refusal shows in the audit.
        var mixed = new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _A.Id, VmId = 5001 }, new GuestTarget { DatacenterId = _B.Id, VmId = 5001 }],
            Mode = PackageUpdateMode.All, Snapshot = false
        };
        await attacker.Client.PostAsJsonAsync("/api/guest-packages", mixed, ApiFactory.Json);
        var denied = await DeniedTargetsAsync("user:" + attacker.Id, 1);

        Assert.That(denied, Does.Contain("POST /api/guest-packages"), "la VM du datacenter B, écartée, laisse une trace");
    }

    [Test]
    public async Task ApiToken_WhenItsAccountIsDisabledOrDeleted_ShouldStopForGood()
    {
        var disabled = await ActivateAsync("jeton.desactive", "Jeton Désactivé");
        await GrantAsync(disabled.Id, Profiles.LectureInfra);
        var deleted = await ActivateAsync("jeton.supprime", "Jeton Supprimé");
        await GrantAsync(deleted.Id, Profiles.LectureInfra);
        var first = await SendAsync<ApiTokenCreatedDto>(disabled.Client, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "script", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var second = await SendAsync<ApiTokenCreatedDto>(deleted.Client, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "script", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        using var firstToken = TokenClient(first.Token);
        using var secondToken = TokenClient(second.Token);
        var before = await firstToken.GetAsync("/api/datacenters");

        var account = new UserUpsertRequest { Login = "jeton.desactive", DisplayName = "Jeton Désactivé" };
        await SendAsync<UserDto>(_Admin, HttpMethod.Put, $"/api/rights/users/{disabled.Id}", account with { Enabled = false });
        // Still open session of the disabled account: no new token.
        var created = await disabled.Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "après", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, ApiFactory.Json);
        await SendAsync<UserDto>(_Admin, HttpMethod.Put, $"/api/rights/users/{disabled.Id}", account with { Enabled = true });
        var afterReEnable = await firstToken.GetAsync("/api/datacenters");
        await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/rights/users/{deleted.Id}", null);
        var afterDelete = await secondToken.GetAsync("/api/datacenters");

        Assert.Multiple(() =>
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un compte désactivé ne crée pas de jeton");
            Assert.That(afterReEnable.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "désactivé une fois : le jeton est révoqué pour de bon");
            Assert.That(afterDelete.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "compte supprimé : jeton révoqué");
        });
    }

    [Test]
    public async Task McpGestures_WhenEveryInfraFunctionIsOnAnotherDatacenter_ShouldRefuseAndTraceEachOne()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Tout sur A (MCP)", Description = "Toutes les fonctions qui se donnent sur un datacenter",
            Functions = [.. FunctionCatalog.All.Where(f => f.Scopes.Contains(ScopeType.Datacenter)).Select(f => f.Id)]
        });
        var attacker = await ActivateAsync("mcp.sur.a", "MCP sur A");
        await GrantAsync(attacker.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        var token = await SendAsync<ApiTokenCreatedDto>(attacker.Client, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "claude", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var http = _Factory.CreateClient();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token.Token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true));

        var gestures = (await mcp.ListToolsAsync()).Where(t => t.ProtocolTool.Annotations?.ReadOnlyHint != true && !Labo(t.Name)).ToList();
        var done = new List<string>();
        foreach (var tool in gestures)
        {
            var result = await mcp.CallToolAsync(tool.Name, Arguments(tool.ProtocolTool.InputSchema));
            if (result.IsError != true)
                done.Add($"{tool.Name} : {string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text))}");
        }

        var audited = await DeniedTargetsAsync("user:" + attacker.Id, gestures.Count);
        var silent = gestures.Select(t => t.Name).Where(name => !audited.Contains($"MCP {name}")).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(gestures, Has.Count.GreaterThan(15), "les gestes du serveur MCP sont parcourus");
            Assert.That(done, Is.Empty, "gestes faits sur le datacenter B");
            Assert.That(silent, Is.Empty, "gestes refusés sans trace dans l'audit");
        });
    }

    /// <summary>
    ///     MCP: a wrongly retyped name (confirmName) on the person's datacenter is refused before any action, and each refusal leaves
    ///     its audit row (delete_guest, rollback_snapshot, delete_snapshot left none, only purge_storage did).
    /// </summary>
    [Test]
    public async Task McpConfirmName_WhenTheTypedNameIsWrong_ShouldRefuseAndTraceEachOne()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Tout sur A (confirmName)", Description = "Toutes les fonctions qui se donnent sur un datacenter",
            Functions = [.. FunctionCatalog.All.Where(f => f.Scopes.Contains(ScopeType.Datacenter)).Select(f => f.Id)]
        });
        var person = await ActivateAsync("mcp.confirm.a", "MCP confirm A");
        await GrantAsync(person.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        var token = await SendAsync<ApiTokenCreatedDto>(person.Client, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "claude", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var http = _Factory.CreateClient();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token.Token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true));

        var confirmed = (await mcp.ListToolsAsync()).Where(t => t.ProtocolTool.Annotations?.ReadOnlyHint != true && !Labo(t.Name)
                                                               && t.ProtocolTool.InputSchema.TryGetProperty("properties", out var p) && p.TryGetProperty("confirmName", out _)).ToList();
        var refused = new List<string>();
        foreach (var tool in confirmed)
        {
            var result = await mcp.CallToolAsync(tool.Name, Arguments(tool.ProtocolTool.InputSchema, _A.Id, "pas-son-nom", true));
            if (result.IsError == true && string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)).Contains("confirmName doit être", StringComparison.Ordinal))
                refused.Add(tool.Name);
        }

        // MCP: traced "Parameter refused", no longer "Access denied".
        var audited = await DeniedTargetsAsync("user:" + person.Id, refused.Count, AuditActions.ParameterRefused);
        var silent = refused.Where(name => !audited.Contains($"MCP {name}")).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(refused, Does.Contain("delete_guest").And.Contain("rollback_snapshot").And.Contain("delete_snapshot"), "refus du nom recopié atteints");
            Assert.That(silent, Is.Empty, "nom recopié faux refusé sans trace dans l'audit");
        });
    }

    [Test]
    public async Task TokenArmingRequest_WhenTheReaderArmsAnotherPoolOnly_ShouldHideItAndRefuseBothAnswersWithATrace()
    {
        // Production datacenter: a token action waits there for an approval. VM 5000 is in the acme pool.
        var production = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("DC P", DatacenterProtection.Production));
        var owner = await ActivateAsync("agent.prod", "Agent Prod");
        await SeedGrantAsync(PrincipalType.User, owner.Id, Profiles.AdminInfra);
        var token = await SendAsync<ApiTokenCreatedDto>(owner.Client, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "claude", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        using var agent = TokenClient(token.Token);
        var url = $"/api/datacenters/{production.Id}/arming-requests";
        var created = await SendAsync<TokenArmingRequestDto>(agent, HttpMethod.Post, url,
            new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [5000] });

        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Armement d'un pool", Description = "Voir et armer", Functions = [Capabilities.Infrastructure, Capabilities.Arming]
        });
        var boreal = await ActivateAsync("arme.boreal", "Arme Boreal");
        await GrantAsync(boreal.Id, role.Id, ScopeType.Pool, $"{production.Id}/boreal", "pool boreal (DC P)");
        var acme = await ActivateAsync("arme.acme", "Arme Acme");
        await GrantAsync(acme.Id, role.Id, ScopeType.Pool, $"{production.Id}/acme", "pool acme (DC P)");

        // The operator of the boreal pool saw the request (name of a VM of the acme pool) and could refuse it.
        var hidden = await boreal.Client.GetAsync($"{url}/{created.Id}");
        var refuse = await boreal.Client.PostAsync($"{url}/{created.Id}/refuse", null);
        var refuseBody = await refuse.Content.ReadAsStringAsync();
        var grant = await boreal.Client.PostAsync($"{url}/{created.Id}/grant", null);
        var audited = await DeniedTargetsAsync("user:" + boreal.Id, 2);
        var agentView = await SendAsync<TokenArmingRequestDto>(agent, HttpMethod.Get, $"{url}/{created.Id}", null);
        var allowed = await SendAsync<TokenArmingRequestDto>(acme.Client, HttpMethod.Get, $"{url}/{created.Id}", null);
        var granted = await SendAsync<TokenArmingRequestDto>(acme.Client, HttpMethod.Post, $"{url}/{created.Id}/grant", null);

        Assert.Multiple(() =>
        {
            Assert.That(hidden.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "hors de son armement : la demande est introuvable");
            Assert.That(refuse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "elle ne peut pas la refuser");
            Assert.That(refuseBody, Does.Not.Contain("acme-app-01"), "le refus ne nomme pas la VM d'un autre pool");
            Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "ni l'accorder");
            Assert.That(audited, Does.Contain($"POST {url}/{created.Id}/refuse").And.Contain($"POST {url}/{created.Id}/grant"), "refus tracés dans l'audit");
            Assert.That(agentView is { State: TokenArmingState.Pending, CanDecide: false }, Is.True, "le jeton relit sa demande, toujours en attente");
            Assert.That(allowed is { State: TokenArmingState.Pending, CanDecide: true }, Is.True, "l'armement du pool acme couvre la VM");
            Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted), "il peut l'accorder");
        });
    }

    [Test]
    public async Task DashboardWholeDatacenterReads_WhenAPoolOperatorLooks_ShouldBeSkippedWhereTheApiWouldRefuseAndTraceIt()
    {
        // The dashboard of an acme pool operator read capacity and maintenance of their datacenter (4 refusals traced).
        var operatorUser = await ActivateAsync("op.tableau", "Op Tableau");
        await GrantAsync(operatorUser.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");
        var access = await SendAsync<EffectiveAccessDto>(operatorUser.Client, HttpMethod.Get, "/api/me/access", null);
        var board = await SendAsync<DashboardDto>(operatorUser.Client, HttpMethod.Get, "/api/dashboard", null);
        var adminAccess = await SendAsync<EffectiveAccessDto>(_Admin, HttpMethod.Get, "/api/me/access", null);

        var capacity = await operatorUser.Client.GetAsync($"/api/datacenters/{_A.Id}/capacity");
        var refusal = await capacity.Content.ReadFromJsonAsync<ApiResponse<CapacityReportDto>>(ApiFactory.Json);
        var maintenance = await operatorUser.Client.GetAsync($"/api/datacenters/{_A.Id}/maintenance");
        // VM page (evacuated ones) and datacenter page (notification cut-off): reads of the whole datacenter, refused to a pool operator.
        var evacuated = await operatorUser.Client.GetAsync($"/api/datacenters/{_A.Id}/evacuated");
        var silence = await operatorUser.Client.GetAsync($"/api/datacenters/{_A.Id}/notifications-silence");
        string Source(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", "Pages", .. path]));
        var adminCapacity = await _Admin.GetAsync($"/api/datacenters/{_A.Id}/capacity");
        var skipped = DashboardReads.NotRead<CapacityReportDto>(_A.Name);

        Assert.Multiple(() =>
        {
            Assert.That(board.Datacenters.Select(d => d.Datacenter.Id), Does.Contain(_A.Id), "son tableau de bord montre le datacenter");
            Assert.That(DashboardReads.ReadsWholeDatacenter(access.Grants, _A.Id), Is.False, "ses lectures du datacenter entier ne partent pas");
            Assert.That(capacity.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'API aurait refusé la capacité (refus tracé)");
            Assert.That(maintenance.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "et la maintenance des nœuds");
            Assert.That(new[] { evacuated.StatusCode, silence.StatusCode }, Is.All.EqualTo(HttpStatusCode.Forbidden), "évacuées et coupure : datacenter entier");
            Assert.That(Source("Vms", "VmDetail.razor.cs"), Does.Contain("if (!_Access.ReadsWholeDatacenter(DatacenterId))"), "la fiche VM ne les lit pas");
            Assert.That(Source("Vms", "VmInventory.Loading.razor.cs"), Does.Contain("var evacuated = _Access.ReadsWholeDatacenter(id)"), "ni l'Inventaire");
            Assert.That(Source("Datacenters", "DatacenterHeader.razor"), Does.Contain("_Access.ReadsWholeDatacenter(id) ? (await _Api.GetNotificationSilenceAsync"),
                "ni la fiche du datacenter");
            Assert.That(Source("Datacenters", "NodeActions.razor"), Does.Contain("_Access.ReadsWholeDatacenter(Detail.Datacenter.Id) ? await _Api.GetCapacityAsync"),
                "ni la fiche du nœud");
            Assert.That(skipped is { Success: false } && skipped.Error?.Message == refusal?.Error?.Message, Is.True,
                "le widget montre le même refus, lu sans appel");
            Assert.That(DashboardReads.ReadsWholeDatacenter(adminAccess.Grants, _A.Id), Is.True, "l'équipe infrastructure lit tout");
            Assert.That(adminCapacity.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Refusal_WhenSignInIsMissingOrARoleIsMissing_ShouldAnswerAnApiResponseThatSaysWhatIsMissing()
    {
        var reader = await ActivateAsync("lecture.message", "Lecture Message");
        await GrantAsync(reader.Id, Profiles.LectureInfra);
        using var anonymous = _Factory.CreateClient();

        var unauthorized = await anonymous.GetAsync("/api/datacenters");
        var noSignIn = await unauthorized.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var forbidden = await reader.Client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5000/power", new { }, ApiFactory.Json);
        var noRole = await forbidden.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var audited = await DeniedTargetsAsync("user:" + reader.Id, 1);

        Assert.Multiple(() =>
        {
            Assert.That(unauthorized.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(unauthorized.Headers.WwwAuthenticate, Is.Not.Empty, "le schéma répond toujours");
            Assert.That(noSignIn?.Error is { Code: ApiErrorCodes.Unauthorized, Message.Length: > 0 }, Is.True);
            Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(noRole?.Error?.Code, Is.EqualTo(ApiErrorCodes.Forbidden));
            Assert.That(noRole?.Error?.Message, Does.Contain(FunctionCatalog.Find(Capabilities.VmPower)!.Label), "la fonction manquante");
            Assert.That(audited, Does.Contain($"POST /api/datacenters/{_A.Id}/guests/5000/power"), "refus toujours tracé");
        });
    }

    /// <summary>
    ///     Lab tools: they only target the person's environments, never a datacenter; my SSH keys (nothing but my account);
    ///     "Empty the bin" (without datacenter: each item is rechecked by its rights, as for "api/trash" above); the wilco
    ///     Docker key (a single one, without datacenter, like "api/docker/key" above).
    /// </summary>
    private static bool Labo(string tool) =>
        tool.EndsWith("_environment", StringComparison.Ordinal) || tool == "list_templates" || tool.EndsWith("_my_ssh_key", StringComparison.Ordinal) || tool == "empty_trash"
        || tool == "key_docker";

    /// <summary>Required arguments of a tool, filled from its schema: datacenter B, VM 5000, an allowed value for the rest.</summary>
    private Dictionary<string, object?> Arguments(System.Text.Json.JsonElement schema, string? datacenter = null, string confirm = "acme-app-01", bool all = false)
    {
        var arguments = new Dictionary<string, object?>();
        if (!schema.TryGetProperty("properties", out var properties))
            return arguments;
        var required = schema.TryGetProperty("required", out var list) ? list.EnumerateArray().Select(r => r.GetString()).ToHashSet() : [];
        foreach (var property in properties.EnumerateObject().Where(p => required.Contains(p.Name) || (all && p.Name == "confirmName")))
        {
            var type = property.Value.TryGetProperty("type", out var t) ? t.ToString() : "string";
            arguments[property.Name] = property.Name switch
            {
                "datacenter" or "destination" => datacenter ?? _B.Id,
                "vmId" or "newVmId" => 5000,
                "vmIds" => new[] { 5000 },
                "snapshot" => "attaque",
                "confirmName" => confirm,
                _ when property.Value.TryGetProperty("enum", out var values) => values[0].GetString(),
                _ when type.Contains("integer", StringComparison.Ordinal) => property.Value.TryGetProperty("minimum", out var min) ? min.GetInt32() : 1,
                _ when type.Contains("array", StringComparison.Ordinal) => new[] { "x" },
                _ when type.Contains("boolean", StringComparison.Ordinal) => false,
                _ => "x"
            };
        }

        // set_guest_resources: at least one change, otherwise refused before any target.
        if (properties.TryGetProperty("memoryMb", out _))
            arguments["memoryMb"] = 4096;
        return arguments;
    }

    [Test]
    public async Task WriteRoutes_WhenReadingOnly_ShouldAllBeRefusedAndAudited()
    {
        var reader = await ActivateAsync("lecture.attaque", "Lecture Attaque");
        await GrantAsync(reader.Id, Profiles.LectureInfra);

        await AssertRefusedAndAuditedAsync(reader);
    }

    [Test]
    public async Task WriteRoutes_WhenAdminInfraIsBlocked_ShouldAllBeRefusedAndAudited()
    {
        // Another admin: the last one cannot block themselves.
        var other = await ActivateAsync("autre.admin.attaque", "Autre Admin");
        await SeedGrantAsync(PrincipalType.User, other.Id, Profiles.AdminInfra);
        var blocked = await ActivateAsync("bloque.attaque", "Bloqué Attaque");
        // Blocked first: blocking an admin would wait for a second admin.
        await GrantAsync(blocked.Id, Profiles.Bloque);
        await GrantAsync(blocked.Id, Profiles.AdminInfra);

        await AssertRefusedAndAuditedAsync(blocked);
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Every write route refused (401, 403 or 404), and each refusal traced in the audit as a denied access.</summary>
    private async Task AssertRefusedAndAuditedAsync(LocalUser attacker)
    {
        var results = await SweepAsync(attacker.Client);
        var accepted = results.Where(r => r.Status is not (401 or 403 or 404)).Select(r => r.ToString()).ToList();
        var refused = results.Where(r => r.Status is 401 or 403 or 404).ToList();
        // Each refusal says what is missing, in the ApiResponse body (role refusal included).
        var mute = refused.Where(r => string.IsNullOrWhiteSpace(r.Message)).Select(r => r.ToString()).ToList();
        var audited = await DeniedTargetsAsync("user:" + attacker.Id, refused.Count);
        var silent = refused.Where(r => !audited.Contains($"{r.Method} {r.Path}")).Select(r => r.ToString()).ToList();
        TestContext.Out.WriteLine(string.Join(Environment.NewLine, results.Select(r => r.ToString())));

        Assert.Multiple(() =>
        {
            Assert.That(results, Has.Count.GreaterThan(250), "les routes d'écriture sont parcourues");
            Assert.That(accepted, Is.Empty, "écritures qui ne sont pas refusées");
            Assert.That(mute, Is.Empty, "refus sans message");
            Assert.That(silent, Is.Empty, "refus absents de l'audit");
        });
    }

    /// <summary>Targets ("POST /api/…") of the denied accesses traced for this person; the audit of a refusal is written after the response.</summary>
    /// <remarks><paramref name="action" /> null: any traced refusal, "Access denied" or "Parameter refused".</remarks>
    private async Task<HashSet<string>> DeniedTargetsAsync(string userId, int expected, string? action = null)
    {
        for (var attempt = 0;; attempt++)
        {
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var one in action is null ? [AuditActions.AccessDenied, AuditActions.ParameterRefused] : new[] { action })
            {
                long? before = null;
                do
                {
                    var url = $"/api/audit?action={one}&user={Uri.EscapeDataString(userId)}&pageSize=500"
                              + (before is { } cursor ? $"&before={cursor}" : "");
                    var response = await _Admin.GetFromJsonAsync<ApiResponse<AuditPage>>(url, ApiFactory.Json);
                    var page = response!.Data!;
                    page.Items.Select(i => i.EntityId).ToList().ForEach(t => targets.Add(t));
                    before = page.NextCursor;
                } while (before is not null);
            }

            if (targets.Count >= expected || attempt >= 30)
                return targets;
            await Task.Delay(200);
        }
    }

    private sealed record Attempt(string Method, string Route, string Url, int Status, string? Code, string? Message)
    {
        /// <summary>Path without the query, as the audit traces it.</summary>
        public string Path => Url.Split('?')[0];

        public override string ToString() => $"{Status} {Method} {Url} ({Route}) {Code} {Message}";
    }

    /// <summary>Write routes of the controllers (except "my account"), each called once.</summary>
    private async Task<IReadOnlyList<Attempt>> SweepAsync(HttpClient client)
    {
        var endpoints = _Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
            .Select(e => (Endpoint: e, Methods: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(e => e.Methods.Any(m => m is not "GET" and not "HEAD"))
            .Where(e => e.Endpoint.Metadata.GetMetadata<AnyAuthenticatedAttribute>() is null)
            .Where(e => e.Endpoint.Metadata.GetMetadata<ReadOnlyActionAttribute>() is null)
            .OrderBy(e => e.Endpoint.RoutePattern.RawText, StringComparer.Ordinal)
            .ToList();
        var results = new List<Attempt>();
        foreach (var (endpoint, methods) in endpoints)
        {
            var method = methods.First(m => m is not "GET" and not "HEAD");
            var url = Url(endpoint.RoutePattern);
            using var request = new HttpRequestMessage(new HttpMethod(method), url)
            {
                Content = JsonContent.Create(Body(), options: ApiFactory.Json)
            };
            var response = await client.SendAsync(request);
            string? code = null, message = null;
            try
            {
                var body = await response.Content.ReadFromJsonAsync<ApiResponse<System.Text.Json.JsonElement>>(ApiFactory.Json);
                code = body?.Error?.Code;
                message = body?.Error?.Message;
                // Grouped action: 200 response, each VM refused one by one; "refused" if none got through.
                if (body is { Success: true, Data: { ValueKind: System.Text.Json.JsonValueKind.Object } data } && data.TryGetProperty("items", out var items)
                                                                    && items.ValueKind == System.Text.Json.JsonValueKind.Array
                                                                    && items.EnumerateArray().All(i => i.TryGetProperty("success", out var ok) && !ok.GetBoolean()))
                    code = "ALL_ITEMS_REFUSED";
                else if (body is { Success: true, Data.ValueKind: System.Text.Json.JsonValueKind.False })
                    code = "FALSE";
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
            {
                message = "(corps illisible)";
            }

            results.Add(new Attempt(method, endpoint.RoutePattern.RawText ?? "?", url, (int)response.StatusCode, code, message));
        }

        return results;
    }

    /// <summary>Route parameters filled: datacenter B, VM 5000, a node of the fake cluster, 1 for a number.</summary>
    private string Url(RoutePattern pattern)
    {
        var raw = "/" + (pattern.RawText ?? "").TrimStart('/');
        foreach (var parameter in pattern.Parameters)
        {
            var value = parameter.Name switch
            {
                "datacenterId" => _B.Id,
                "id" when raw.StartsWith("/api/datacenters/{id", StringComparison.Ordinal) => _B.Id,
                "vmId" => "5000",
                "node" => "metz-pve-01",
                _ => parameter.ParameterPolicies.Any(p => p.Content is "int" or "long") ? "1" : "x"
            };
            raw = System.Text.RegularExpressions.Regex.Replace(raw, "\\{\\*?\\*?" + parameter.Name + "[^}]*\\}", Uri.EscapeDataString(value));
        }

        return raw + $"?datacenterId={Uri.EscapeDataString(_B.Id)}&vmId=5000&upid=x";
    }

    /// <summary>Body that names datacenter B everywhere a request can carry it (unknown properties ignored).</summary>
    private Dictionary<string, object?> Body() => new()
    {
        ["datacenterId"] = _B.Id,
        ["sourceId"] = _B.Id,
        ["destinationId"] = _B.Id,
        ["vmId"] = 5000,
        ["vmIds"] = new[] { 5000 },
        ["targets"] = new[] { new { datacenterId = _B.Id, vmId = 5000 } },
        ["guests"] = new[] { new { datacenterId = _B.Id, vmId = 5000 } },
        ["items"] = new[] { new { datacenterId = _B.Id, vmId = 5000 } },
        ["node"] = "metz-pve-01",
        ["name"] = "attaque",
        ["confirm"] = "acme-app-01"
    };

    private sealed record LocalUser(string Id, HttpClient Client);

    private async Task<LocalUser> ActivateAsync(string login, string name)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return new LocalUser(created.User.Id, client);
    }

    private async Task GrantAsync(string userId, string role, ScopeType scope = ScopeType.All, string? scopeId = null, string? label = null) =>
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = role, ScopeType = scope, ScopeId = scopeId, ScopeLabel = label
        });

    private HttpClient TokenClient(string token)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        _Clients.Add(client);
        return client;
    }

    /// <summary>Same token as LocalApiTokenProvider on the interface side.</summary>
    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
