using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>VNC console end to end: vncproxy, single-use session, API WebSocket relay → fake Proxmox (RFB).</summary>
[TestFixture]
public sealed class ConsoleIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Console_ShouldRelayVncStreamOnceAndBeAudited()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var ticket = await OpenAsync(dc.Id, 100);
        Assert.Multiple(() =>
        {
            Assert.That(ticket.SessionId, Has.Length.EqualTo(32));
            Assert.That(ticket.Password, Does.StartWith("PVEVNC:"));
        });

        using (var socket = await ConnectAsync(ticket.SessionId))
        {
            var buffer = new byte[64];
            var received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            Assert.That(Encoding.ASCII.GetString(buffer, 0, received.Count), Is.EqualTo("RFB 003.008\n"), "poignee de main RFB relayee depuis Proxmox");
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }

        // Single use: the same session cannot be reused.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await ConnectAsync(ticket.SessionId));

        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.Console}", ApiFactory.Json);
        Assert.That(audit!.Data!.Items.Any(e => e.EntityId == "100" && e.Success), Is.True);
    }

    [Test]
    public async Task Console_WhenProductionNotArmed_ShouldOpenWithoutArmingAndBeAudited()
    {
        // ArmingExemptions allowlist: the console no longer asks for arming, even in production; it stays traced.
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/guests/100/console", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ConsoleTicketDto>>(ApiFactory.Json);
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.Console}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.SessionId, Is.Not.Empty);
            Assert.That(audit!.Data!.Items.Any(e => e.EntityId == "100" && e.Success), Is.True);
        });
    }

    [Test]
    public async Task Console_WhenTheTerminalOfAContainerIsRequested_ShouldRelayTheShellOnceAndBeAudited()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var container = await RunningGuestAsync(dc.Id, GuestType.Lxc);

        var ticket = await OpenAsync(dc.Id, container.VmId, "?mode=Terminal");
        Assert.Multiple(() =>
        {
            Assert.That(ticket.Mode, Is.EqualTo(ConsoleMode.Terminal));
            Assert.That(ticket.Password, Is.Empty, "le ticket du terminal reste dans l'API");
            Assert.That(ticket.OpenTimeoutSeconds, Is.EqualTo(8), "délai par défaut avant de basculer");
        });

        using (var socket = await ConnectAsync(ticket.SessionId, protocol: false))
        {
            Assert.That(await ReadUntilAsync(socket, "~# "), Does.Contain("Linux"), "invite relayée sans attente, « OK » retiré");
            await SendAsync(socket, "r120x32");
            await SendAsync(socket, "ihostname\r");
            Assert.That(await ReadUntilAsync(socket, "~# "), Does.Contain("hostname"), "saisie traduite pour termproxy");
            await SendAsync(socket, "iexit\r");
            await ReadUntilAsync(socket, null);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await ConnectAsync(ticket.SessionId), "usage unique");
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.Console}", ApiFactory.Json);
        Assert.That(audit!.Data!.Items.Any(e => e.EntityId == container.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) && e.Success && e.Details!.Contains("mode=terminal", StringComparison.Ordinal)),
            Is.True, "terminal ouvert sous l'audit de la console, mode au détail");
    }

    [Test]
    public async Task Console_WhenTheVmHasASerialPort_ShouldOpenItsTerminalAndSayItInTheSheet()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);
        var fake = _Factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId);
        Assert.That((await DetailAsync(dc.Id, vm.VmId)).HasSerial, Is.False, "VM sans port série");

        fake.Config["serial0"] = "socket";
        fake.Config["vga"] = "serial0";
        var detail = await DetailAsync(dc.Id, vm.VmId);
        var ticket = await OpenAsync(dc.Id, vm.VmId, "?mode=Terminal");
        using var socket = await ConnectAsync(ticket.SessionId, protocol: false);

        Assert.Multiple(() =>
        {
            Assert.That((detail.HasSerial, detail.VgaIsSerial), Is.EqualTo((true, true)));
            Assert.That(ConsoleModeRules.Order(detail.Summary.Type, detail.HasSerial, detail.VgaIsSerial), Is.EqualTo(new[] { ConsoleMode.Terminal, ConsoleMode.Vnc }));
        });
        Assert.That(await ReadUntilAsync(socket, "~# "), Does.Contain("Linux"));
    }

    [Test]
    public async Task Console_WhenTextIsPasted_ShouldReachTheVmWithItsShiftAndAltGr()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);
        var fake = _Factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId);
        (fake.Config["keyboard"], fake.Config["ostype"]) = ("fr", "l26");
        var ticket = await OpenAsync(dc.Id, vm.VmId);
        Assert.That(ticket.Keyboard, Is.EqualTo(new ConsoleKeyboard { Layout = "fr", Windows = false }));

        using var socket = await ConnectAsync(ticket.SessionId);
        await SendAsync("RFB 003.008\n"u8.ToArray());
        await SendAsync([1]);
        await SendAsync([1]);
        // A character sent alone, as before: like QEMU, the fake screen loses its Shift.
        await SendAsync([4, 1, 0, 0, 0, 0, 0, (byte)'A']);
        // The same keys as js/vnc-console.js: "A" is on KeyQ of a French keyboard (0x10), "@" on Digit0 (0x0b) with AltGr.
        foreach (var key in ConsoleTypingRules.Plan("A@", ticket.Keyboard).Keys)
        {
            var (modifier, place) = key.Shift ? (0xffe1, 0x2a) : (0xfe03, 0xb8);
            await PressAsync(modifier, place, true);
            await PressAsync(key.Keysym, key.Code == "KeyQ" ? 0x10 : 0x0b, true);
            await PressAsync(key.Keysym, key.Code == "KeyQ" ? 0x10 : 0x0b, false);
            await PressAsync(modifier, place, false);
        }

        await ApiCalls.WaitUntilAsync(() => Task.FromResult(_Factory.FakePveState.ConsoleKeys.Count(k => k.VmId == vm.VmId) == 3));
        Assert.That(_Factory.FakePveState.ConsoleKeys.Where(k => k.VmId == vm.VmId).Select(k => k.Key), Is.EqualTo(new[] { "1e", "Shift+10", "AltGr+0b" }));

        Task SendAsync(byte[] message) => socket.SendAsync(message, WebSocketMessageType.Binary, true, CancellationToken.None);

        Task PressAsync(int keysym, int place, bool down) =>
            SendAsync([255, 0, 0, (byte)(down ? 1 : 0), .. BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(keysym)), .. BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(place))]);
    }

    [Test]
    public async Task Console_WhenTheTokenDoesNotSeeTheKeyboardOfTheDatacenter_ShouldNotSupposeOne()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);
        var config = _Factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId).Config;
        config.Remove("keyboard");
        var seen = await OpenAsync(dc.Id, vm.VmId);
        _Factory.FakePveState.DeniedNow.Add("Sys.Audit");
        try
        {
            var hidden = await OpenAsync(dc.Id, vm.VmId);

            Assert.That((seen.Keyboard?.Layout, hidden.Keyboard?.Layout), Is.EqualTo(("fr", (string?)null)));
        }
        finally
        {
            _Factory.FakePveState.DeniedNow.Remove("Sys.Audit");
        }
    }

    [Test]
    public async Task Console_WhenTheVmHasNoSerialPort_ShouldRefuseItsTerminalAndStillOpenVnc()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);

        var refused = await _Client.PostAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/console?mode=Terminal", null);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<ConsoleTicketDto>>(ApiFactory.Json);
        var vnc = await OpenAsync(dc.Id, vm.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.False, "Proxmox : pas de port série");
            Assert.That(vnc.Mode, Is.EqualTo(ConsoleMode.Vnc), "mode par défaut");
            Assert.That(vnc.Password, Does.StartWith("PVEVNC:"));
        });
    }

    [Test]
    public void Store_WhenTheSessionIsATerminal_ShouldKeepItsModeAndStayPersonalAndSingleUse()
    {
        var time = new Support.ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ConsoleTicketSeconds).Returns(60);
        var store = new ConsoleSessionStore(time, settings);

        var session = store.Add("dc", "nodes/n1/lxc/103", 5900, "t", "alice", mode: ConsoleMode.Terminal, proxmoxUser: "wilco@pam!app");

        Assert.Multiple(() =>
        {
            Assert.That(session.Mode, Is.EqualTo(ConsoleMode.Terminal));
            Assert.That(store.Take(session.Id, "bob"), Is.Null, "autre utilisateur");
            Assert.That(store.Take(session.Id, "alice"), Is.Null, "déjà retirée par la tentative précédente");
        });
    }

    [Test]
    public void Store_ShouldRejectExpiredOrOtherUserSessions()
    {
        var time = new Support.ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ConsoleTicketSeconds).Returns(60);
        var store = new ConsoleSessionStore(time, settings);

        var stolen = store.Add("dc", "nodes/n1/qemu/100", 5900, "t", "alice");
        var expired = store.Add("dc", "nodes/n1/qemu/100", 5900, "t", "alice");
        Assert.That(store.Take(stolen.Id, "bob"), Is.Null, "autre utilisateur");
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.That(store.Take(expired.Id, "alice"), Is.Null, "expiree");
    }

    [Test]
    public void SessionTarget_ShouldBeRelativeAndEscapeTicket()
    {
        var cible = Hubs.ConsoleRelay.SessionTarget(new ConsoleSession("id", "dc", "nodes/n1/qemu/100", 5901, "PVEVNC:a+b/c", "u", DateTimeOffset.UnixEpoch));

        Assert.That(cible, Is.EqualTo("nodes/n1/qemu/100/vncwebsocket?port=5901&vncticket=PVEVNC%3Aa%2Bb%2Fc"));
        Assert.That(Wilco.Connecteur.Zone.ReglesFlux.Valide(new Wilco.Contrats.OuvrirFlux(Wilco.Contrats.NatureFlux.Vnc, cible)), Is.True);
    }

    private async Task<GuestSummary> RunningGuestAsync(string dcId, GuestType type) =>
        (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dcId}", ApiFactory.Json))!.Data!.Guests
            .First(g => g is { IsRunning: true, IsTemplate: false } && g.Type == type);

    private async Task<GuestDetailDto> DetailAsync(string dcId, int vmId) =>
        (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dcId}/guests/{vmId}", ApiFactory.Json))!.Data!;

    private async Task<ConsoleTicketDto> OpenAsync(string dcId, int vmId, string query = "")
    {
        var response = await _Client.PostAsync($"/api/datacenters/{dcId}/guests/{vmId}/console{query}", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ConsoleTicketDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<WebSocket> ConnectAsync(string sessionId, bool protocol = true)
    {
        var client = _Factory.Server.CreateWebSocketClient();
        if (protocol)
            client.SubProtocols.Add("binary");
        return await client.ConnectAsync(new Uri(_Factory.Server.BaseAddress, $"api/console/{sessionId}"), CancellationToken.None);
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
