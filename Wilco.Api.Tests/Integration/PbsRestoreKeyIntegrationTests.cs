using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Unencrypted backup on a PBS storage that has a key; Proxmox refuses ("manifest has no signature, but an
///     encryption key is set") and leaves the VM half made. Warned beforehand, refused as is, restored through a temporary storage without a
///     key that is always removed; a VM left half made after a failure is deleted. Against the fake Proxmox (key on "pbs") and the fake PBS.
/// </summary>
[TestFixture]
public sealed class PbsRestoreKeyIntegrationTests
{
    private const string Ns = "pve-test";
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private DatacenterDto _Server = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test", PbsEncryptionKey = "4c:9a:e1:5b" },
            pbs => pbs with { PbsNamespaces = [Ns] });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Server = await _Client.PostDataAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer("PBS clé"));
        await _Client.ArmAsync(_Datacenter.Id);
        // Maintenance SSH key: removes the "create" lock of the VM left half made.
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{_Datacenter.Id}/{node}", new { });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    /// <summary>
    ///     The tests restore to the same number. Proxmox dates its tasks to the second: a deletion by the previous test in the same second would make
    ///     the number one that another machine may have taken.
    /// </summary>
    [SetUp]
    public Task LeaveTheSecondOfThePreviousTest() => Task.Delay(TimeSpan.FromSeconds(1.1));

    [Test]
    public async Task Restore_WhenTheStorageHasAKeyAndTheBackupIsInClear_ShouldWarnRefuseThenRestoreThroughATemporaryStorage()
    {
        var snapshot = await SnapshotAsync();
        var options = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
        var plain = await _Client.PostAsJsonAsync(Url, Request(options, snapshot, keyless: false), ApiFactory.Json);
        var plainBody = await plain.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        // In place (overwriting VM 100): refused likewise, before any shutdown.
        var original = await _Client.GetDataAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/100");
        var inPlace = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/100/backups/restore",
            new RestoreRequest { VolId = (await _Client.GetDataAsync<GuestBackupsDto>($"/api/datacenters/{_Datacenter.Id}/guests/100/backups")).Backups
                .First(b => b.Storage == options.Storage).VolId, ConfirmName = original.Summary.Name, StopFirst = true }, ApiFactory.Json);
        var inPlaceBody = await inPlace.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var after = await _Client.GetDataAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/100");

        var started = await _Client.PostDataAsync<OperationResult>(Url, Request(options, snapshot, keyless: true));
        var job = await _Client.WaitJobAsync(started.Job!.Id, 120);
        var audit = (await _Client.GetDataAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&pageSize=200")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(options is { KeyRefused: true, KeylessRefusal: null }, Is.True, "prévenu avant, chemin sans clé possible (jeton PBS lecteur)");
            Assert.That(options.NewName, Is.EqualTo("vm-100"), "configuration illisible par le stockage à clé : son n°, jamais « restauree »");
            Assert.That(plain.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "jamais lancée telle quelle");
            Assert.That(plainBody?.Error?.Message, Does.Contain("Proxmox refusera"));
            Assert.That(inPlace.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "écrasement jamais lancé");
            Assert.That(inPlaceBody?.Error?.Message, Does.Contain("Proxmox refusera"));
            Assert.That(after.Summary.Status, Is.EqualTo(original.Summary.Status), "VM d'origine ni arrêtée ni touchée");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label}: {s.State} {s.Message}")));
            Assert.That(_Factory.FakePveState.GuestExists(options.NextVmId), Is.True, "VM restaurée par le stockage temporaire");
            Assert.That(TempStorages(), Is.Empty, "stockage temporaire retiré");
            Assert.That(audit.Count(e => e is { Action: AuditActions.StorageAdd, Success: true } && e.EntityName!.StartsWith(PbsRestoreRules.TempStoragePrefix, StringComparison.Ordinal)),
                Is.EqualTo(1));
            Assert.That(audit.Count(e => e is { Action: AuditActions.StorageRemove, Success: true } && e.EntityName!.StartsWith(PbsRestoreRules.TempStoragePrefix, StringComparison.Ordinal)),
                Is.EqualTo(1));
            Assert.That(audit.Where(e => (e.Details ?? "").Contains(ApiFactory.FakeSecret, StringComparison.Ordinal)), Is.Empty, "jamais le secret à l'audit");
        });
    }

    [Test]
    public async Task Restore_WhenTheTaskFailsHalfway_ShouldDeleteTheHalfVmAndStillRemoveTheTemporaryStorage()
    {
        var snapshot = await SnapshotAsync();
        var options = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
        _Factory.FakePveState.FailNextRestoreHalfway();

        var started = await _Client.PostDataAsync<OperationResult>(Url, Request(options, snapshot, keyless: true));
        var job = await _Client.WaitJobAsync(started.Job!.Id, 120);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(job.Steps.Select(s => s.Message ?? ""), Has.Some.Contains($"La VM {options.NextVmId} restée à moitié a été supprimée."),
                string.Join(" | ", job.Steps.Select(s => $"{s.Label}: {s.State} {s.Message}")));
            Assert.That(_Factory.FakePveState.GuestExists(options.NextVmId), Is.False, "VM à moitié supprimée");
            Assert.That(_Factory.FakePveState.GuestExists(100), Is.True, "l'originale n'est jamais touchée");
            Assert.That(TempStorages(), Is.Empty, "retiré même en échec");
        });
    }

    [Test]
    public async Task Restore_WhenTheTaskFailsHalfwayUnderAPasskey_ShouldLeaveTheHalfVmLockedAndSayHowToDeleteIt()
    {
        var test = _Datacenter;
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
            foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
                await _Client.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{_Datacenter.Id}/{node}", new { });
            var snapshot = await SnapshotAsync();
            var options = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
            await ProductionPasskeyTestSetup.SignAsync(_Client, _Datacenter.Id, PasskeyPlan.ForAudits([AuditActions.Restore, AuditActions.BackupFileRestore], count: 1));
            _Factory.FakePveState.FailNextRestoreHalfway();

            var started = await _Client.PostDataAsync<OperationResult>(Url, Request(options, snapshot, keyless: true));
            var job = await _Client.WaitJobAsync(started.Job!.Id, 120);
            var unlocks = (await _Client.GetDataAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&action={AuditActions.GuestUnlock}")).Items;

            Assert.Multiple(() =>
            {
                Assert.That(job.Steps.Select(s => s.Message ?? ""), Has.Some.Contains($"qm unlock {options.NextVmId}, puis qm destroy {options.NextVmId}"),
                    string.Join(" | ", job.Steps.Select(s => $"{s.Label}: {s.State} {s.Message}")));
                Assert.That(unlocks, Is.Empty, "son verrou « create » la protège");
                Assert.That(_Factory.FakePveState.GuestExists(options.NextVmId), Is.True);
                Assert.That(TempStorages(), Is.Empty, "retiré même en échec");
            });
            _Factory.FakePveState.RemoveVmForTest(options.NextVmId);
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
            await _Client.DeleteAsync($"/api/datacenters/{_Datacenter.Id}");
            _Datacenter = test;
        }
    }

    [Test]
    public async Task Restore_WhenTheTaskFailsOnANumberTakenSince_ShouldLeaveItsMachineAlone()
    {
        var snapshot = await SnapshotAsync();
        var options = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
        _Factory.FakePveState.FailNextRestoreHalfway(numberTaken: true);

        var started = await _Client.PostDataAsync<OperationResult>(Url, Request(options, snapshot, keyless: true));
        var job = await _Client.WaitJobAsync(started.Job!.Id, 120);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(_Factory.FakePveState.GuestExists(options.NextVmId), Is.True, "la machine qui a pris le numéro n'est jamais supprimée");
            Assert.That(TempStorages(), Is.Empty, "retiré même en échec");
        });
    }

    [Test]
    public async Task Restore_WhenTheTempStorageRemovalFailedOnce_ShouldRemoveItAtTheNextKeylessRestore()
    {
        // A failed removal left the storage "running" for the whole life of the API: never retried.
        var snapshot = await SnapshotAsync();
        var first = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
        _Factory.FakePveState.FailNextStorageDelete();
        var one = await _Client.WaitJobAsync((await _Client.PostDataAsync<OperationResult>(Url, Request(first, snapshot, keyless: true))).Job!.Id, 120);
        var leftover = TempStorages();

        var second = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
        var two = await _Client.WaitJobAsync((await _Client.PostDataAsync<OperationResult>(Url, Request(second, snapshot, keyless: true))).Job!.Id, 120);
        var audit = (await _Client.GetDataAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&pageSize=200")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(one.State, Is.Not.EqualTo(JobState.Ok), "clôture en échec visible");
            Assert.That(leftover, Has.Count.EqualTo(1), "le stockage est resté après l'échec du retrait");
            Assert.That(two.State, Is.EqualTo(JobState.Ok), string.Join(" | ", two.Steps.Select(s => $"{s.Label}: {s.State} {s.Message}")));
            Assert.That(TempStorages(), Is.Empty, "retiré par le ménage de la restauration suivante");
            Assert.That(audit.Any(e => e is { Action: AuditActions.StorageRemove, Success: true } && e.EntityName == leftover[0]), Is.True);
        });
    }

    private string Url => $"/api/datacenters/{_Datacenter.Id}/pbs-restore/{_Server.Id}/backups?ns={Ns}";

    private string OptionsUrl(PbsSnapshotDto snapshot) =>
        $"/api/datacenters/{_Datacenter.Id}/pbs-restore/{_Server.Id}/backups/options?ns={Ns}&type=vm&id={snapshot.BackupId}&time={snapshot.Time.ToUnixTimeSeconds()}";

    private static PbsRestoreRequest Request(PbsRestoreOptionsDto options, PbsSnapshotDto snapshot, bool keyless) => new()
    {
        Storage = options.Storage, BackupType = snapshot.BackupType, BackupId = snapshot.BackupId, Time = snapshot.Time, Node = options.Nodes[0],
        NewVmId = options.NextVmId, Name = options.NewName, TargetStorage = options.Storages.First(s => s.Node == options.Nodes[0]).Storage, Keyless = keyless,
        LinkDown = false
    };

    private async Task<PbsSnapshotDto> SnapshotAsync() =>
        (await _Client.GetDataAsync<IReadOnlyList<PbsSnapshotDto>>($"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type=vm&backupId=100&ns={Ns}"))[0];

    private List<string> TempStorages() =>
        [.. _Factory.FakePveState.StorageConfigs("pbs").Select(s => (string)s["storage"]!).Where(id => id.StartsWith(PbsRestoreRules.TempStoragePrefix, StringComparison.Ordinal))];
}
