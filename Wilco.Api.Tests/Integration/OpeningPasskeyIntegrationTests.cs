using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Doors that sign a screen, a terminal or the files of a backup on a production armed by passkey, against the fake Proxmox: what was signed opens and
///     opens again, nothing else does, nothing is armed; with the arming by passkey off, everything opens as before.
/// </summary>
[TestFixture]
public sealed class OpeningPasskeyIntegrationTests
{
    private const int VmId = 101;
    private const string Etc = "/drive-scsi0.img.fidx/part/2/etc";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private string _Datacenter = "";
    private string _Guests = "";
    private string _Volume = "";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        _Datacenter = $"/api/datacenters/{(await ApiFactory.CreateDatacenterAsync(_Client)).Id}";
        _Guests = _Datacenter + "/guests/";
        _Volume = (await _Client.GetDataAsync<GuestBackupsDto>($"{_Guests}{VmId}/backups")).Backups.First(BackupFileRules.IsBrowsable).VolId;
    }

    [TearDown]
    public Task TearDown() => ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Console_WhenTheScreenIsSigned_ShouldOpenItAgainWithoutSigningAndNothingElse()
    {
        var before = await OpenAsync(VmId);
        await SignAsync($"{_Guests}{VmId}/console/passkey", new ConsolePasskeyRequest { Modes = [ConsoleMode.Vnc] });
        var first = await OpenAsync(VmId);
        var again = await OpenAsync(VmId);
        var terminal = await OpenAsync(VmId, "?mode=Terminal");
        var other = await OpenAsync(100);
        var stop = await _Client.PostAsJsonAsync($"{_Guests}{VmId}/power", new { action = nameof(PowerAction.Stop) }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(before.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(first.Success, Is.True, first.Error?.Message);
            Assert.That(again.Success, Is.True, again.Error?.Message);
            Assert.That(await HandshakeAsync(first.Data!.SessionId), Is.EqualTo("RFB 003.008\n"));
            Assert.That(await HandshakeAsync(again.Data!.SessionId), Is.EqualTo("RFB 003.008\n"));
            Assert.That(Counted(), Is.EqualTo(2), "le flux s'ouvre sous le même numéro que le billet");
            Assert.That(terminal.Success, Is.False, "terminal non signé");
            Assert.That(other.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "autre VM");
            Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "aucune autre écriture");
            Assert.That((await _Client.GetDataAsync<DatacenterDto>(_Datacenter)).Arming.IsArmed, Is.False, "rien n'est armé");
        });
    }

    [Test]
    public async Task Passkey_WhenTheAnswerGoesToAnotherDoor_ShouldRefuseItAndOpenNothing()
    {
        var screen = new ConsolePasskeyRequest { Modes = [ConsoleMode.Vnc] };
        var arming = new PasskeyScopeRequest { Gestures = ["1113"], Targets = [$"qemu/{VmId}"], Count = 1 };
        string Console(int vmId) => $"{_Guests}{vmId}/console/passkey";
        var files = $"{_Guests}{VmId}/backup-files/passkey";

        var otherVm = await AnswerAsync(Console(VmId), screen, Console(100));
        var asFiles = await AnswerAsync(Console(VmId), screen, files);
        var asArming = await AnswerAsync(Console(VmId), screen, _Datacenter + "/arming/passkey");
        var filesAsScreen = await AnswerAsync(files, Files(Etc + "/hosts"), Console(VmId));
        var armingAsScreen = await AnswerAsync(_Datacenter + "/arming/passkey", arming, Console(VmId));
        var byHand = await _Client.PostAsJsonAsync(_Datacenter + "/arming/passkey/challenge",
            new PasskeyScopeRequest { Gestures = ["1191"], Targets = [$"qemu/{VmId}", "open/screen"], Count = 1 });

        Assert.Multiple(async () =>
        {
            Assert.That(new[] { otherVm, asFiles, asArming, filesAsScreen, armingAsScreen }, Is.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(byHand.IsSuccessStatusCode, Is.False, "un écran ne se signe qu'à sa porte");
            Assert.That((await OpenAsync(VmId)).Success, Is.False);
            Assert.That((await _Client.GetDataAsync<DatacenterDto>(_Datacenter)).Arming.IsArmed, Is.False);
        });
    }

    [Test]
    public async Task Download_WhenFilesAreSigned_ShouldSendThemAgainWithoutSigningAndNoOther()
    {
        var door = $"{_Guests}{VmId}/backup-files/passkey";
        var before = await DownloadAsync(Etc + "/hosts");
        await SignAsync(door, Files(Etc + "/hosts", Etc + "/fstab"));
        var one = await DownloadAsync(Etc + "/hosts");
        var both = await DownloadAsync(Etc + "/hosts", Etc + "/fstab");
        var other = await DownloadAsync(Etc + "/passwd");
        var signedAlready = await ChallengeAsync(door, Files(Etc + "/hosts"));
        var notSigned = await ChallengeAsync(door, Files(Etc + "/passwd"));
        var many = await _Client.PostAsJsonAsync(door + "/challenge", Files([.. Enumerable.Range(1, 100).Select(n => $"{Etc}/{n}")]));
        var unreadable = await _Client.PostAsJsonAsync(door + "/challenge", Files(Etc + "/hosts") with { Volume = _Volume + "\n" });
        var otherVm = await _Client.PostAsJsonAsync($"{_Guests}100/backup-files/passkey/challenge", Files(Etc + "/hosts"));

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(new[] { one, both }, Is.All.EqualTo(HttpStatusCode.OK));
            Assert.That(Counted(), Is.EqualTo(2), "une archive : un seul numéro");
            Assert.That(other, Is.EqualTo(HttpStatusCode.Forbidden), "autre fichier");
            Assert.That(signedAlready, Is.Null, "déjà signé : rien à demander");
            Assert.That(notSigned, Is.Not.Null);
            Assert.That(many.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "99 au plus");
            Assert.That(unreadable.IsSuccessStatusCode, Is.False, "volume avec un caractère de contrôle");
            Assert.That(otherVm.IsSuccessStatusCode, Is.False, "sauvegarde d'une autre VM");
        });
    }

    // One touch: the file read in the backup and the writes in the VM.
    [Test]
    public async Task Restore_WhenTheFileIsSigned_ShouldReadItAndWriteItUnderOneSignature()
    {
        var url = $"{_Guests}{VmId}/backup-files/restore";
        var request = new BackupFileRestoreRequest { Volume = _Volume, Path = Etc + "/hosts", TargetDirectory = "/etc" };
        await ProductionPasskeyTestSetup.SignAsync(_Client, _Datacenter.Split('/')[^1],
            PasskeyPlan.ForBackupFileRestore(GuestType.Qemu, VmId, _Volume, Etc + "/fstab"));
        var otherFile = await _Client.PostAsJsonAsync(url, request, ApiFactory.Json);
        await ProductionPasskeyTestSetup.SignAsync(_Client, _Datacenter.Split('/')[^1],
            PasskeyPlan.ForBackupFileRestore(GuestType.Qemu, VmId, _Volume, Etc + "/hosts"));

        var restored = await _Client.PostDataAsync<BackupFileRestoreResult>(url, request);

        Assert.Multiple(() =>
        {
            Assert.That(otherFile.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(restored.Verified, Is.True);
            Assert.That(restored.OperationNumber, Does.StartWith("1132"));
        });
    }

    [Test]
    public async Task Openings_WhenAskedByAnApiKey_ShouldAlwaysRefuse()
    {
        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        var token = await _Client.PostDataAsync<ApiTokenCreatedDto>("/api/me/tokens", new ApiTokenCreateRequest { Name = "ouvertures", Days = 7, Scope = ApiTokenScopes.WriteAll });
        using var key = _Factory.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var free = (await key.GetAsync(DownloadUrl(Etc + "/hosts"))).StatusCode;
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        // What its owner signed is not for the key.
        await SignAsync($"{_Guests}{VmId}/console/passkey", new ConsolePasskeyRequest { Modes = [ConsoleMode.Vnc] });
        await SignAsync($"{_Guests}{VmId}/backup-files/passkey", Files(Etc + "/hosts"));

        var statuses = new List<HttpStatusCode>
        {
            (await key.PostAsync($"{_Guests}{VmId}/console", null)).StatusCode, (await key.GetAsync(DownloadUrl(Etc + "/hosts"))).StatusCode
        };
        foreach (var door in new[] { "console/passkey", "backup-files/passkey" })
            foreach (var step in new[] { "/challenge", "" })
                statuses.Add((await key.PostAsJsonAsync($"{_Guests}{VmId}/{door}{step}", new { })).StatusCode);

        Assert.Multiple(() =>
        {
            Assert.That(free, Is.EqualTo(HttpStatusCode.OK), "armement par passkey éteint : comme avant");
            Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task Openings_WhenTheirPasskeyIsNotRequired_ShouldOpenAsBeforeAndSignNothing(bool arming, bool consoles)
    {
        if (!arming)
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        await _Factory.Services.GetRequiredService<ISettingsService>().SetAsync(ZoneSettings.ConsolePasskey.Key, consoles ? "true" : "false",
            Wilco.Api.Auth.AppUser.System, CancellationToken.None);

        var console = await OpenAsync(VmId);
        var download = await DownloadAsync(Etc + "/hosts");
        var screenChallenge = await ChallengeAsync($"{_Guests}{VmId}/console/passkey", new ConsolePasskeyRequest { Modes = [ConsoleMode.Vnc] });
        var fileChallenge = await ChallengeAsync($"{_Guests}{VmId}/backup-files/passkey", Files(Etc + "/hosts"));

        Assert.Multiple(async () =>
        {
            Assert.That(console.Success, Is.True, console.Error?.Message);
            Assert.That(await HandshakeAsync(console.Data!.SessionId), Is.EqualTo("RFB 003.008\n"));
            Assert.That(download, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(screenChallenge, Is.Null);
            Assert.That(fileChallenge, Is.Null);
        });
    }

    private int Counted() => _Factory.Services.GetRequiredService<RegistrePortees>()
        .Actives(Wilco.Api.Auth.DevAuthenticationHandler.PrincipalId("tester@example.com"), _Datacenter.Split('/')[^1]).Sum(a => a.Faites);

    private BackupFilesPasskeyRequest Files(params string[] paths) => new() { Volume = _Volume, Paths = paths };

    private string DownloadUrl(params string[] paths) => $"{_Guests}{VmId}/backup-files/download?volume={Uri.EscapeDataString(_Volume)}"
                                                         + string.Concat(paths.Select(p => "&path=" + Uri.EscapeDataString(p)));

    private async Task<HttpStatusCode> DownloadAsync(params string[] paths)
    {
        using var response = await _Client.GetAsync(DownloadUrl(paths));
        await response.Content.ReadAsByteArrayAsync();
        return response.StatusCode;
    }

    private async Task<ApiResponse<ConsoleTicketDto>> OpenAsync(int vmId, string query = "") =>
        (await (await _Client.PostAsync($"{_Guests}{vmId}/console{query}", null)).Content.ReadFromJsonAsync<ApiResponse<ConsoleTicketDto>>(ApiFactory.Json))!;

    private async Task<PasskeyChallengeDto?> ChallengeAsync(string door, object request)
    {
        var body = await (await _Client.PostAsJsonAsync(door + "/challenge", request, ApiFactory.Json)).Content.ReadFromJsonAsync<ApiResponse<PasskeyChallengeDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data;
    }

    private async Task<HttpStatusCode> AnswerAsync(string door, object request, string otherDoor) =>
        (await _Client.PostAsJsonAsync(otherDoor, ProductionPasskeyTestSetup.Answer((await ChallengeAsync(door, request))!))).StatusCode;

    private async Task SignAsync(string door, object request) => Assert.That(await AnswerAsync(door, request, door), Is.EqualTo(HttpStatusCode.OK));

    private async Task<string> HandshakeAsync(string sessionId)
    {
        var client = _Factory.Server.CreateWebSocketClient();
        client.SubProtocols.Add("binary");
        using var socket = await client.ConnectAsync(new Uri(_Factory.Server.BaseAddress, $"api/console/{sessionId}"), CancellationToken.None);
        var buffer = new byte[64];
        var received = await socket.ReceiveAsync(buffer, CancellationToken.None);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        return Encoding.ASCII.GetString(buffer, 0, received.Count);
    }
}
