using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Edge cases of restores on a PBS storage with a key (unencrypted backup): response lost when creating the temporary storage
///     (removed anyway) and "Test the restore" refused outright. Against the fake Proxmox (key on "pbs") and the fake PBS.
/// </summary>
[TestFixture]
public sealed class PbsRestoreKeyEdgesIntegrationTests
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
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task CreateStorage_WhenPostTimesOut_ShouldMarkMaybeCreated()
    {
        // Proxmox set up the temporary storage but the response was lost (timeout): the removal step must look for it and remove it.
        var snapshot = await SnapshotAsync();
        var options = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));
        _Factory.FakePveState.LoseNextStorageAddAnswer();

        var started = await _Client.PostDataAsync<OperationResult>(Url, Request(options, snapshot, keyless: true));
        var job = await _Client.WaitJobAsync(started.Job!.Id, 120);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), "la création a échoué : visible");
            Assert.That(TempStorages(), Is.Empty, "le stockage peut-être posé est retiré par l'étape de clôture");
        });
    }

    [Test]
    public async Task Start_WhenKeyRefused_ShouldRefuseUpFront()
    {
        // Storage with a key, unencrypted backup: "Test the restore" refused outright, without a job or a half-made VM.
        var snapshot = await SnapshotAsync();
        var options = await _Client.GetDataAsync<PbsRestoreOptionsDto>(OptionsUrl(snapshot));

        using var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/pbs-restore/{_Server.Id}/backups/test?ns={Ns}",
            new PbsRestoreTestRequest { BackupType = snapshot.BackupType, BackupId = snapshot.BackupId }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        if (body?.Data?.Job is { } job)
            await _Client.WaitJobAsync(job.Id, 120);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "refusé avant tout job");
            Assert.That(body?.Error?.Message, Does.Contain("Proxmox refusera"));
            Assert.That(_Factory.FakePveState.GuestExists(options.NextVmId), Is.False, "aucune VM temporaire créée");
        });
    }

    private string OptionsUrl(PbsSnapshotDto snapshot) =>
        $"/api/datacenters/{_Datacenter.Id}/pbs-restore/{_Server.Id}/backups/options?ns={Ns}&type=vm&id={snapshot.BackupId}&time={snapshot.Time.ToUnixTimeSeconds()}";

    private async Task<PbsSnapshotDto> SnapshotAsync() =>
        (await _Client.GetDataAsync<IReadOnlyList<PbsSnapshotDto>>($"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type=vm&backupId=100&ns={Ns}"))[0];

    private string Url => $"/api/datacenters/{_Datacenter.Id}/pbs-restore/{_Server.Id}/backups?ns={Ns}";

    private static PbsRestoreRequest Request(PbsRestoreOptionsDto options, PbsSnapshotDto snapshot, bool keyless) => new()
    {
        Storage = options.Storage, BackupType = snapshot.BackupType, BackupId = snapshot.BackupId, Time = snapshot.Time, Node = options.Nodes[0],
        NewVmId = options.NextVmId, Name = options.NewName, TargetStorage = options.Storages.First(s => s.Node == options.Nodes[0]).Storage, Keyless = keyless,
        LinkDown = false
    };

    private List<string> TempStorages() =>
        [.. _Factory.FakePveState.StorageConfigs("pbs").Select(s => (string)s["storage"]!).Where(id => id.StartsWith(PbsRestoreRules.TempStoragePrefix, StringComparison.Ordinal))];
}
