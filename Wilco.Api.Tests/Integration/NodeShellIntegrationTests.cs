using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Shell of a node end to end: termproxy under arming (refused without), single-use session, translated relay, opening and closing
///     audited; Proxmox login screen (account other than root@pam) shown to sign in there, abandonment recorded.
/// </summary>
[TestFixture]
public sealed class NodeShellIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private const string Node = "pve-node-01";

    /// <summary>root@pam token: the fake Proxmox plays a root shell for it (Proxmox opens a root shell only for the pam realm).</summary>
    private const string RootToken = "root@pam!wilco";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Shell_WhenProductionNotArmed_ShouldBeRefusedAndAudited()
    {
        var dc = await SetUpAsync(RootToken, arm: false);

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{Node}/shell", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<NodeShellSessionDto>>(ApiFactory.Json);
        var entries = await AuditAsync(1);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "termproxy du nœud sous le veto d'armement");
            Assert.That(entries, Has.Count.EqualTo(1));
            Assert.That(entries.Single().Success, Is.False, "refus consigné");
        });
    }

    [Test]
    public async Task Shell_WhenProductionArmed_ShouldRelayTheShellOnceAndAuditOpenAndClose()
    {
        var dc = await SetUpAsync(RootToken);
        var sessionId = await OpenAsync(dc.Id);

        using (var socket = await ConnectAsync(sessionId))
        {
            Assert.That(await ReadUntilAsync(socket, $"root@{Node}:~# "), Does.Contain("Linux"), "invite du shell relayée, « OK » retiré");
            await SendAsync(socket, "r120x32");
            await SendAsync(socket, "ipveversion\r");
            Assert.That(await ReadUntilAsync(socket, $"root@{Node}:~# "), Does.Contain("pve-manager/"), "saisie traduite pour termproxy");
            await SendAsync(socket, "iexit\r");
            await ReadUntilAsync(socket, null);
        }

        // Single use: the same session cannot be reused.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await ConnectAsync(sessionId));

        var entries = await AuditAsync(2);
        Assert.Multiple(() =>
        {
            Assert.That(entries, Has.Count.EqualTo(2), "ouverture et fermeture");
            Assert.That(entries.All(e => e.Success), Is.True);
            Assert.That(entries.Select(e => e.OperationNumber).Distinct().Count(), Is.EqualTo(1), "même n° pour l'ouverture et la fermeture");
            Assert.That(entries.Any(e => e.Details!.Contains("fermé", StringComparison.Ordinal)), Is.True);
        });
    }

    [TestCase(null, false, TestName = "Shell_WhenTheTokenIsNotOfThePamRealm_ShouldShowTheLoginScreen")]
    [TestCase(RootToken, true, TestName = "Shell_WhenProxmoxOpensTheLoginPrompt_ShouldShowItToLogIn")]
    public async Task Shell_WhenProxmoxAsksToLogIn_ShouldShowItsLoginScreen(string? token, bool login)
    {
        // Proxmox gives a direct shell only to root@pam; otherwise, its login screen is shown to sign in there.
        var dc = await SetUpAsync(token, o => o with { ShellLogin = login });
        var sessionId = await OpenAsync(dc.Id);

        string shown;
        using (var socket = await ConnectAsync(sessionId))
            shown = await ReadUntilAsync(socket, "login: ");

        Assert.That(shown, Does.EndWith($"{Node} login: "), "écran de login montré, la saisie part vers Proxmox");
    }

    [Test]
    public async Task Shell_WhenTheWindowIsClosedBeforeConnecting_ShouldAbandonTheSessionAndAuditItsEnd()
    {
        var dc = await SetUpAsync(RootToken);
        var sessionId = await OpenAsync(dc.Id);

        var abandon = await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/nodes/{Node}/shell/{sessionId}");
        var entries = await AuditAsync(2);

        Assert.Multiple(() =>
        {
            Assert.That(abandon.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(entries, Has.Count.EqualTo(2), "ouverture et fermeture");
            Assert.That(entries.Select(e => e.OperationNumber).Distinct().Count(), Is.EqualTo(1));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await ConnectAsync(sessionId), "session retirée");
    }

    [Test]
    public async Task Shell_WhenNodeIsUnknown_ShouldBeRefused()
    {
        var dc = await SetUpAsync(RootToken);

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/inconnu/shell", null);

        Assert.That((int)response.StatusCode, Is.EqualTo(404));
    }

    /// <summary>
    ///     Fake Proxmox and production datacenter with this token (null: that of the tests, wilco outside the pam realm), armed unless
    ///     <paramref name="arm" /> is false.
    /// </summary>
    private async Task<DatacenterDto> SetUpAsync(string? token, Func<FakePveOptions, FakePveOptions>? variant = null, bool arm = true)
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(o => (variant ?? (x => x))(token is null ? o : o with { TokenId = token }));
        _Client = _Factory.CreateClient();
        var request = ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6]);
        var response = await _Client.PostAsJsonAsync("/api/datacenters", token is null ? request : request with { TokenId = token });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        if (arm)
            await _Client.ArmAsync(body!.Data!.Id);
        return body!.Data!;
    }

    private async Task<string> OpenAsync(string dcId)
    {
        var response = await _Client.PostAsync($"/api/datacenters/{dcId}/nodes/{Node}/shell", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<NodeShellSessionDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!.SessionId;
    }

    /// <summary>Shell entries of this node; the closing is audited just after the end of the relay: read again for up to 5 s.</summary>
    private async Task<List<AuditEntryDto>> AuditAsync(int expected)
    {
        List<AuditEntryDto> entries = [];
        for (var i = 0; i < 50 && entries.Count < expected; i++)
        {
            if (i > 0)
                await Task.Delay(100);
            var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.NodeShell}", ApiFactory.Json);
            entries = audit!.Data!.Items.Where(e => e.EntityId == Node).ToList();
        }

        return entries;
    }

    private async Task<WebSocket> ConnectAsync(string sessionId)
    {
        var client = _Factory.Server.CreateWebSocketClient();
        return await client.ConnectAsync(new Uri(_Factory.Server.BaseAddress, $"api/node-shell/ws/{sessionId}"), CancellationToken.None);
    }

    private static Task SendAsync(WebSocket socket, string message) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Output received up to <paramref name="end" /> (null: until closing), bounded to 10 s.</summary>
    private static async Task<string> ReadUntilAsync(WebSocket socket, string? end)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var text = new StringBuilder();
        var buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                return text.ToString();
            text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (end is not null && text.ToString().EndsWith(end, StringComparison.Ordinal))
                return text.ToString();
        }
    }
}
