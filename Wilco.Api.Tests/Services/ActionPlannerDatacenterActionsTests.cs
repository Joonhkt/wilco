using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>Schedulable datacenter actions: each through the service that already does it, audited on success and on failure.</summary>
[TestFixture]
public sealed class ActionPlannerDatacenterActionsTests
{
    private readonly IInventoryService _Inventory = Substitute.For<IInventoryService>();
    private readonly IClusterConfigService _Config = Substitute.For<IClusterConfigService>();
    private readonly IReportMailService _Reports = Substitute.For<IReportMailService>();
    private readonly IVulnerabilityScanService _Vulnerabilities = Substitute.For<IVulnerabilityScanService>();
    private readonly IServicesDetectionService _Services = Substitute.For<IServicesDetectionService>();
    private readonly IDatacenterService _Datacenters = Substitute.For<IDatacenterService>();
    private readonly ITokenRightsService _Rights = Substitute.For<ITokenRightsService>();
    private readonly IAuditService _Audit = Substitute.For<IAuditService>();
    private readonly IProxmoxClientFactory _Clients = Substitute.For<IProxmoxClientFactory>();
    private readonly DatacenterRecord _Datacenter = TestData.Datacenter();
    private readonly AppUser _User = new("u1", "u1@x", [], null, null);

    private DatacenterActionsService Service() => new(_Inventory, _Config, _Reports, _Vulnerabilities, _Services, _Datacenters, _Rights, _Audit, _Clients);

    private Task<bool> RunAsync(ActionStepKind kind, string? job = null, bool enabled = true) =>
        Service().RunAsync(_Datacenter, new ActionStepDto { Kind = kind, BackupJob = job, JobEnabled = enabled }, _User, CancellationToken.None);

    /// <summary>GET /cluster/nextid?vmid=N like Proxmox: 400 for the number that is taken.</summary>
    private sealed class TakenNumber(int taken) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var refused = request.RequestUri!.Query.Contains($"vmid={taken}", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(refused ? System.Net.HttpStatusCode.BadRequest : System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(refused ? $$$"""{"data":null,"errors":{"vmid":"VM {{{taken}}} already exists"}}""" : """{"data":"999"}""", System.Text.Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
        }
    }

    [Test]
    public async Task BackupUncovered_WhenJobsReadFails_ShouldFailTheStep()
    {
        _Config.GetBackupJobsAsync(_Datacenter.Id, Arg.Any<CancellationToken>()).Returns(new BackupJobsDto { Error = "droit retiré" });

        var read = await Assert.ThrowsAsync<ApiException>(async () =>
            await Service().UncoveredAsync(_Datacenter, [new GuestSummary { VmId = 101, Name = "a", Node = "pve1", DatacenterId = "dc1", DatacenterName = "DC 1" }], CancellationToken.None));
        var cleanup = await Assert.ThrowsAsync<ApiException>(async () => await RunAsync(ActionStepKind.BackupJobsCleanup));
        var switched = await Assert.ThrowsAsync<ApiException>(async () => await RunAsync(ActionStepKind.BackupJobSwitch, "backup-1", false));

        Assert.Multiple(() =>
        {
            Assert.That(read!.Message, Does.Contain("droit retiré"));
            Assert.That(cleanup!.Message, Does.Contain("droit retiré"));
            Assert.That(switched!.Message, Does.Contain("droit retiré"), "pas « job introuvable » : la lecture a échoué");
        });
    }

    [Test]
    public async Task RunAsync_WhenVulnerabilityScan_ShouldAuditItInWords()
    {
        _Vulnerabilities.StartAsync(_User, Arg.Any<CancellationToken>(), _Datacenter.Id).Returns(new VulnerabilityScanStartDto { Count = 12, JobId = "j-7" });

        await RunAsync(ActionStepKind.VulnerabilityScan);

        await _Audit.Received(1).LogAsync(_User, AuditActions.VulnerabilityScan, Arg.Any<string>(), _Datacenter.Id,
            Arg.Is<AuditContext>(c => (c.Details ?? c.Detail!.ToString()).Contains("12") && !(c.Details ?? c.Detail!.ToString()).Contains("VulnerabilityScanStartDto")));
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("RunAsync_WhenJobsCleanup_ShouldSaveTheJobWithoutDeletedVms", RunAsync_WhenJobsCleanup_ShouldSaveTheJobWithoutDeletedVms),
            ("Allows_WhenDatacenterGesture_ShouldAllowItOnTheDatacenterOnly", () => { Allows_WhenDatacenterGesture_ShouldAllowItOnTheDatacenterOnly(); return Task.CompletedTask; }),
            ("RunAsync_WhenConnectionTestFails_ShouldThrowItsError", RunAsync_WhenConnectionTestFails_ShouldThrowItsError),
            ("RunAsync_WhenVulnerabilityScan_ShouldScanThisDatacenterOnly", RunAsync_WhenVulnerabilityScan_ShouldScanThisDatacenterOnly),
            ("RunAsync_WhenJobSwitchToDisable_ShouldDisableThatJob", RunAsync_WhenJobSwitchToDisable_ShouldDisableThatJob),
            ("RunAsync_WhenReportMailSend_ShouldSendAndAuditSuccess", RunAsync_WhenReportMailSend_ShouldSendAndAuditSuccess),
            ("RunAsync_WhenReportMailFails_ShouldAuditFailureAndThrow", RunAsync_WhenReportMailFails_ShouldAuditFailureAndThrow),
            ("RunAsync_WhenServicesDetect_ShouldStartTheDetection", RunAsync_WhenServicesDetect_ShouldStartTheDetection),
            ("RunAsync_WhenTokenRightsRead_ShouldSucceed", RunAsync_WhenTokenRightsRead_ShouldSucceed),
            ("Cleaned_WhenEveryVmOfTheListIsDeleted_ShouldLeaveTheJob", () => { Cleaned_WhenEveryVmOfTheListIsDeleted_ShouldLeaveTheJob(); return Task.CompletedTask; }));

        async Task RunAsync_WhenJobsCleanup_ShouldSaveTheJobWithoutDeletedVms()
        {
            _Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([new GuestSummary { VmId = 101, Name = "a", Node = "pve1", DatacenterId = "dc1", DatacenterName = "DC 1" }]);
            _Config.GetBackupJobsAsync(_Datacenter.Id, Arg.Any<CancellationToken>()).Returns(new BackupJobsDto
            {
                Jobs = [new BackupJobDto { Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [101, 200, 999] }, new BackupJobDto { Id = "backup-2", Selection = BackupSelection.VmIds, VmIds = [101] }]
            });
            // 200: in the cluster, but the token no longer sees it; 999: deleted.
            _Clients.CreateReader(_Datacenter).Returns(_ => DirectProxmox.Client(new ProxmoxConnection { DatacenterId = "dc1", DatacenterName = "DC 1", ApiUrl = "http://pve.test:8006", TokenId = "wilco@pve!t", TokenSecret = "s" },
                new HttpClient(new TakenNumber(200)) { BaseAddress = new Uri("http://pve.test:8006/api2/json/") }, new EntryFailover(["http://pve.test:8006"], TimeProvider.System),
                (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromMinutes(1)));
            Assert.That(await RunAsync(ActionStepKind.BackupJobsCleanup), Is.True);
            await _Config.Received(1).SaveBackupJobAsync(_Datacenter.Id, "backup-1", Arg.Is<BackupJobRequest>(r => r.VmIds.SequenceEqual(new[] { 101, 200 })), _User, Arg.Any<CancellationToken>());
            await _Config.DidNotReceive().SaveBackupJobAsync(_Datacenter.Id, "backup-2", Arg.Any<BackupJobRequest>(), _User, Arg.Any<CancellationToken>());
        }

        void Allows_WhenDatacenterGesture_ShouldAllowItOnTheDatacenterOnly()
        {
            Assert.That(PlanTargetRules.Allows(PlanTargetKind.Datacenter, ActionStepKind.ReportSend), Is.True);
            Assert.That(PlanTargetRules.Allows(PlanTargetKind.Datacenter, ActionStepKind.BackupUncovered), Is.True);
            Assert.That(PlanTargetRules.Allows(PlanTargetKind.Vm, ActionStepKind.ReportSend), Is.False);
            Assert.That(PlanTargetRules.Allows(PlanTargetKind.Vm, ActionStepKind.BackupUncovered), Is.False);
            Assert.That(PlanTargetRules.Allows(PlanTargetKind.Cluster, ActionStepKind.CephAlign), Is.True);
            Assert.That(PlanTargetRules.Allows(PlanTargetKind.Node, ActionStepKind.NodeFirmware), Is.True);
        }

        async Task RunAsync_WhenConnectionTestFails_ShouldThrowItsError()
        {
            _Datacenters.GetAsync(_Datacenter.Id, _User, Arg.Any<CancellationToken>())
                .Returns(new DatacenterDto { Id = _Datacenter.Id, Name = "DC 1", ApiUrl = "https://pve:8006", TokenId = "wilco@pve!t" });
            _Datacenters.TestConnectionAsync(Arg.Is<ConnectionTestRequest>(r => r.DatacenterId == _Datacenter.Id), _User, Arg.Any<CancellationToken>())
                .Returns(new ConnectionTestResult { Success = false, ErrorMessage = "refusé" });
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(ActionStepKind.ConnectionTest));
            Assert.That(ex!.Message, Is.EqualTo("refusé"));
        }

        async Task RunAsync_WhenVulnerabilityScan_ShouldScanThisDatacenterOnly()
        {
            _Vulnerabilities.StartAsync(_User, Arg.Any<CancellationToken>(), _Datacenter.Id).Returns(new VulnerabilityScanStartDto { Count = 3, JobId = "j1" });
            Assert.That(await RunAsync(ActionStepKind.VulnerabilityScan), Is.True);
            await _Vulnerabilities.Received(1).StartAsync(_User, Arg.Any<CancellationToken>(), _Datacenter.Id);
            await _Audit.Received(1).LogAsync(_User, AuditActions.VulnerabilityScan, AuditEntityTypes.Datacenter, _Datacenter.Id, Arg.Any<AuditContext>());
        }

        async Task RunAsync_WhenJobSwitchToDisable_ShouldDisableThatJob()
        {
            _Config.GetBackupJobsAsync(_Datacenter.Id, Arg.Any<CancellationToken>()).Returns(new BackupJobsDto { Jobs = [new BackupJobDto { Id = "backup-1", Enabled = true }] });
            Assert.That(await RunAsync(ActionStepKind.BackupJobSwitch, "backup-1", enabled: false), Is.True);
            await _Config.Received(1).ChangeBackupJobsAsync(_Datacenter.Id,
                Arg.Is<BackupJobsChangeRequest>(c => c.Change == BackupJobsChange.Disable && c.JobIds.Single() == "backup-1"), _User, Arg.Any<CancellationToken>());
        }

        async Task RunAsync_WhenReportMailSend_ShouldSendAndAuditSuccess()
        {
            _Reports.SendNowAsync(_User, Arg.Any<CancellationToken>()).Returns("Envoyé");
            Assert.That(await RunAsync(ActionStepKind.ReportSend), Is.True);
            await _Audit.Received(1).LogAsync(_User, AuditActions.ReportMailSend, AuditEntityTypes.Datacenter, _Datacenter.Id, Arg.Is<AuditContext>(c => c.Success));
        }

        async Task RunAsync_WhenReportMailFails_ShouldAuditFailureAndThrow()
        {
            _Reports.SendNowAsync(_User, Arg.Any<CancellationToken>()).Returns<string>(_ => throw new InvalidOperationException("smtp"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(ActionStepKind.ReportSend));
            await _Audit.Received(1).LogAsync(_User, AuditActions.ReportMailSend, AuditEntityTypes.Datacenter, _Datacenter.Id, Arg.Is<AuditContext>(c => !c.Success && c.Details == "smtp"));
        }

        async Task RunAsync_WhenServicesDetect_ShouldStartTheDetection()
        {
            Assert.That(await RunAsync(ActionStepKind.ServicesDetect), Is.True);
            await _Services.Received(1).StartAsync(_User, Arg.Any<CancellationToken>());
        }

        async Task RunAsync_WhenTokenRightsRead_ShouldSucceed()
        {
            _Rights.CheckAsync(_Datacenter.Id, _User, Arg.Any<CancellationToken>()).Returns(new PveTokenRightsDto { TokenId = "wilco@pve!t", PermissionsRead = true });
            Assert.That(await RunAsync(ActionStepKind.TokenRights), Is.True);
        }

        void Cleaned_WhenEveryVmOfTheListIsDeleted_ShouldLeaveTheJob() =>
            Assert.That(BackupCoverageRules.Cleaned(new BackupJobDto { Id = "b", Selection = BackupSelection.VmIds, VmIds = [999] }, new HashSet<int> { 101 }), Is.Null);
    }
}
