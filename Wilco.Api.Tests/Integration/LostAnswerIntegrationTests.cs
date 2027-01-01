using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Reflection;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Clean shutdown sent through a remote connector whose answer is lost: the VM is shutting down. It keeps its delay, no forced stop leaves
///     (power cut for the databases inside).
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Fabrique et client libérés par TearDown, un jeu par test.")]
public sealed class LostAnswerIntegrationTests
{
    private readonly ConcurrentQueue<(int VmId, PowerAction Action)> _Sent = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IGuestOperationsService>(sp =>
        {
            var proxy = DispatchProxy.Create<IGuestOperationsService, LostShutdownProxy>();
            ((LostShutdownProxy)(object)proxy).Inner = ActivatorUtilities.CreateInstance<GuestOperationsService>(sp);
            ((LostShutdownProxy)(object)proxy).Sent = _Sent;
            return proxy;
        })));
        _Client = _Api.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).IsSuccessStatusCode, Is.True);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Delete_WhenTheAnswerOfTheCleanShutdownIsLost_ShouldWaitForTheStopWithoutForcingIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vmId = _Factory.FakePveState.RunningGuests()[0];
        var name = (await _Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}")).Guests.Single(g => g.VmId == vmId).Name;

        var response = await _Client.PostAsJsonAsync("/api/guests/delete",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId }], Confirm = name, StopFirst = true }, ApiFactory.Json);
        var job = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(job.Success, Is.True, job.Error?.Message);
        var done = await _Client.WaitJobAsync(job.Data!.Id, 180 * ApiFactory.SlowMachineFactor, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(_Sent, Is.EqualTo(new[] { (vmId, PowerAction.Shutdown) }), "un arrêt propre, aucun arrêt forcé");
        });
    }

    [Test]
    public async Task ClusterShutdown_WhenTheAnswersOfTheCleanShutdownsAreLost_ShouldWaitForTheStopsWithoutForcingThem()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-power/shutdown", new { }, ApiFactory.Json);
        var job = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(job.Success, Is.True, job.Error?.Message);
        var done = await _Client.WaitJobAsync(job.Data!.Id, 180 * ApiFactory.SlowMachineFactor, j => j.IsFinished || j.State == JobState.Waiting);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Where(s => s.State != JobState.Ok).Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(_Sent.Select(s => s.Action), Is.Not.Empty.And.All.EqualTo(PowerAction.Shutdown), "aucun arrêt forcé");
            Assert.That(_Factory.FakePveState.GuestsStoppedWithTheirNode(), Is.Empty, "VM vues arrêtées avant d'éteindre leur nœud");
        });
    }

    /// <summary>Real service, except that the answer of a clean shutdown is lost after Proxmox received it.</summary>
    public class LostShutdownProxy : DispatchProxy
    {
        internal IGuestOperationsService Inner { get; set; } = null!;
        internal ConcurrentQueue<(int VmId, PowerAction Action)> Sent { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            try
            {
                if (targetMethod!.Name != nameof(IGuestOperationsService.PowerAsync))
                    return targetMethod.Invoke(Inner, args);
                var action = (PowerAction)args![2]!;
                Sent.Enqueue(((int)args[1]!, action));
                var sent = (Task<OperationResult>)targetMethod.Invoke(Inner, args)!;
                return action == PowerAction.Shutdown ? LoseAsync(sent) : sent;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }

        private static async Task<OperationResult> LoseAsync(Task<OperationResult> sent)
        {
            await sent;
            throw new UnknownOutcomeException("issue inconnue");
        }
    }
}
