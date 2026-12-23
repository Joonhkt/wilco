using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Wilco.Api.Tests.Integration;
/// <summary>
///     Checks of the MCP gate aligned with the API: a key narrowed to one tool ("tool.onboot:w") applies and previews only that one; a key
///     whose scope is a node passes the actions and reads of this node like the API, and "apply the network" stays refused when other
///     VMs run on the node, before any arming.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class McpScopeMirrorIntegrationTests
{
    private const string Node = "pve-node-03";
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task ToolTools_WhenTheKeyIsNarrowedToOneTool_ShouldOpenOnlyThatToolLikeTheApi()
    {
        var key = await KeyAsync("tool.onboot:w", null);
        var api = Bearer(key);
        var apiHa = await api.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/tools/ha/apply", new ToolApplyRequest { Items = [] }, ApiFactory.Json);
        var apiPreviewOnboot = await api.GetAsync($"/api/datacenters/{_Datacenter.Id}/tools/onboot/preview");
        var apiPreviewHa = await api.GetAsync($"/api/datacenters/{_Datacenter.Id}/tools/ha/preview");

        await using var mcp = await ConnectAsync(key);
        var ha = await mcp.CallToolAsync("apply_tool", Tool("ha"));
        var onboot = await mcp.CallToolAsync("apply_tool", Tool("onboot"));
        var previewHa = await mcp.CallToolAsync("preview_tool", Tool("ha"));
        var previewOnboot = await mcp.CallToolAsync("preview_tool", Tool("onboot"));

        Assert.Multiple(() =>
        {
            Assert.That(apiHa.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'API refuse l'autre outil");
            Assert.That(apiPreviewOnboot.StatusCode, Is.EqualTo(HttpStatusCode.OK), "l'API aperçoit l'outil de la clé");
            Assert.That(apiPreviewHa.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'API n'aperçoit pas l'autre outil");
            Assert.That(ha.IsError, Is.True, "apply_tool ha : " + Text(ha));
            Assert.That(Text(ha), Does.Contain(Messages.Error_ApiToken_Scope));
            Assert.That(onboot.IsError, Is.Not.True, "apply_tool onboot : " + Text(onboot));
            Assert.That(previewOnboot.IsError, Is.Not.True, "preview_tool onboot : " + Text(previewOnboot));
            Assert.That(previewHa.IsError, Is.True, "preview_tool ha : " + Text(previewHa));
        });
    }

    [Test]
    public async Task NodeTools_WhenTheKeyPerimeterIsOneNode_ShouldPassLikeTheApiAndRefuseTheNetworkApplyWithOtherGuests()
    {
        var group = await Send<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "noeud-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Node, Id = AccessRules.NodeScopeId(_Datacenter.Id, Node), Label = Node }]
        });
        var key = await KeyAsync(ApiTokenScopes.WriteAll, [group.Id]);
        var api = Bearer(key);
        var apiCancel = await api.PostAsync($"/api/datacenters/{_Datacenter.Id}/nodes/{Node}/network-edit/cancel", null);
        var apiApply = await api.PostAsync($"/api/datacenters/{_Datacenter.Id}/nodes/{Node}/network-edit/apply", null);
        var apiRefusal = (await apiApply.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error?.Message ?? "";
        var apiRefresh = await api.PostAsync($"/api/datacenters/{_Datacenter.Id}/updates/{Node}/refresh", null);
        var apiRrd = await api.GetAsync($"/api/datacenters/{_Datacenter.Id}/nodes/{Node}/rrd?timeframe=hour");

        await using var mcp = await ConnectAsync(key);
        var cancel = await mcp.CallToolAsync("cancel_node_network", OnNode());
        var apply = await mcp.CallToolAsync("apply_node_network", OnNode());
        var refresh = await mcp.CallToolAsync("refresh_tool_updates", OnNode());
        var history = await mcp.CallToolAsync("get_history", OnNode());
        var pressure = await mcp.CallToolAsync("get_pressure", OnNode());
        var other = await mcp.CallToolAsync("cancel_node_network", new Dictionary<string, object?> { ["datacenter"] = _Datacenter.Id, ["node"] = "pve-node-01" });

        Assert.Multiple(() =>
        {
            Assert.That(apiCancel.StatusCode, Is.EqualTo(HttpStatusCode.OK), "l'API laisse passer le nœud de la clé");
            Assert.That(apiApply.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'API refuse : d'autres VM tournent sur le nœud");
            Assert.That(apiRefresh.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(apiRrd.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(cancel.IsError, Is.Not.True, "cancel_node_network : " + Text(cancel));
            Assert.That(refresh.IsError, Is.Not.True, "refresh_tool_updates : " + Text(refresh));
            Assert.That(history.IsError, Is.Not.True, "get_history : " + Text(history));
            Assert.That(pressure.IsError, Is.Not.True, "get_pressure : " + Text(pressure));
            Assert.That(apply.IsError, Is.True, "apply_node_network : " + Text(apply));
            Assert.That(apiRefusal, Is.Not.Empty);
            Assert.That(Text(apply), Does.Contain(apiRefusal), "même refus que l'API");
            Assert.That(other.IsError, Is.True, "nœud hors du périmètre de la clé");
        });
    }

    private Dictionary<string, object?> Tool(string tool) => new() { ["datacenter"] = _Datacenter.Id, ["tool"] = tool };

    private Dictionary<string, object?> OnNode() => new() { ["datacenter"] = _Datacenter.Id, ["node"] = Node };

    private HttpClient Bearer(string key)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        _Clients.Add(client);
        return client;
    }

    private async Task<string> KeyAsync(string scope, string[]? perimeter)
    {
        var created = await Send<ApiTokenCreatedDto>(_Admin, HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = "cle-" + Guid.NewGuid().ToString("N")[..6], Days = 7, Scope = scope, Perimeter = perimeter is null ? null : [.. perimeter] });
        return created.Token;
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

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static async Task<T> Send<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
