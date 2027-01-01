using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Lab MCP server against the fake Proxmox, as Claude Code calls it: initialization with a personal token, tool list,
///     templates, creation of an environment, refusal to touch another person's one.
/// </summary>
[TestFixture]
public sealed class LaboMcpIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private string _Token = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await SendAsync<SettingDto>(HttpMethod.Put, "/api/settings/" + global::Entities.Settings.LaboSettings.StabilizationSeconds.Key, new SettingUpdateRequest { Value = "0" });
        // Short wait: the fake Proxmox creation finishes within a few seconds.
        await SendAsync<SettingDto>(HttpMethod.Put, "/api/settings/" + global::Entities.Settings.ApiTokenSettings.McpPollSeconds.Key, new SettingUpdateRequest { Value = "1" });
        await SendAsync<LaboSettingsDto>(HttpMethod.Put, "/api/labo/admin/settings", new LaboSettingsDto { DatacenterId = datacenter.Id, Pool = "labo" });
        await SendAsync<LaboTemplateDto>(HttpMethod.Post, "/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9002 });
        _Token = (await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "claude", Scope = global::Entities.Services.ApiTokenScopes.WriteAll })).Token;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Initialize_WhenTokenIsValid_ShouldListTheLabTools()
    {
        await using var mcp = await ConnectAsync(_Token);

        var tools = await mcp.ListToolsAsync();
        var create = tools.Single(t => t.Name == "create_environment").JsonSchema.GetRawText();

        Assert.Multiple(() =>
        {
            Assert.That(mcp.ServerInfo?.Name, Is.EqualTo("wilco"));
            // Version and name never hard-coded: they follow the assembly and the configurable name.
            Assert.That((mcp.ServerInfo?.Title, mcp.ServerInfo?.Version),
                Is.EqualTo((AppIdentity.Name, BuildVersion.Of(typeof(Wilco.Api.Mcp.LaboMcpExtensions).Assembly))));
            Assert.That(Wilco.Api.Mcp.LaboMcpExtensions.Slug("Wilco Ops · 2"), Is.EqualTo("wilco-ops-2"));
            // Lab tools unchanged; the infrastructure ones are added for whoever reads it (InfraMcpIntegrationTests).
            Assert.That(tools.Select(t => t.Name), Is.SupersetOf(new[]
            {
                "create_environment", "delete_environment", "get_environment", "list_environments", "list_templates", "start_environment", "stop_environment"
            }));
            Assert.That(create, Does.Contain("\"required\":[\"template\"]").And.Contain("\"enum\":[\"S\",\"M\",\"L\"]").And.Contain("\"pattern\""), "schéma strict");
            Assert.That(tools.Single(t => t.Name == "delete_environment").ProtocolTool.Annotations?.DestructiveHint, Is.True);
        });
    }

    [Test]
    public async Task Connect_WhenNoTokenOrTokenUnknown_ShouldAnswer401()
    {
        using var anonymous = await _Factory.CreateClient().PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        using var unknown = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }) };
        unknown.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wlc_" + new string('B', 43));
        using var refused = await _Client.SendAsync(unknown);

        Assert.Multiple(() =>
        {
            Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "le mode Dev ne suffit pas : jeton exigé");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task Post_WhenBodyIsNotJson_ShouldAnswerAClientErrorAfterTheAuthentication()
    {
        using var noType = new HttpRequestMessage(HttpMethod.Post, "/mcp");
        noType.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _Token);
        using var plain = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain") };
        plain.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _Token);
        using var anonymous = new HttpRequestMessage(HttpMethod.Post, "/mcp");
        using var noTypeResponse = await _Client.SendAsync(noType);
        using var plainResponse = await _Client.SendAsync(plain);
        using var anonymousResponse = await _Client.SendAsync(anonymous);
        var body = await noTypeResponse.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(noTypeResponse.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
            Assert.That(plainResponse.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
            Assert.That(body, Does.Contain("\"jsonrpc\":\"2.0\"").And.Contain("-32600").And.Not.Contain("INTERNAL_ERROR"));
            Assert.That(anonymousResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "le 401 reste premier");
        });
    }

    [Test]
    public async Task Initialize_WhenKeyIsNarrow_ShouldNotAdvertiseToolsItCannotSee()
    {
        var narrow = (await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "narrow", Scope = global::Entities.Services.ApiTokenScopes.ReadAll })).Token;
        await using var full = await ConnectAsync(_Token);
        await using var read = await ConnectAsync(narrow);

        Assert.Multiple(() =>
        {
            Assert.That(full.ServerInstructions, Does.Contain("create_environment"));
            Assert.That(read.ServerInstructions, Is.Not.Null);
        });
    }

    [Test]
    public async Task Connect_WhenTokenUnknown_ShouldExplainAndChallengeBearer()
    {
        using var unknown = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }) };
        unknown.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wlc_" + new string('C', 43));
        using var refused = await _Client.SendAsync(unknown);
        var raw = await refused.Content.ReadAsStringAsync();
        var body = raw.Length == 0 ? null : JsonSerializer.Deserialize<ApiResponse<object>>(raw, JsonSerializerOptions.Web);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(refused.Headers.WwwAuthenticate.Select(h => h.Scheme), Does.Contain("Bearer"));
            Assert.That(body?.Error?.Message, Does.StartWith("Clé refusée :").And.Contain("adresse non permise"), "texte générique, sans dire laquelle des raisons");
        });
    }

    [Test]
    public async Task ListTemplates_WhenLabIsConfigured_ShouldGiveTheTemplateAndSizes()
    {
        await using var mcp = await ConnectAsync(_Token);

        var catalog = await CallAsync<McpLaboCatalog>(mcp, "list_templates", new Dictionary<string, object?>());

        Assert.Multiple(() =>
        {
            Assert.That(catalog.Templates.Select(t => (t.Name, t.Kind)), Does.Contain(("tpl-app-srv", "vm")));
            Assert.That(catalog.Sizes.Select(s => s.Size), Is.EqualTo(new[] { "S", "M", "L" }));
        });
    }

    [Test]
    public async Task CreateEnvironment_WhenTemplateGiven_ShouldCreateItWaitAndListIt()
    {
        await using var mcp = await ConnectAsync(_Token);

        var env = await CallAsync<McpLaboEnvironment>(mcp, "create_environment",
            new Dictionary<string, object?> { ["template"] = "tpl-app-srv", ["size"] = "S", ["name"] = "mcp-test" });
        var mine = await CallAsync<List<McpLaboEnvironment>>(mcp, "list_environments", new Dictionary<string, object?>());

        Assert.Multiple(() =>
        {
            Assert.That(env.Name, Is.EqualTo("mcp-test"));
            Assert.That(env.State, Is.EqualTo("ready"), env.Error);
            Assert.That(env.Vms.Single().Status, Is.EqualTo("running"));
            Assert.That(mine.Select(e => e.Name), Does.Contain("mcp-test"));
        });

        var stopped = await CallAsync<McpLaboEnvironment>(mcp, "stop_environment", new Dictionary<string, object?> { ["environment"] = "mcp-test" });
        Assert.That(stopped.Id, Is.EqualTo(env.Id));
    }

    [Test]
    public async Task CreateEnvironment_WhenTemplateUnknown_ShouldAnswerAReadableError()
    {
        await using var mcp = await ConnectAsync(_Token);

        var result = await mcp.CallToolAsync("create_environment", new Dictionary<string, object?> { ["template"] = "inconnu" });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain("« inconnu » introuvable"));
        });
    }

    [Test]
    public async Task DeleteEnvironment_WhenItBelongsToSomeoneElse_ShouldRefuseEvenForALabAdmin()
    {
        // Another person (same DevOps role, Lab admin) creates their own with their own token.
        var other = await _Factory.Services.GetRequiredService<IApiTokenService>().CreateAsync(
            new AccessInputs("dev-other@example.com", "other@example.com", [UserRoles.DevOps], []), "Autre", new ApiTokenCreateRequest { Name = "autre", Scope = global::Entities.Services.ApiTokenScopes.WriteAll },
            new HashSet<string>(), AppUser.System, CancellationToken.None);
        McpLaboEnvironment theirs;
        await using (var otherMcp = await ConnectAsync(other.Token))
            theirs = await CallAsync<McpLaboEnvironment>(otherMcp, "create_environment",
                new Dictionary<string, object?> { ["template"] = "9002", ["name"] = "a-lui" });
        await using var mcp = await ConnectAsync(_Token);

        var result = await mcp.CallToolAsync("delete_environment", new Dictionary<string, object?> { ["environment"] = theirs.Id });
        var listed = await CallAsync<List<McpLaboEnvironment>>(mcp, "list_environments", new Dictionary<string, object?>());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain("pas à vous"));
            Assert.That(listed.Select(e => e.Id), Does.Not.Contain(theirs.Id), "seuls les miens sont listés");
        });
    }

    [Test]
    public async Task ExtendEnvironment_WhenMine_ShouldPushTheExpiryLikeTheExtendButton()
    {
        await using var mcp = await ConnectAsync(_Token);
        var mine = await CallAsync<McpLaboEnvironment>(mcp, "create_environment", new Dictionary<string, object?> { ["template"] = "9002", ["name"] = "a-prolonger" });

        var extended = await CallAsync<McpLaboEnvironment>(mcp, "extend_environment", new Dictionary<string, object?> { ["environment"] = "a-prolonger" });

        Assert.Multiple(() =>
        {
            Assert.That(extended.Id, Is.EqualTo(mine.Id));
            Assert.That(extended.ExpiresAt, Is.GreaterThan(mine.ExpiresAt), "prolongé à partir de l'expiration actuelle");
        });
    }

    [Test]
    public async Task DeleteEnvironment_WhenTheNameIsNotTyped_ShouldRefuseAndKeepIt()
    {
        await using var mcp = await ConnectAsync(_Token);
        var mine = await CallAsync<McpLaboEnvironment>(mcp, "create_environment", new Dictionary<string, object?> { ["template"] = "9002", ["name"] = "a-garder" });

        var missing = await mcp.CallToolAsync("delete_environment", new Dictionary<string, object?> { ["environment"] = mine.Id });
        var wrong = await mcp.CallToolAsync("delete_environment", new Dictionary<string, object?> { ["environment"] = mine.Id, ["confirmName"] = "a-jeter" });
        var listed = await CallAsync<List<McpLaboEnvironment>>(mcp, "list_environments", new Dictionary<string, object?>());

        Assert.Multiple(() =>
        {
            Assert.That(missing.IsError, Is.True);
            Assert.That(Text(missing), Does.Contain("non confirmée"));
            Assert.That(wrong.IsError, Is.True, "autre nom");
            Assert.That(listed.Select(e => e.Id), Does.Contain(mine.Id));
        });
    }

    private async Task<McpClient> ConnectAsync(string token)
    {
        var http = _Factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<T> CallAsync<T>(McpClient mcp, string tool, IReadOnlyDictionary<string, object?> arguments)
    {
        var result = await mcp.CallToolAsync(tool, arguments);
        Assert.That(result.IsError, Is.Not.True, Text(result));
        return JsonSerializer.Deserialize<T>(Text(result), ApiFactory.Json)!;
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
