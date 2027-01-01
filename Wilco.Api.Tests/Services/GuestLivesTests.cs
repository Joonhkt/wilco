using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     A new VM that reuses the number of a deleted VM inherited its system ("Debian 12" on an AlmaLinux),
///     its firewall profiles, its maxima and its curves. A VM is (datacenter, number, life); what was kept before the end of the previous
///     life is forgotten.
/// </summary>
[TestFixture]
public sealed class GuestLivesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 13, 0, 30, 0, TimeSpan.Zero);

    [Test]
    public void IsOldVmRead_WhenTheReadStartedBeforeTheEnd_ShouldBeTheOldVm()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestOperationsService.IsOldVmRead(_Now.AddMinutes(-5), _Now), Is.True, "adresses de la VM d'avant");
            Assert.That(GuestOperationsService.IsOldVmRead(_Now.AddSeconds(1), _Now), Is.False, "lecture de la VM neuve");
            Assert.That(GuestOperationsService.IsOldVmRead(null, _Now), Is.False, "rien de gardé");
        });
    }

    [Test]
    public void Ended_WhenANumberLeftTheInventoryOrChangedType_ShouldEndItsLife()
    {
        var before = new Dictionary<int, GuestType> { [108] = GuestType.Qemu, [141055] = GuestType.Lxc, [200] = GuestType.Qemu };
        var after = new Dictionary<int, GuestType> { [141055] = GuestType.Qemu, [200] = GuestType.Qemu, [300] = GuestType.Lxc };

        Assert.Multiple(() =>
        {
            Assert.That(GuestLifeRules.Ended(before, after), Is.EqualTo(new[] { 108, 141055 }), "108 supprimée, 141055 conteneur devenu VM ; 300 naît");
            Assert.That(GuestLifeRules.Ended(null, after), Is.Empty, "première lecture : rien ne finit");
            Assert.That(GuestLifeRules.Ended(after, after), Is.Empty);
        });
    }

    [Test]
    public void EndOfPreviousLife_WhenATaskDestroysOrCreatesANumber_ShouldDateTheEndOfTheOldVm()
    {
        var start = _Now.AddMinutes(-2);
        var end = _Now.AddMinutes(-1);

        Assert.Multiple(() =>
        {
            Assert.That(GuestLifeRules.EndOfPreviousLife("qmdestroy", "OK", start, end), Is.EqualTo(end), "suppression : sa fin");
            Assert.That(GuestLifeRules.EndOfPreviousLife("vzdestroy", "WARNINGS: 1", start, null), Is.EqualTo(start));
            Assert.That(GuestLifeRules.EndOfPreviousLife("qmcreate", "OK", start, end), Is.EqualTo(start), "création : son début");
            Assert.That(GuestLifeRules.EndOfPreviousLife("vzcreate", "OK", start, end), Is.EqualTo(start));
            Assert.That(GuestLifeRules.EndOfPreviousLife("qmcreate", "VM 108 already exists", start, end), Is.Null, "création refusée");
            Assert.That(GuestLifeRules.EndOfPreviousLife("qmrestore", "OK", start, end), Is.Null, "restauration sur place : même VM");
            Assert.That(GuestLifeRules.EndOfPreviousLife("qmdestroy", null, start, null), Is.Null, "en cours");
        });
    }

    [Test]
    public void FromEarlierLife_WhenRecordedBeforeTheCurrentVmWasBorn_ShouldBeTheOldVms()
    {
        var born = _Now;
        var margin = TimeSpan.FromSeconds(60);

        Assert.Multiple(() =>
        {
            Assert.That(GuestLifeRules.FromEarlierLife(born.AddHours(-18), born, margin), Is.True, "profil posé sur l'ancienne 108");
            Assert.That(GuestLifeRules.FromEarlierLife(born.AddSeconds(-30), born, margin), Is.False, "dans la marge (horloges)");
            Assert.That(GuestLifeRules.FromEarlierLife(born.AddMinutes(5), born, margin), Is.False, "posé sur la VM neuve");
            Assert.That(GuestLifeRules.FromEarlierLife(born.AddDays(-30), null, margin), Is.False, "naissance inconnue : rien ne le prouve");
        });
    }

    [Test]
    public void SinceCreation_WhenEmptySlotsWereRemovedBetweenTheOldAndTheNewVm_ShouldDropTheOldPoint()
    {
        // Old 108: last point at 05:32; new one born at 23:15, points every minute from 23:16 (empty slots removed between the two).
        var old = new DateTimeOffset(2026, 11, 12, 5, 32, 0, TimeSpan.Zero);
        var born = new DateTimeOffset(2026, 11, 12, 23, 15, 30, TimeSpan.Zero);
        var points = new List<DateTimeOffset> { old.AddMinutes(-1), old };
        points.AddRange(Enumerable.Range(0, 5).Select(i => born.AddSeconds(30).AddMinutes(i)));

        var kept = GuestCreationRules.SinceCreation(points, p => p, born);

        Assert.That(kept, Is.EqualTo(points.Skip(2)), "05:32 n'est pas rattaché à 23:16 par une droite de 18 h");
    }

    [Test]
    public void SinceCreation_WhenTheMinuteOfTheChangeoverStillHoldsTheOldVm_ShouldDropIt()
    {
        // VM B (597 MB) deleted at 01:56, CT born at 01:56:40; the 01:56 point (average 01:56 → 01:57) still mixes in B.
        var born = new DateTimeOffset(2026, 11, 13, 1, 56, 40, TimeSpan.Zero);
        var points = Enumerable.Range(0, 6).Select(i => new DateTimeOffset(2026, 11, 13, 1, 54, 0, TimeSpan.Zero).AddMinutes(i)).ToList();

        var kept = GuestCreationRules.SinceCreation(points, p => p, born);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.EqualTo(points.Skip(3)), "01:54, 01:55 et la minute à cheval (01:56) sont à B ; 01:57 et après au CT");
            Assert.That(GuestCreationRules.SinceCreation(points, p => p, born.AddMinutes(10)), Is.Empty, "né après le dernier point : rien de B");
            Assert.That(GuestCreationRules.SinceCreation(points, p => p, points[2]), Is.EqualTo(points.Skip(2)), "né pile au début d'un point : gardé");
        });
    }

    [Test]
    public void Gaps_WhenTwoPointsAreFartherThanThreeSteps_ShouldCutTheLine()
    {
        double?[] values = [0.1, 0.2, 0.83, 0.3, 0.4, 0.5];
        double[] xs = [0, 1, 2, 30, 31, 32];

        var gaps = LoadChart.Gaps(values, xs);
        var line = LoadChart.Line(values, 1, 300, 100, xs);

        Assert.Multiple(() =>
        {
            Assert.That(gaps, Is.EqualTo(new[] { false, false, false, true, false, false }));
            Assert.That(line.Count(c => c == 'M'), Is.EqualTo(2), "deux traits, pas de droite au-dessus du trou");
            Assert.That(LoadChart.Gaps(values, null), Is.All.False, "points répartis également : aucune coupure");
            Assert.That(LoadChart.Gaps([0.1, null, null, 0.2, 0.3], [0, 1, 2, 3, 4]), Is.All.False, "créneaux vides d'un pas : coupés par le vide seul");
        });
    }

    [Test]
    public void Gaps_WhenTheSettingChangesTheStepsOfAGap_ShouldFollowIt()
    {
        double?[] values = [0.1, 0.2, 0.3, 0.4, 0.5];
        double[] xs = [0, 1, 2, 5, 6];

        Assert.Multiple(() =>
        {
            Assert.That(LoadChart.DefaultGapSteps, Is.EqualTo(3), "réglage « Courbes : trou qui coupe le trait », 3 pas par défaut");
            Assert.That(InterfaceSettings.ChartGapSteps.Public, Is.True, "lu par les courbes de l'interface");
            Assert.That(LoadChart.Gaps(values, xs), Is.All.False, "trou de 3 pas : pas au-delà du défaut");
            Assert.That(LoadChart.Gaps(values, xs, 2), Is.EqualTo(new[] { false, false, false, true, false }), "réglé à 2 : coupé");
            Assert.That(LoadChart.Line(values, 1, 300, 100, xs, 2).Count(c => c == 'M'), Is.EqualTo(2), "réglé à 2 : deux traits");
            Assert.That(LoadChart.Area(values, 1, 300, 100, xs, 2).Count(c => c == 'Z'), Is.EqualTo(2), "aire refermée à la coupure");
            Assert.That(LoadChart.Gaps(values, xs, 0), Is.EqualTo(LoadChart.Gaps(values, xs, 1)), "valeur hors bornes : au moins un pas");
        });
    }

    [Test]
    public void Identity_WhenAContainerIsReplacedByAVmUnderTheSameNumber_ShouldNotBeTheSameVm()
    {
        var container = OsLabelRules.Identity(null, GuestType.Lxc);
        var vm = OsLabelRules.Identity("4C4C4544-0001", GuestType.Qemu);

        Assert.Multiple(() =>
        {
            Assert.That(OsLabelRules.SameVm(container, vm), Is.False, "conteneur Debian supprimé, VM AlmaLinux neuve");
            Assert.That(OsLabelRules.SameVm(vm, OsLabelRules.Identity(null, GuestType.Lxc)), Is.False, "et l'inverse");
            Assert.That(OsLabelRules.SameVm(container, OsLabelRules.Identity(null, GuestType.Lxc)), Is.True);
            Assert.That(OsLabelRules.SameVm(vm, OsLabelRules.Identity(null, GuestType.Qemu)), Is.True, "identifiant pas encore lu : rien ne prouve");
        });
    }

    [Test]
    public void SoftwareStore_WhenTheNumberChangedTypeOrTheVmEnded_ShouldNotKeepTheOldRead()
    {
        var store = new GuestSoftwareStore();
        store.Record(Read(141055, GuestType.Lxc, "Debian GNU/Linux 12 (bookworm)", _Now.AddHours(-2)));
        store.Record(new GuestSoftwareRecord("dc", 141055, "vm3", null, null, [], new HashSet<int>(), _Now, "Agent absent.", Type: GuestType.Qemu));
        var replaced = store.Get("dc", 141055);
        store.Record(Read(200, GuestType.Qemu, "Debian", _Now.AddHours(-2)));
        store.Record(Read(201, GuestType.Qemu, "Debian", _Now.AddHours(-2)));
        store.ForgetGuestsAsync("dc", [200], _Now.AddHours(-1), CancellationToken.None).GetAwaiter().GetResult();
        store.ForgetGuestsAsync("dc", [201], _Now.AddHours(-3), CancellationToken.None).GetAwaiter().GetResult();

        Assert.Multiple(() =>
        {
            Assert.That(replaced!.Read, Is.Null, "l'échec de la VM neuve ne garde pas la lecture du conteneur d'avant");
            Assert.That(store.Get("dc", 200), Is.Null, "lue avant la fin : oubliée");
            Assert.That(store.Get("dc", 201), Is.Not.Null, "lue après : gardée");
        });
    }

    [Test]
    public async Task GuestLives_WhenTheInventoryAndTheTasksSeeAVmEnd_ShouldForgetItsStateOnce()
    {
        var keeper = new RecordingKeeper();
        var services = new ServiceCollection().AddSingleton<IGuestStateKeeper>(keeper).BuildServiceProvider();
        var clock = new FixedTime(_Now);
        var lives = new GuestLives(services, clock, NullLogger<GuestLives>.Instance);

        await lives.ObserveAsync("dc", [Guest(108, GuestType.Qemu), Guest(141055, GuestType.Lxc)], _Free);
        await lives.ObserveAsync("dc", [Guest(108, GuestType.Qemu), Guest(141055, GuestType.Lxc)], _Free);
        await lives.ObserveAsync("dc", [Guest(141055, GuestType.Qemu)], _Free);
        await lives.ObserveAsync("other", [], _Free);
        PveTaskListItem[] tasks =
        [
            new() { Upid = "UPID:a", Id = "300", Type = "qmdestroy", Status = "OK", StartTime = _Now.AddMinutes(-3).ToUnixTimeSeconds(), EndTime = _Now.AddMinutes(-2).ToUnixTimeSeconds() },
            new() { Upid = "UPID:b", Id = "301", Type = "qmstart", Status = "OK", StartTime = _Now.ToUnixTimeSeconds() }
        ];
        await lives.TasksSeenAsync("dc", tasks);
        await lives.TasksSeenAsync("dc", tasks);
        await lives.EndedAsync("dc", 400);

        Assert.Multiple(() =>
        {
            Assert.That(keeper.Retained, Is.EqualTo(new[] { "dc:108,141055" }), "première lecture : restes des n° absents ; datacenter vide : rien");
            Assert.That(keeper.Forgotten, Is.EqualTo(new[]
            {
                $"dc:108,141055<{_Now:HH:mm}", $"dc:300<{_Now.AddMinutes(-2):HH:mm}", $"dc:400<{_Now:HH:mm}"
            }), "108 supprimée, 141055 d'un autre type, 300 supprimée hors de wilco (une fois), 400 née par wilco");
        });
    }

    // The token of the datacenter lost its rights: Proxmox answers with an empty or shorter list, without an error.
    [TestCase(0)]
    [TestCase(1)]
    public async Task GuestLives_WhenTheTokenNoLongerSeesTheVms_ShouldForgetNothing(int stillSeen)
    {
        var keeper = new RecordingKeeper();
        var lives = Lives(keeper, new ManualTimeProvider(_Now));
        GuestSummary[] all = [Guest(108, GuestType.Qemu), Guest(200, GuestType.Qemu), Guest(300, GuestType.Lxc)];
        var asked = new List<int>();
        Func<int, CancellationToken, Task<bool>> taken = (vmId, _) =>
        {
            asked.Add(vmId);
            return Task.FromResult(false);
        };

        await lives.ObserveAsync("dc", all, taken);
        for (var read = 0; read < 5; read++)
            await lives.ObserveAsync("dc", all[..stillSeen], taken);
        await lives.ObserveAsync("dc", all, taken);

        Assert.Multiple(() =>
        {
            Assert.That(keeper.Forgotten, Is.Empty, "toujours dans le cluster : rien n'est fini");
            Assert.That(asked, Is.EqualTo(all[stillSeen..].Select(g => g.VmId)), "demandé une fois, pas à chaque lecture");
        });
    }

    [Test]
    public async Task GuestLives_WhenAHiddenVmIsDeletedLater_ShouldForgetItOnceItsNumberIsFree()
    {
        var keeper = new RecordingKeeper();
        var clock = new ManualTimeProvider(_Now);
        var lives = Lives(keeper, clock);
        var answers = new Queue<bool?>([null, false, true]);
        Func<int, CancellationToken, Task<bool>> isFree = (_, _) => answers.Dequeue() is { } free ? Task.FromResult(free) : throw new HttpRequestException("injoignable");
        var seen = new List<int>();

        await lives.ObserveAsync("dc", [Guest(108, GuestType.Qemu), Guest(200, GuestType.Qemu)], isFree);
        foreach (var wait in new[] { 0, 1, 10 })
        {
            clock.Advance(TimeSpan.FromMinutes(wait));
            await lives.ObserveAsync("dc", [Guest(200, GuestType.Qemu)], isFree);
            seen.Add(keeper.Forgotten.Count);
        }

        Assert.Multiple(() =>
        {
            Assert.That(seen, Is.EqualTo(new[] { 0, 0, 1 }), "sans réponse, puis encore prise, puis libre");
            Assert.That(keeper.Forgotten, Is.EqualTo(new[] { $"dc:108<{_Now.AddMinutes(11):HH:mm}" }));
        });
    }

    [Test]
    public async Task GuestLives_WhenTheFirstReadAfterAStartupMissesVms_ShouldOnlyForgetTheFreeNumbers()
    {
        var keeper = new RecordingKeeper { Kept = [108, 200, 300] };
        var lives = Lives(keeper, new ManualTimeProvider(_Now));

        await lives.ObserveAsync("dc", [], _Free);
        await lives.ObserveAsync("dc", [Guest(108, GuestType.Qemu)], (vmId, _) => Task.FromResult(vmId == 300));

        Assert.That(keeper.Retained, Is.EqualTo(new[] { "dc:108,200" }), "200 cachée au jeton : gardée ; 300 supprimée pendant l'arrêt : oubliée");
    }

    // Security: the rights given on a VM would go to the next one of its number.
    [Test]
    public async Task GuestLives_WhenAKeeperFails_ShouldPassTheEndOnAgain()
    {
        var keeper = new RecordingKeeper { Failures = 1 };
        var clock = new ManualTimeProvider(_Now);
        var lives = Lives(keeper, clock);

        await lives.ObserveAsync("dc", [Guest(108, GuestType.Qemu)], _Free);
        await lives.ObserveAsync("dc", [Guest(108, GuestType.Qemu)], _Free);
        keeper.Failures = 1;
        await lives.EndedAsync("dc", 108);
        clock.Advance(TimeSpan.FromMinutes(5));
        await lives.TasksSeenAsync("dc", []);
        await lives.TasksSeenAsync("dc", []);

        Assert.Multiple(() =>
        {
            Assert.That(keeper.Retained, Is.EqualTo(new[] { "dc:108" }), "first read failed: done at the next one");
            Assert.That(keeper.Forgotten, Is.EqualTo(new[] { $"dc:108<{_Now:HH:mm}" }), "once, with the date of the end");
        });
    }

    private static readonly Func<int, CancellationToken, Task<bool>> _Free = (_, _) => Task.FromResult(true);

    private static GuestLives Lives(IGuestStateKeeper keeper, TimeProvider clock) =>
        new(new ServiceCollection().AddSingleton(keeper).BuildServiceProvider(), clock, NullLogger<GuestLives>.Instance);

    private static GuestSummary Guest(int vmId, GuestType type) => new() { DatacenterId = "dc", DatacenterName = "dc", VmId = vmId, Type = type, Name = $"vm{vmId}", Node = "pve1" };

    private static GuestSoftwareRecord Read(int vmId, GuestType type, string os, DateTimeOffset at) =>
        new("dc", vmId, $"vm{vmId}", os, GuestSoftwareRead.Empty, [], new HashSet<int>(), at, null, Type: type);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingKeeper : IGuestStateKeeper
    {
        public List<string> Forgotten { get; } = [];
        public List<string> Retained { get; } = [];
        public IReadOnlyCollection<int> Kept { get; init; } = [];

        /// <summary>Next calls that fail.</summary>
        public int Failures { get; set; }

        public Task<IReadOnlyCollection<int>> KeptGuestsAsync(string datacenterId, CancellationToken ct) => Task.FromResult(Kept);

        public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
        {
            FailIfAsked();
            Forgotten.Add($"{datacenterId}:{string.Join(',', vmIds)}<{before:HH:mm}");
            return Task.CompletedTask;
        }

        public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
        {
            FailIfAsked();
            Retained.Add($"{datacenterId}:{string.Join(',', alive.Order())}");
            return Task.CompletedTask;
        }

        private void FailIfAsked()
        {
            if (Failures-- > 0)
                throw new InvalidOperationException("database");
        }
    }
}
