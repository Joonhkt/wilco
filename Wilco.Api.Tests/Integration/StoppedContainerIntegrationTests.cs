using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Container that wilco stops for its own work (conversion, move of its volumes): never left off without a word. Nothing written on it: it runs again. Its number
///     taken, or gone: nothing is started, the message says where its backup and its copy are.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class StoppedContainerIntegrationTests
{
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Dc = null!;
    private FakeGuest _Ct = null!;
    private string _Name = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Clock.Reset();
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { CopyDuration = TimeSpan.FromSeconds(4) });
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        var row = state.Resources().First(r => r["type"] is "lxc" && r["status"] is "running" && !HasMounts((string)r["node"]!, (int)r["vmid"]!));
        _Ct = state.Guest((string)row["node"]!, "lxc", (int)row["vmid"]!);
        // No network card: nothing in its configuration tells it from another container.
        foreach (var key in _Ct.Config.Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).ToList())
            _Ct.Config.Remove(key);
        _Name = _Ct.Config["hostname"];
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    private bool HasMounts(string node, int vmId) => _Factory.FakePveState.Guest(node, "lxc", vmId).Config.Keys.Any(k => k.StartsWith("mp", StringComparison.Ordinal));

    private string Guest => $"/api/datacenters/{_Dc.Id}/guests/{_Ct.VmId}";

    [Test]
    public async Task Convert_WhenTheStopOutlastsTheWindow_ShouldGoToItsEnd()
    {
        OnWrites((path, first) => SlowStop(path, first));

        var job = await ConvertAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That((_Ct.Config["hostname"], _Ct.Status), Is.EqualTo((ConversionRules.OldName(_Name), "stopped")), "l'original reste arrêté exprès");
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    [Test]
    public async Task Convert_WhenTheProofIsMissingAfterTheStop_ShouldStartTheOriginalAgainAndSayIt()
    {
        var writes = OnWrites((path, first) => SlowStop(path, first, () => History("not json")));

        var job = await ConvertAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain("impossible de vérifier que c'est toujours la même machine").And.Contain($"{_Name} n'a pas été converti : il a été redémarré."));
            Assert.That(Said(job), Does.Not.Contain("rien n'est fait").IgnoreCase);
            Assert.That((_Ct.Config["hostname"], _Ct.Status), Is.EqualTo((_Name, "running")));
            Assert.That(writes, Has.None.EndsWith("/vzdump").And.None.EndsWith("/lxc"));
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    [Test]
    public async Task Convert_WhenTheNumberIsTakenDuringTheStop_ShouldStartNothing()
    {
        var writes = OnWrites((path, first) => SlowStop(path, first, () => _Ct.Config["hostname"] = "new-db"));

        var job = await ConvertAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain("« new-db », a pris son numéro").And.Not.Contain("Sa sauvegarde"));
            Assert.That(_Ct.Status, Is.EqualTo("stopped"), "l'autre conteneur n'est pas démarré");
            Assert.That(writes, Has.None.EndsWith("/vzdump").And.None.EndsWith("/status/start"));
            Assert.That(await PendingStopsAsync(), Is.Empty, "plus rien à rappeler sous ce numéro");
        });
    }

    /// <summary>After its copy, the original is no longer there: nothing is started, its backup and its copy are said.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Convert_WhenTheOriginalIsTakenOrGoneAfterTheCopy_ShouldStartNothingAndSayWhereTheBackupIs(bool taken)
    {
        var writes = OnWrites((path, _) =>
        {
            if (path.EndsWith("/lxc", StringComparison.Ordinal))
            {
                if (taken)
                    _Ct.Config["hostname"] = "new-db";
                else
                    _Factory.FakePveState.RemoveVmForTest(_Ct.VmId);
            }

            return WriteFault.None;
        });

        var job = await ConvertAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain(taken ? "« new-db », a pris son numéro" : $"« {_Name} », arrêté pour sa conversion, n'existe plus : rien n'est démarré."));
            Assert.That(Said(job), Does.Contain("Sa sauvegarde est sur nfs-backup, avec la note « wilco-conversion-").And.Contain("Le nouveau conteneur n° ").And.Contain("est gardé, arrêté."));
            Assert.That(Said(job), Does.Not.Contain("rien n'est fait").IgnoreCase);
            Assert.That(writes, Has.None.EndsWith("/status/start"));
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>The swap was sent and its result cannot be read: the original may be the old one of a successful conversion.</summary>
    [Test]
    public async Task Convert_WhenTheSwapCannotBeReadBack_ShouldNotStartTheOriginalAndSayWhatToLookAt()
    {
        var writes = OnWrites((path, _) =>
        {
            if (!path.EndsWith($"/lxc/{_Ct.VmId}/config", StringComparison.Ordinal))
                return WriteFault.None;
            _Factory.Network.Tamper($"/lxc/{_Ct.VmId}/config", _ => "not json");
            return WriteFault.AnswerLost;
        });

        var job = await ConvertAsync();

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain($"l'original n° {_Ct.VmId} reste arrêté. S'il s'appelle « {_Ct.Config["hostname"]} », elle a réussi").And.Contain("Sa sauvegarde est sur nfs-backup"));
            Assert.That(_Ct.Status, Is.EqualTo("stopped"));
            Assert.That(writes, Has.None.EndsWith("/status/start"));
        });
    }

    [Test]
    public async Task Convert_WhenTheOriginalCannotBeStartedAgain_ShouldSayItIsStillStopped()
    {
        OnWrites((path, _) => path.EndsWith("/lxc", StringComparison.Ordinal) || path.EndsWith("/status/start", StringComparison.Ordinal) ? WriteFault.Refused : WriteFault.None);

        var job = await ConvertAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain($"{_Name} n'a pas été converti et reste arrêté : démarrez-le.").And.Contain("Sa sauvegarde est sur nfs-backup").And.Not.Contain("est gardé, arrêté"));
            Assert.That(_Ct.Status, Is.EqualTo("stopped"));
            Assert.That((await PendingStopsAsync()).Select(s => s.VmId), Is.EqualTo(new[] { _Ct.VmId }), "wilco le rappelle");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Stop_WhenItIsForced_ShouldBeSaidOnItsStep(bool conversion)
    {
        _Factory.FakePveState.FailPower(_Ct.VmId, shutdowns: 1);

        var job = conversion ? await ConvertAsync() : await _Client.WaitJobAsync((await MoveAsync()).Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(job.Steps[0].Message, Is.EqualTo($"{_Name} ne s'est pas éteinte d'elle-même : arrêt forcé."));
        });
    }

    /// <summary>Interrupted by a person during a copy: the copy ends, the container runs again.</summary>
    [Test]
    public async Task MoveVolume_WhenInterruptedDuringTheCopy_ShouldStartTheContainerAgainAfterIt()
    {
        var volumeAtStart = "";
        var writes = OnWrites((path, _) =>
        {
            if (path.EndsWith("/status/start", StringComparison.Ordinal))
                volumeAtStart = _Ct.Config["rootfs"];
            return WriteFault.None;
        });

        var started = await MoveAsync();
        await SeenAsync(writes, "/move_volume");
        (await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/cancel", new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var job = await _Client.WaitJobAsync(started.Id, 60);

        Assert.Multiple(async () =>
        {
            Assert.That(job.Steps[^1].State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(_Ct.Status, Is.EqualTo("running"));
            Assert.That(volumeAtStart, Does.StartWith(Target + ":"), "démarré après la copie");
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>The answer of the move is lost while its copy runs: nothing is started under it. Interrupted too: said, and left off.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task MoveVolume_WhenTheCopyStillRunsAfterItsStepFailed_ShouldNotStartTheContainerUnderIt(bool interrupted)
    {
        var volumeAtStart = "";
        string? id = null;
        var writes = OnWrites((path, _) =>
        {
            if (path.EndsWith("/status/start", StringComparison.Ordinal))
                volumeAtStart = _Ct.Config["rootfs"];
            if (!path.EndsWith("/move_volume", StringComparison.Ordinal))
                return WriteFault.None;
            if (interrupted)
            {
                SpinWait.SpinUntil(() => id is not null, TimeSpan.FromSeconds(10));
                _Client.PostAsJsonAsync($"/api/jobs/{id}/cancel", new { }, ApiFactory.Json).GetAwaiter().GetResult().EnsureSuccessStatusCode();
            }

            return WriteFault.AnswerLost;
        });

        id = (await MoveAsync()).Id;
        var job = await _Client.WaitJobAsync(id, 90);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            if (interrupted)
            {
                Assert.That(Said(job), Does.Contain($"{_Name} reste arrêté : démarrez-le. Proxmox travaille encore dessus"));
                Assert.That(writes, Has.None.EndsWith("/status/start"));
            }
            else
            {
                Assert.That(_Ct.Status, Is.EqualTo("running"), Said(job));
                Assert.That(volumeAtStart, Does.StartWith(Target + ":"), "démarré après la copie");
            }
        });
    }

    [Test]
    public async Task MoveVolume_WhenTheContainerCannotBeStartedAgain_ShouldSayItIsStillStopped()
    {
        OnWrites((path, _) => path.EndsWith("/status/start", StringComparison.Ordinal) ? WriteFault.Refused : WriteFault.None);

        var job = await _Client.WaitJobAsync((await MoveAsync()).Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain($"{_Name} reste arrêté : démarrez-le."));
        });
    }

    /// <summary>The answer or the end of the start is lost: it runs, "still stopped" is never said.</summary>
    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public async Task Start_WhenItsAnswerOrItsEndIsLost_ShouldNotSayTheContainerIsStopped(bool conversion, bool answer)
    {
        if (conversion)
            OnWrites((path, _) => path.EndsWith("/lxc", StringComparison.Ordinal) ? WriteFault.Refused : WriteFault.None);
        if (answer)
            _Factory.Network.LoseAnswer($"/lxc/{_Ct.VmId}/status/start");
        else
        {
            (await _Client.PutAsJsonAsync($"/api/settings/{TasksSettings.TrackerMaxFailures.Key}", new SettingUpdateRequest { Value = "10" })).EnsureSuccessStatusCode();
            foreach (var follow in new[] { "%3Avzstart%3A", ":vzstart:" })
                _Factory.Network.Tamper(follow, "not json");
        }

        var job = conversion ? await ConvertAsync() : await _Client.WaitJobAsync((await MoveAsync()).Id, 90);

        Assert.Multiple(() =>
        {
            Assert.That(_Ct.Status, Is.EqualTo("running"), Said(job));
            Assert.That(Said(job), Does.Not.Contain("reste arrêté"));
            Assert.That(job.Steps[^1].State, Is.EqualTo(answer ? JobState.Ok : JobState.Error), Said(job));
        });
    }

    /// <summary>Its number taken during the move: nothing is started. Only the proof missing: it runs again.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task MoveVolume_WhenTheNumberIsTakenOrNotProven_ShouldOnlyStartWhatMayBeTheContainer(bool taken)
    {
        var writes = OnWrites((path, first) => SlowStop(path, first, () =>
        {
            if (taken)
                _Ct.Config["hostname"] = "new-db";
            else
                History("not json");
        }));

        var job = await _Client.WaitJobAsync((await MoveAsync()).Id, 60);

        Assert.Multiple(async () =>
        {
            Assert.That(_Ct.Status, Is.EqualTo(taken ? "stopped" : "running"), Said(job));
            Assert.That(job.Steps[^1].State, Is.EqualTo(taken ? JobState.Error : JobState.Ok), Said(job));
            Assert.That(Said(job), taken ? Does.Contain("« new-db », a pris son numéro") : Does.Not.Contain("a pris son numéro"));
            Assert.That(writes.Any(w => w.EndsWith("/status/start", StringComparison.Ordinal)), Is.EqualTo(!taken));
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>The list of the cluster is late and still shows it running: its own status decides, it is started again.</summary>
    [Test]
    public async Task MoveVolume_WhenTheClusterListIsLate_ShouldStillStartTheContainerAgain()
    {
        string? late = null;
        using (var pve = _Factory.CreateFakePveClient())
            late = await pve.GetStringAsync("api2/json/cluster/resources?type=vm");
        _Factory.Network.Tamper("/cluster/resources", uri => uri.Query.Contains("type=vm", StringComparison.Ordinal) ? late : null);

        var job = await _Client.WaitJobAsync((await MoveAsync()).Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(_Ct.Status, Is.EqualTo("running"), Said(job));
        });
    }

    /// <summary>Renamed during the move, same network card: the same container, started again.</summary>
    [Test]
    public async Task MoveVolume_WhenTheContainerIsRenamedMeanwhile_ShouldStillStartItAgain()
    {
        _Ct.Config["net0"] = "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:0A:0B:0C,ip=dhcp,type=veth";
        OnWrites((path, first) => SlowStop(path, first, () => _Ct.Config["hostname"] = "renamed"));

        var job = await _Client.WaitJobAsync((await MoveAsync()).Id, 60);

        Assert.That((job.State, _Ct.Status), Is.EqualTo((JobState.Ok, "running")), Said(job));
    }

    /// <summary>A stop that failed leaves it running: nothing is moved nor started.</summary>
    [Test]
    public async Task MoveVolume_WhenTheStopIsRefused_ShouldStartNothing()
    {
        var writes = OnWrites((path, _) => path.EndsWith("/status/shutdown", StringComparison.Ordinal) || path.EndsWith("/status/stop", StringComparison.Ordinal)
            ? WriteFault.Refused : WriteFault.None);

        var job = await _Client.WaitJobAsync((await MoveAsync()).Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(_Ct.Status, Is.EqualTo("running"));
            Assert.That(writes, Has.None.EndsWith("/move_volume").And.None.EndsWith("/status/start"));
            Assert.That(Said(job), Does.Not.Contain("reste arrêté"));
        });
    }

    private const string Target = "local-lvm";

    private async Task<JobDto> MoveAsync() => await PostAsync<JobDto>($"{Guest}/disks/move-many",
        new MoveDisksRequest { Moves = [new DiskMoveItem { Disk = "rootfs", TargetStorage = Target }], StopAndRestart = true });

    private static async Task SeenAsync(System.Collections.Concurrent.ConcurrentQueue<string> writes, string end)
    {
        for (var i = 0; i < 200 && !writes.Any(w => w.EndsWith(end, StringComparison.Ordinal)); i++)
            await Task.Delay(50);
        Assert.That(writes, Has.Some.EndsWith(end));
    }

    private async Task<JobDto> ConvertAsync() => await _Client.WaitJobAsync((await PostAsync<OperationResult>($"{Guest}/container/convert",
        new ConvertContainerRequest { ConfirmName = _Name, BackupStorage = "nfs-backup", StopFirst = true })).Job!.Id, 60);

    /// <summary>The first stop takes three minutes; <paramref name="meanwhile" />: what happens during it.</summary>
    private WriteFault SlowStop(string path, bool first, Action? meanwhile = null)
    {
        if (first && path.EndsWith("/status/shutdown", StringComparison.Ordinal))
        {
            _Clock.Advance(TimeSpan.FromMinutes(3));
            meanwhile?.Invoke();
        }

        return WriteFault.None;
    }

    /// <summary>What a write does (path, first time it is seen); returns the writes received.</summary>
    private System.Collections.Concurrent.ConcurrentQueue<string> OnWrites(Func<string, bool, WriteFault> on)
    {
        var writes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            var first = !writes.Contains(path);
            writes.Enqueue(path);
            return on(path, first);
        };
        return writes;
    }

    /// <summary>Full history of the number, as the identity gate asks for it.</summary>
    private void History(string body) =>
        _Factory.Network.Tamper("/tasks", uri => uri.Query.Contains($"vmid={_Ct.VmId}&since=", StringComparison.Ordinal) ? body : null);

    private static string Said(JobDto job) => string.Join(" | ", job.Steps.Select(s => s.Message).Where(m => m is not null));

    private Task<IReadOnlyList<GuestStopRecord>> PendingStopsAsync() => _Api.Services.GetRequiredService<IGuestStopStore>().PendingAsync(CancellationToken.None);

    private async Task<T> PostAsync<T>(string url, object body)
    {
        using var response = await _Client.PostAsJsonAsync(url, body, ApiFactory.Json);
        var text = await response.Content.ReadAsStringAsync();
        var read = JsonSerializer.Deserialize<ApiResponse<T>>(text, ApiFactory.Json);
        Assert.That(read?.Success, Is.True, $"{url} {(int)response.StatusCode} {text}");
        return read!.Data!;
    }
}
