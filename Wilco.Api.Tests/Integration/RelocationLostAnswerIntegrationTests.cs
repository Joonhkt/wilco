using System.Collections.Concurrent;
using System.Reflection;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Wilco.Api.Tests.Integration.RelocationIntegrationTests;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Move through a PBS that shut the original down, then fails: the original is started again when no copy is there, never when it is not known.
///     The backup whose answer is lost is found among the tasks and followed.
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Fabrique et client libérés par TearDown, un jeu par test.")]
public sealed class RelocationLostAnswerIntegrationTests
{
    private readonly ConcurrentDictionary<string, Fate> _Fates = new();
    private readonly ConcurrentQueue<string> _Sent = new();
    private Func<Task> _Meanwhile = () => Task.CompletedTask;
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    public enum Fate
    {
        /// <summary>Proxmox never received it.</summary>
        Refused,

        /// <summary>Proxmox received it, its answer is lost.</summary>
        Lost
    }

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = [RelocationRulesPrivilege] });
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IGuestOperationsService>(sp =>
        {
            var proxy = DispatchProxy.Create<IGuestOperationsService, FateProxy>();
            var fates = (FateProxy)(object)proxy;
            (fates.Inner, fates.Fates, fates.Sent, fates.Meanwhile) =
                (ActivatorUtilities.CreateInstance<GuestOperationsService>(sp), _Fates, _Sent, () => _Meanwhile());
            return proxy;
        })));
        _Client = _Api.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        await PrepareAsync(_Factory);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [TestCase(nameof(IGuestOperationsService.BackupAsync))]
    [TestCase(nameof(IGuestOperationsService.RelocationRestoreAsync))]
    public async Task Relocate_WhenAnOrderIsRefusedAfterTheShutdown_ShouldStartTheOriginalAgain(string order)
    {
        _Fates[order] = Fate.Refused;

        var (job, reason, paris) = await RelocateAsync();

        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That((await GuestAsync(_Factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("running"));
        Assert.That(reason, Does.Contain($"db-01 tourne toujours à {paris}"));
    }

    [Test]
    public async Task Relocate_WhenTheNumberWasGivenToAnotherVmMeanwhile_ShouldNotStartIt()
    {
        _Fates[nameof(IGuestOperationsService.BackupAsync)] = Fate.Refused;
        _Meanwhile = async () =>
        {
            using var pve = _Factory.CreateFakePveClient();
            var old = await GuestAsync(pve, VmId);
            (await pve.DeleteAsync($"api2/json/nodes/{old.Node}/qemu/{VmId}")).EnsureSuccessStatusCode();
            await Assert.ThatAsync(() => ThereAsync(pve), Is.False.After(20).Seconds.PollEvery(100).MilliSeconds, "deleted");
            (await pve.PostAsync($"api2/json/nodes/{old.Node}/qemu", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["vmid"] = $"{VmId}", ["name"] = "db-01", ["memory"] = "1024"
            }))).EnsureSuccessStatusCode();
            await Assert.ThatAsync(() => ThereAsync(pve), Is.True.After(20).Seconds.PollEvery(100).MilliSeconds, "created");
        };

        var (job, reason, paris) = await RelocateAsync();

        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That((await GuestAsync(_Factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("stopped"));
        Assert.That(reason, Does.Contain($"db-01 n'a pas été redémarrée à {paris}"));
    }

    [Test]
    public async Task Relocate_WhenTheOriginalCannotBeReadAnyMore_ShouldLeaveItStoppedAndSayIt()
    {
        _Fates[nameof(IGuestOperationsService.BackupAsync)] = Fate.Refused;
        _Meanwhile = () =>
        {
            _Factory.Network.Tamper($"/qemu/{VmId}/config", "not json");
            return Task.CompletedTask;
        };

        var (job, reason, paris) = await RelocateAsync();

        _Factory.Network.Untamper($"/qemu/{VmId}/config");
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That((await GuestAsync(_Factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("stopped"));
        Assert.That(reason, Does.Contain($"db-01 n'a pas été redémarrée à {paris}"));
    }

    [Test]
    public async Task Relocate_WhenTheAnswerOfTheRestoreIsLost_ShouldLeaveTheOriginalStoppedAndSayIt()
    {
        _Fates[nameof(IGuestOperationsService.RelocationRestoreAsync)] = Fate.Lost;

        var (job, reason, paris) = await RelocateAsync();

        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That((await GuestAsync(_Factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("stopped"));
        Assert.That(reason, Does.Contain("db-01").And.Contain(paris).And.Not.Contain("rien n'est perdu"));
    }

    [Test]
    public async Task Relocate_WhenTheAnswerOfTheBackupIsLost_ShouldFollowTheBackupThatWasSent()
    {
        _Fates[nameof(IGuestOperationsService.BackupAsync)] = Fate.Lost;

        var (job, _, _) = await RelocateAsync();

        Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
        Assert.That(_Sent.Count(s => s == nameof(IGuestOperationsService.BackupAsync)), Is.EqualTo(1));
        Assert.That((await GuestAsync(_Factory.CreateFakePve2Client(), VmId)).Status, Is.EqualTo("running"));
        Assert.That((await GuestAsync(_Factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("stopped"));
    }

    private async Task<(JobDto Job, string? Reason, string Paris)> RelocateAsync()
    {
        var (paris, lyon) = await DatacentersAsync(_Client);
        var request = new RelocateRequest
        {
            Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }], DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        };
        var job = await WaitForJobAsync(_Client, (await _Client.PostDataAsync<JobDto>("/api/relocations", request)).Id);
        var row = (await _Client.GetDataAsync<IReadOnlyList<RelocationDto>>($"/api/relocations/job/{job.Id}")).Single();
        return (job, row.Reason, paris.Name);
    }

    private static async Task<bool> ThereAsync(HttpClient pve) =>
        (await pve.GetStringAsync("api2/json/cluster/resources?type=vm")).Contains($"\"vmid\":{VmId}", StringComparison.Ordinal);

    private static string Steps(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}"));

    /// <summary>Real service, except for the orders that have a fate here.</summary>
    public class FateProxy : DispatchProxy
    {
        internal IGuestOperationsService Inner { get; set; } = null!;
        internal ConcurrentDictionary<string, Fate> Fates { get; set; } = null!;
        internal ConcurrentQueue<string> Sent { get; set; } = null!;

        /// <summary>What happens at Proxmox before the refusal.</summary>
        internal Func<Task> Meanwhile { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            try
            {
                Sent.Enqueue(targetMethod!.Name);
                if (!Fates.TryGetValue(targetMethod.Name, out var fate))
                    return targetMethod.Invoke(Inner, args);
                return fate == Fate.Refused
                    ? RefuseAsync()
                    : LoseAsync((Task<OperationResult>)targetMethod.Invoke(Inner, args)!);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }

        private async Task<OperationResult> RefuseAsync()
        {
            await Meanwhile();
            throw ApiException.InvalidState("storage full");
        }

        private static async Task<OperationResult> LoseAsync(Task<OperationResult> sent)
        {
            await sent;
            throw new UnknownOutcomeException("issue inconnue");
        }
    }
}
