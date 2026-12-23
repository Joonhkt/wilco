using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Return of a node rebooted by maintenance, end to end against the fake Proxmox and the fake Redfish: three waits
///     after "Wait for shutdown", iDRAC screen in the output of the waits, "not available" for another card.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class NodeReturnIntegrationTests
{
    private const string Password = "mot-de-passe-idrac";

    private static readonly byte[] _PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;

    private FakeRedfishState Bmcs => _Services.Services.GetRequiredService<FakeRedfishState>();

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, Redfish = new FakeRedfishOptions { User = "root", Password = Password, TaskDuration = TimeSpan.FromMilliseconds(200) }
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string>
            {
                [MaterielSettings.ReadAttempts.Key] = "1", [MaterielSettings.CallSeconds.Key] = "5", [MaintenanceSettings.PollSeconds.Key] = "1",
                [MaintenanceSettings.ReturnProbeSeconds.Key] = "1", [MaintenanceSettings.ReturnProbeTimeoutSeconds.Key] = "1"
            }
        };
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Reboot_WhenTheNodeHasAnIdrac_ShouldWaitInThreeStepsAndShowItsScreenAboveTheOutput()
    {
        const string node = "pve-node-03";
        await SaveCardAsync(node, ManagementCardKind.Idrac);

        var job = await RunRebootAsync(node);
        var steps = RebootSteps(job, node);
        var ping = steps.Single(s => s.Label == F(Messages.Maintenance_Step_Ping, node));
        var output = await OutputAsync(job.Id, ping.Index);
        using var screen = await _Client.GetAsync($"/api/jobs/{job.Id}/steps/{ping.Index}/screen");
        var image = await screen.Content.ReadAsByteArrayAsync();
        using var none = await _Client.GetAsync($"/api/jobs/{job.Id}/steps/0/screen");
        var audit = await AuditAsync(AuditActions.NodeScreen);
        var bmc = Bmcs.Get(node);
        List<string> actions;
        lock (bmc.Lock)
            actions = [.. bmc.Actions];

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Error), Failures(job));
            Assert.That(steps.Select(s => s.Label).TakeLast(4), Is.EqualTo(new[]
            {
                F(Messages.Maintenance_Step_WaitDown, node), F(Messages.Maintenance_Step_Ping, node), F(Messages.Maintenance_Step_Ssh, node),
                F(Messages.Maintenance_Step_Back, node)
            }), "« Attendre l'arrêt », puis les trois attentes du retour");
            Assert.That(steps.TakeLast(4).Select(s => s.State), Is.All.EqualTo(JobState.Ok), Failures(job));
            Assert.That(output.ScreenAt, Is.Not.Null, "heure de la dernière capture dans la sortie");
            Assert.That(output.Lines, Has.Some.StartsWith(F(Messages.Maintenance_Return_Address, "").TrimEnd('.')), "adresse essayée");
            Assert.That(output.Lines, Has.Some.EqualTo(F(Messages.Maintenance_Screen_Started, 15)));
            Assert.That(screen.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(screen.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/png"));
            Assert.That(image.Take(8), Is.EqualTo(_PngSignature), "image PNG servie à part, pas de base64 dans la sortie");
            Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "étape sans capture");
            Assert.That(actions, Has.Some.EqualTo("ExportServerScreenShot ServerScreenShot"), "capture par l'action OEM Dell");
            Assert.That(audit.Where(e => e.EntityId == node).Select(e => e.Success), Is.Not.Empty.And.All.True, "capture auditée, une fois par étape");
            Assert.That(audit.Where(e => e.EntityId == node).Select(e => e.Details ?? ""), Has.None.Contains(Password), "mot de passe jamais noté");
        });
    }

    [Test]
    public async Task Reboot_WhenTheCardIsNotAnIdrac_ShouldSayTheScreenIsUnavailable()
    {
        const string node = "pve-node-02";
        await SaveCardAsync(node, ManagementCardKind.Ilo);

        var job = await RunRebootAsync(node);
        var waitDown = RebootSteps(job, node).Single(s => s.Label == F(Messages.Maintenance_Step_WaitDown, node));
        var output = await OutputAsync(job.Id, waitDown.Index);
        using var screen = await _Client.GetAsync($"/api/jobs/{job.Id}/steps/{waitDown.Index}/screen");

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Error), Failures(job));
            Assert.That(output.Lines, Has.Some.EqualTo(Messages.Maintenance_Screen_Unavailable));
            Assert.That(output.ScreenAt, Is.Null);
            Assert.That(screen.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static string Failures(JobDto job) =>
        string.Join(" | ", job.Steps.Where(s => s.State is JobState.Error or JobState.Warning).Select(s => $"{s.Label} : {s.Message}"));

    /// <summary>Steps of the "Reboot" subtask (that of the reboot step).</summary>
    private static List<JobStepDto> RebootSteps(JobDto job, string node)
    {
        var phase = job.Steps.Single(s => s.Label == F(Messages.Maintenance_Step_Reboot, node)).Phase;
        return [.. job.Steps.Where(s => s.Phase == phase)];
    }

    private async Task SaveCardAsync(string node, ManagementCardKind kind)
    {
        var card = new ManagementCardRequest { Kind = kind, Address = $"http://bmc.test/{node}", Username = "root", Password = Password };
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Test.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    /// <summary>Empty and reboot the node; the manual actions (guided HA maintenance) get "Done".</summary>
    private async Task<JobDto> RunRebootAsync(string node)
    {
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always };
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Test.Id}/maintenance/{node}", request, ApiFactory.Json);
        var started = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(started!.Success, Is.True, started.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(150);
        var answered = new HashSet<int>();
        while (true)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{started.Data!.Id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished || DateTime.UtcNow > deadline)
                return job;
            foreach (var step in job.Steps.Where(s => s is { State: JobState.Waiting, Manual: not null } && answered.Add(s.Index)))
            {
                var done = await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/steps/{step.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done },
                    ApiFactory.Json);
                Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK), step.Label);
            }

            await Task.Delay(100);
        }
    }

    private async Task<JobStepOutputDto> OutputAsync(string jobId, int index) =>
        (await _Client.GetFromJsonAsync<ApiResponse<JobStepOutputDto>>($"/api/jobs/{jobId}/steps/{index}/output", ApiFactory.Json))!.Data!;

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action) =>
        (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={action}&datacenterId={_Test.Id}", ApiFactory.Json))!.Data!.Items;
}
