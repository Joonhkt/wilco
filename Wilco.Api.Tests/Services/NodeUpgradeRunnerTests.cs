using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Update of a node through Semaphore (NSubstitute double of the connector): availability of the mode, launch of the template with the
///     node name, log copied into the step, failure as a manual action.
/// </summary>
[TestFixture]
public sealed class NodeUpgradeRunnerTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "corr-1");

    private ISemaphoreClient _Semaphore = null!;
    private IServiceProvider _Services = null!;
    private IProxmoxClientFactory _Clients = null!;
    private IAuditService _Audit = null!;
    private ISettingsService _Settings = null!;

    [SetUp]
    public void SetUp()
    {
        _Semaphore = Substitute.For<ISemaphoreClient>();
        _Semaphore.IsConfiguredAsync(Arg.Any<CancellationToken>()).Returns(true);
        _Services = Substitute.For<IServiceProvider>();
        _Services.GetService(typeof(ISemaphoreClient)).Returns(_Semaphore);
        _Audit = Substitute.For<IAuditService>();
        _Clients = Substitute.For<IProxmoxClientFactory>();
        _Settings = CatalogSettings.With((MaintenanceSettings.SemaphoreProject, 3), (MaintenanceSettings.SemaphoreTemplate, 7), (MaintenanceSettings.PollSeconds, 0),
            (MaintenanceSettings.SemaphoreNodeVariable, " pve_node "));
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("SemaphoreAsync_ShouldLaunchTheTemplateForTheNodeAndCopyItsLogUntilSuccess", SemaphoreAsync_ShouldLaunchTheTemplateForTheNodeAndCopyItsLogUntilSuccess),
            ("SemaphoreAsync_WhenTheLastLinesComeAfterTheEnd_ShouldCopyThemToo", SemaphoreAsync_WhenTheLastLinesComeAfterTheEnd_ShouldCopyThemToo),
            ("SemaphoreAsync_WhenTheTaskFails_ShouldStopOnAManualActionWithTheEndOfTheLog", SemaphoreAsync_WhenTheTaskFails_ShouldStopOnAManualActionWithTheEndOfTheLog),
            ("SemaphoreAsync_WhenTheAnswerOfTheLaunchIsLost_ShouldAskAPersonAndNeverOfferToSkip", SemaphoreAsync_WhenTheAnswerOfTheLaunchIsLost_ShouldAskAPersonAndNeverOfferToSkip),
            ("SemaphoreAsync_WhenTheArmingIsGoneAtTheStep_ShouldLaunchNothingAndAuditTheRefusal", SemaphoreAsync_WhenTheArmingIsGoneAtTheStep_ShouldLaunchNothingAndAuditTheRefusal),
            ("SemaphoreAvailabilityAsync_ShouldSayWhatIsMissing", SemaphoreAvailabilityAsync_ShouldSayWhatIsMissing),
            ("TerminalTarget_ShouldTargetTheVncWebsocketOfTheNodeWithTheTicketEscaped", () => { TerminalTarget_ShouldTargetTheVncWebsocketOfTheNodeWithTheTicketEscaped(); return Task.CompletedTask; }));

        async Task SemaphoreAsync_ShouldLaunchTheTemplateForTheNodeAndCopyItsLogUntilSuccess()
        {
            _Semaphore.StartTaskAsync(3, 7, null, Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(new SemaphoreTaskDto { Id = 42, TemplateName = "maj-noeud", Status = SemaphoreTaskStatus.Waiting });
            _Semaphore.GetTaskAsync(3, 42, Arg.Any<CancellationToken>()).Returns(
                new SemaphoreTaskDto { Id = 42, Status = SemaphoreTaskStatus.Running },
                new SemaphoreTaskDto { Id = 42, Status = SemaphoreTaskStatus.Success });
            _Semaphore.GetTaskOutputAsync(3, 42, Arg.Any<CancellationToken>()).Returns(
                [Line("TASK [apt full-upgrade]")],
                [Line("TASK [apt full-upgrade]"), Line("changed: [pve-node-02]")]);
            var (context, output, messages) = Context();

            var upid = await Runner().SemaphoreAsync(TestData.Datacenter(), "pve-node-02", _User, context, CancellationToken.None);

            var vars = _Semaphore.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(ISemaphoreClient.StartTaskAsync)).GetArguments()[3] as string;
            var audit = (AuditContext)_Audit.ReceivedCalls().Single().GetArguments()[4]!;
            Assert.Multiple(() =>
            {
                Assert.That(upid, Is.Null);
                Assert.That(JsonSerializer.Deserialize<Dictionary<string, string>>(vars!), Is.EqualTo(new Dictionary<string, string> { ["pve_node"] = "pve-node-02" }));
                Assert.That(output, Is.EqualTo(new[] { "TASK [apt full-upgrade]", "changed: [pve-node-02]" }), "journal recopié sans doublon");
                Assert.That(messages[^1], Does.Contain("42"));
                Assert.That(audit.CurrentDetail?.ToString(), Does.Contain("n°42"));
                Assert.That(audit.Success, Is.True);
            });
        }

        async Task SemaphoreAsync_WhenTheLastLinesComeAfterTheEnd_ShouldCopyThemToo()
        {
            _Semaphore.StartTaskAsync(3, 7, null, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new SemaphoreTaskDto { Id = 44, Status = SemaphoreTaskStatus.Running });
            _Semaphore.GetTaskAsync(3, 44, Arg.Any<CancellationToken>()).Returns(new SemaphoreTaskDto { Id = 44, Status = SemaphoreTaskStatus.Success });
            _Semaphore.GetTaskOutputAsync(3, 44, Arg.Any<CancellationToken>()).Returns([Line("TASK [apt full-upgrade]")], [Line("TASK [apt full-upgrade]"), Line("PLAY RECAP")]);
            var (context, output, _) = Context();

            await Runner().SemaphoreAsync(TestData.Datacenter(), "pve-node-02", _User, context, CancellationToken.None);

            Assert.That(output, Is.EqualTo(new[] { "TASK [apt full-upgrade]", "PLAY RECAP" }));
        }

        async Task SemaphoreAsync_WhenTheTaskFails_ShouldStopOnAManualActionWithTheEndOfTheLog()
        {
            _Semaphore.StartTaskAsync(3, 7, null, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new SemaphoreTaskDto { Id = 43, Status = SemaphoreTaskStatus.Running });
            _Semaphore.GetTaskAsync(3, 43, Arg.Any<CancellationToken>()).Returns(new SemaphoreTaskDto { Id = 43, Status = SemaphoreTaskStatus.Error });
            _Semaphore.GetTaskOutputAsync(3, 43, Arg.Any<CancellationToken>()).Returns([Line("fatal: [pve-node-02]: FAILED!")]);
            var (context, _, _) = Context();

            var manual = await Assert.ThrowsAsync<JobManualActionRequiredException>(() =>
                Runner().SemaphoreAsync(TestData.Datacenter(), "pve-node-02", _User, context, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(manual!.Action.CanSkip, Is.False, "la suite dépend de la mise à jour");
                Assert.That(manual.Action.Command, Is.EqualTo("apt update && apt full-upgrade"));
                Assert.That(manual.Action.Context, Is.EqualTo("fatal: [pve-node-02]: FAILED!"));
                Assert.That(manual.Action.Instruction, Does.Contain("43"));
            });
        }

        async Task SemaphoreAsync_WhenTheAnswerOfTheLaunchIsLost_ShouldAskAPersonAndNeverOfferToSkip()
        {
            _Semaphore.StartTaskAsync(3, 7, null, Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns<SemaphoreTaskDto>(_ => throw new SemaphoreLaunchUnknownException("Semaphore : pas de réponse (essai)"));
            var (context, _, _) = Context();

            var manual = await Assert.ThrowsAsync<JobManualActionRequiredException>(() =>
                Runner().SemaphoreAsync(TestData.Datacenter(), "pve-node-02", _User, context, CancellationToken.None));

            var audit = (AuditContext)_Audit.ReceivedCalls().Single().GetArguments()[4]!;
            Assert.Multiple(() =>
            {
                Assert.That(manual!.Action.CanSkip, Is.False, "the node may be updating right now");
                Assert.That(manual.Action.Instruction, Does.Contain("pve-node-02").And.Contain("pas de réponse"));
                Assert.That(audit.Success, Is.False);
            });
        }

        async Task SemaphoreAsync_WhenTheArmingIsGoneAtTheStep_ShouldLaunchNothingAndAuditTheRefusal()
        {
            var datacenter = TestData.Datacenter();
            _Clients.EnsureArmedAsync(datacenter, _User, Arg.Any<OperationCode?>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(ApiException.Locked("pas armé", datacenter.Name)));
            var (context, _, _) = Context();

            await Assert.ThatAsync(() => Runner().SemaphoreAsync(datacenter, "pve-node-02", _User, context, CancellationToken.None), Throws.InstanceOf<ApiException>());

            var audit = (AuditContext)_Audit.ReceivedCalls().Single().GetArguments()[4]!;
            Assert.That(audit.Success, Is.False);
            await _Semaphore.DidNotReceiveWithAnyArgs().StartTaskAsync(default, default, default, default, default);
        }

        async Task SemaphoreAvailabilityAsync_ShouldSayWhatIsMissing()
        {
            Assert.That(await Runner().SemaphoreAvailabilityAsync(CancellationToken.None), Is.Null, "réglé et actif : proposé");

            _Semaphore.IsConfiguredAsync(Arg.Any<CancellationToken>()).Returns(false);
            Assert.That(await Runner().SemaphoreAvailabilityAsync(CancellationToken.None), Is.EqualTo(Messages.Maintenance_Mode_SemaphoreDisabled));

            _Services.GetService(typeof(ISemaphoreClient)).Returns(null);
            Assert.That(await Runner().SemaphoreAvailabilityAsync(CancellationToken.None), Is.EqualTo(Messages.Maintenance_Mode_SemaphoreMissing));

            _Settings.GetInteger(MaintenanceSettings.SemaphoreTemplate).Returns(0);
            Assert.That(await Runner().SemaphoreAvailabilityAsync(CancellationToken.None), Is.EqualTo(Messages.Maintenance_Mode_SemaphoreNotSet));
        }

        void TerminalTarget_ShouldTargetTheVncWebsocketOfTheNodeWithTheTicketEscaped()
        {
            var cible = NodeUpgradeRunner.TerminalTarget("pve-node-02", new PveVncProxy { Port = 5900, Ticket = "PVEVNC:AB+/=" });

            Assert.That(cible, Is.EqualTo("nodes/pve-node-02/vncwebsocket?port=5900&vncticket=PVEVNC%3AAB%2B%2F%3D"));
            Assert.That(ReglesFlux.Valide(new OuvrirFlux(NatureFlux.Shell, cible)), Is.True, "la cible a la forme exacte que le connecteur accepte");
        }
    }

    [Test]
    public async Task ProgressReader_ShouldBroadcastTheStateOnlyWhenItChangesAndNeverFail()
    {
        var sent = new List<NodeUpgradeDto?>();
        var context = new JobStepContext("job1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask, nodeUpgrade: u =>
        {
            sent.Add(u);
            return Task.CompletedTask;
        });
        var read = NodeUpgradeRunner.ProgressReader(context);

        await read(["4 upgraded, 1 newly installed, 0 to remove and 0 not upgraded."]);
        await read(["Setting up pve-manager (9.0.11) ..."]);
        await read(["Setting up pve-manager (9.0.11) ..."]);
        var failing = new JobStepContext("job1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask, nodeUpgrade: _ => throw new InvalidOperationException("affichage"));

        Assert.That(sent, Has.Count.EqualTo(2), "la ligne répétée ne rediffuse rien");
        Assert.That(sent[1], Is.EqualTo(new NodeUpgradeDto(0, 5, NodeUpgradePhase.Configuring, "pve-manager", null, sent[1]!.Fraction)));
        await NodeUpgradeRunner.ProgressReader(failing)(["4 upgraded, 1 newly installed, 0 to remove and 0 not upgraded."]);
    }

    // ------------------------------------------------------------------------------------------------

    private NodeUpgradeRunner Runner() => new(_Clients, _Audit, _Settings,
        _Services, new InstantTimeProvider(DateTimeOffset.UtcNow), NullLogger<NodeUpgradeRunner>.Instance);

    private static SemaphoreOutputLine Line(string text) => new() { Output = text };

    private static (JobStepContext Context, List<string> Output, List<string> Messages) Context()
    {
        var output = new List<string>();
        var messages = new List<string>();
        var context = new JobStepContext("job1", 0, message =>
        {
            messages.Add(message);
            return Task.CompletedTask;
        }, lines =>
        {
            output.AddRange(lines);
            return Task.CompletedTask;
        });
        return (context, output, messages);
    }
}
