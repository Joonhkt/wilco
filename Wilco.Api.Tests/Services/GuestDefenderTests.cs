using Entities.Constants;
using Wilco.Api.Tests.Support
;
using Wilco.Api.Data
;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class GuestDefenderTests
{
    private readonly List<string> _Calls = [];
    private IInventoryService _Inventory = null!;
    private IProxmoxClientFactory _Clients = null!;
    private FakeShell _Shell = null!;
    private GuestDefenderService _Service = null!;
    private ISettingsService _Settings = null!;
    private IAuditService _Audit = null!;

    [SetUp]
    public void SetUp()
    {
        _Calls.Clear();
        _Inventory = Substitute.For<IInventoryService>();
        _Clients = Substitute.For<IProxmoxClientFactory>();
        _Clients.EnsureNodeCommandArmedAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<NodeSshCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask).AndDoes(_ => _Calls.Add("arm"));
        _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(TestData.Datacenter(),
            new GuestSummary { VmId = 101, Name = "win01", Node = "pve1", Status = GuestStatuses.Running, DatacenterId = "dc1", DatacenterName = "DC 1" }));
        _Shell = new FakeShell(_Calls);
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(DefenderSettings.RereadDelaySeconds).Returns(1L);
        _Settings.GetInteger(DefenderSettings.RereadAttempts).Returns(2L);
        _Audit = Substitute.For<IAuditService>();
        _Service = new GuestDefenderService(_Inventory, _Shell, _Clients, _Settings, _Audit);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("IsAgentTimeout_WhenExitCodeAndStderr_ShouldOnlyMatchADelay", () => { IsAgentTimeout_WhenExitCodeAndStderr_ShouldOnlyMatchADelay(); return Task.CompletedTask; }),
            ("NodeSshRules_WhenDefenderCommands_ShouldNeedScript37AndOnlySetModifies", () => { NodeSshRules_WhenDefenderCommands_ShouldNeedScript37AndOnlySetModifies(); return Task.CompletedTask; }),
            ("SetArgument_WhenValid_ShouldOnlyBeOnOrOff", () => { SetArgument_WhenValid_ShouldOnlyBeOnOrOff(); return Task.CompletedTask; }),
            ("SetAsync_WhenAgentTimesOutAndStateNotReached_ShouldSayTheAgentWasSlow", SetAsync_WhenAgentTimesOutAndStateNotReached_ShouldSayTheAgentWasSlow),
            ("Controller_WhenChangingDefender_ShouldNeedPackagesRoleAndStrictLimit", () => { Controller_WhenChangingDefender_ShouldNeedPackagesRoleAndStrictLimit(); return Task.CompletedTask; }),
            ("SetAsync_WhenAgentTimesOutButStateReached_ShouldSucceedAndAuditSuccess", SetAsync_WhenAgentTimesOutButStateReached_ShouldSucceedAndAuditSuccess),
            ("GetAsync_WhenAgentMissing_ShouldBeUnknownWithTheWayOut", GetAsync_WhenAgentMissing_ShouldBeUnknownWithTheWayOut),
            ("Parse_WhenTamperProtected_ShouldFlagTamper", () => { Parse_WhenTamperProtected_ShouldFlagTamper(); return Task.CompletedTask; }),
            ("SetAsync_WhenReached_ShouldArmBeforeTheAuditedCommand", SetAsync_WhenReached_ShouldArmBeforeTheAuditedCommand),
            ("GetAsync_WhenExit124_ShouldBeUnknownWithTheSlowMessage", GetAsync_WhenExit124_ShouldBeUnknownWithTheSlowMessage),
            ("SetAsync_WhenNotArmed_ShouldRefuseWithoutCommand", () => { SetAsync_WhenNotArmed_ShouldRefuseWithoutCommand(); return Task.CompletedTask; }),
            ("SetAsync_WhenAgentReallyMissing_ShouldKeepTheStartTheVmMessage", () => { SetAsync_WhenAgentReallyMissing_ShouldKeepTheStartTheVmMessage(); return Task.CompletedTask; }),
            ("SetAsync_WhenTamperKeepsItOn_ShouldExplainTamperProtection", () => { SetAsync_WhenTamperKeepsItOn_ShouldExplainTamperProtection(); return Task.CompletedTask; }),
            ("SetAsync_WhenExitCode5WithoutMessage_ShouldGiveReadableReason", () => { SetAsync_WhenExitCode5WithoutMessage_ShouldGiveReadableReason(); return Task.CompletedTask; }),
            ("GetAsync_WhenAgentTimesOut_ShouldSayTheAgentWasSlow", GetAsync_WhenAgentTimesOut_ShouldSayTheAgentWasSlow),
            ("Parse_WhenActive_ShouldReadActiveWithoutTamper", () => { Parse_WhenActive_ShouldReadActiveWithoutTamper(); return Task.CompletedTask; }),
            ("Parse_WhenDisabled_ShouldReadDisabled", () => { Parse_WhenDisabled_ShouldReadDisabled(); return Task.CompletedTask; }),
            ("""Parse_WhenUnreadable_ShouldBeUnknown ("")""", () => { Parse_WhenUnreadable_ShouldBeUnknown(""); return Task.CompletedTask; }),
            ("Parse_WhenUnreadable_ShouldBeUnknown (null)", () => { Parse_WhenUnreadable_ShouldBeUnknown(null); return Task.CompletedTask; }),
            ("""Parse_WhenUnreadable_ShouldBeUnknown ("rtp=yes\nsvc=1")""", () => { Parse_WhenUnreadable_ShouldBeUnknown("rtp=yes\nsvc=1"); return Task.CompletedTask; }),
            ("""Parse_WhenUnreadable_ShouldBeUnknown ("defender: Get-MpComputerStatus failed")""", () => { Parse_WhenUnreadable_ShouldBeUnknown("defender: Get-MpComputerStatus failed"); return Task.CompletedTask; }));

        void IsAgentTimeout_WhenExitCodeAndStderr_ShouldOnlyMatchADelay()
        {
            (int? exitCode, string stderr, bool expected)[] cases =
            [
                (124, "", true),
                (125, "VM 216 qga command 'guest-exec-status' failed - got timeout", true),
                (125, "VM 216 qga command failed - Got Timeout", true),
                (125, "QEMU guest agent is not running", false),
                (125, "", false),
                (5, "timeout", false),
                (null, "timeout", false),
            ];
            var fautes = new List<string>();
            foreach (var (exitCode, stderr, expected) in cases)
            {
                var obtenu = DefenderRules.IsAgentTimeout(exitCode, stderr);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({exitCode}, {stderr}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void NodeSshRules_WhenDefenderCommands_ShouldNeedScript37AndOnlySetModifies()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(37));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.DefenderStatus), Is.EqualTo("defender-status"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.DefenderSet), Is.EqualTo("defender-set"));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.DefenderStatus), Is.EqualTo(37));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.DefenderSet), Is.EqualTo(37));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.DefenderStatus), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.DefenderSet), Is.True);
                Assert.That(NodeSshRules.NodeScript(), Does.Contain("defender-set) printf '%s' \"$arg\" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:(on|off)$' || refuse"));
                Assert.That(NodeSshRules.NodeScript(), Does.Not.Contain("@WINDEF"));
            });
        }

        void SetArgument_WhenValid_ShouldOnlyBeOnOrOff()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DefenderRules.SetArgument(101, true), Is.EqualTo("101:on"));
                Assert.That(DefenderRules.SetArgument(101, false), Is.EqualTo("101:off"));
                Assert.That(DefenderRules.SetArgument(42, false), Is.Null);
                Assert.That(DefenderRules.IsSetArgument("101:off"), Is.True);
                Assert.That(DefenderRules.IsSetArgument("101:off;reboot"), Is.False);
                Assert.That(DefenderRules.IsSetArgument("101:disable"), Is.False);
                Assert.That(DefenderRules.IsSetArgument("101:on\nrm"), Is.False);
            });
        }

        async Task SetAsync_WhenAgentTimesOutAndStateNotReached_ShouldSayTheAgentWasSlow()
        {
            _Shell.Next = new NodeSshRun(false, "code 124", null, "", CommandFailed: true) { ExitCode = 124 };
            _Shell.Status = new NodeSshRun(true, null, null, "rtp=1\nsvc=1\ntamper=0") { ExitCode = 0 };
            var ex = await Assert.ThrowsAsync<ApiException>(() => _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None));
            Assert.Multiple(() =>
            {
                Assert.That(ex!.Message, Is.EqualTo(F(Messages.Defender_Timeout, "win01", Messages.Defender_State_Active)));
                Assert.That(ex.Message, Does.Not.Contain("Démarrez"));
                Assert.That(_Calls.Count(c => c == "run defender-status 101"), Is.EqualTo(2));
            });
            await _Audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default!, default!, default);
        }

        void Controller_WhenChangingDefender_ShouldNeedPackagesRoleAndStrictLimit()
        {
            var set = typeof(GuestDefenderController).GetMethod(nameof(GuestDefenderController.SetAsync))!;
            var get = typeof(GuestDefenderController).GetMethod(nameof(GuestDefenderController.GetAsync))!;
            Assert.Multiple(() =>
            {
                Assert.That(set.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Single().Roles, Is.EqualTo(UserRoles.UpdatePackagesVm));
                Assert.That(set.GetCustomAttributes(typeof(EnableRateLimitingAttribute), false).Cast<EnableRateLimitingAttribute>().Single().PolicyName, Is.EqualTo("strict"));
                Assert.That(set.GetCustomAttributes(typeof(HttpPostAttribute), false), Is.Not.Empty);
                Assert.That(get.GetCustomAttributes(typeof(AuthorizeAttribute), false), Is.Empty);
            });
        }

        async Task SetAsync_WhenAgentTimesOutButStateReached_ShouldSucceedAndAuditSuccess()
        {
            _Shell.Next = new NodeSshRun(false, "code 125", null, "", CommandFailed: true) { ExitCode = 125, Stderr = "qga command 'guest-exec-status' failed - got timeout" };
            _Shell.Status = new NodeSshRun(true, null, null, "rtp=0\nsvc=1\ntamper=0") { ExitCode = 0 };
            var result = await _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Not.Null);
                Assert.That(_Calls, Is.EqualTo(new[] { "arm", "run defender-set 101:off", "run defender-status 101" }));
            });
            await _Audit.Received(1).LogAsync(AppUser.System, AuditActions.GuestDefenderOff, Arg.Any<string>(), "101", Arg.Is<AuditContext?>(c => c!.Success));
        }

        async Task GetAsync_WhenAgentMissing_ShouldBeUnknownWithTheWayOut()
        {
            _Shell.Next = new NodeSshRun(false, "code 125", null, "", CommandFailed: true) { ExitCode = 125, Stderr = "QEMU guest agent is not running" };
            var state = await _Service.GetAsync("dc1", 101, AppUser.System, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(state.State, Is.EqualTo(DefenderState.Unknown));
                Assert.That(state.Problem, Is.EqualTo(Messages.Defender_NoAgent));
                Assert.That(_Calls, Is.EqualTo(new[] { "run defender-status 101" }));
            });
        }

        void Parse_WhenTamperProtected_ShouldFlagTamper()
        {
            var reading = DefenderRules.Parse("rtp=1\nsvc=1\ntamper=1");
            Assert.Multiple(() =>
            {
                Assert.That(reading.TamperProtected, Is.True);
                Assert.That(DefenderRules.BlockedByTamper(reading, enable: false), Is.True);
                Assert.That(DefenderRules.BlockedByTamper(reading, enable: true), Is.False);
            });
        }

        async Task SetAsync_WhenReached_ShouldArmBeforeTheAuditedCommand()
        {
            _Shell.Next = new NodeSshRun(true, null, null, "rtp=0\nsvc=1\ntamper=0") { ExitCode = 0 };
            await _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(_Calls, Is.EqualTo(new[] { "arm", "run defender-set 101:off" }));
                Assert.That(_Shell.AuditDetails, Does.Contain("win01"));
            });
        }

        async Task GetAsync_WhenExit124_ShouldBeUnknownWithTheSlowMessage()
        {
            _Shell.Next = new NodeSshRun(false, "code 124", null, "", CommandFailed: true) { ExitCode = 124 };
            var state = await _Service.GetAsync("dc1", 101, AppUser.System, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(state.State, Is.EqualTo(DefenderState.Unknown));
                Assert.That(state.Problem, Is.EqualTo(Messages.Defender_AgentSlow));
            });
        }

        void SetAsync_WhenNotArmed_ShouldRefuseWithoutCommand()
        {
            _Clients.EnsureNodeCommandArmedAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), NodeSshCommand.DefenderSet, Arg.Any<CancellationToken>())
                .ThrowsAsync(ApiException.Forbidden("non armé"));
            Assert.That(() => _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(_Calls, Is.EqualTo(new[] { "arm" }), "refus de l'armement : aucune commande");
        }

        void SetAsync_WhenAgentReallyMissing_ShouldKeepTheStartTheVmMessage()
        {
            _Shell.Next = new NodeSshRun(false, "code 125", null, "", CommandFailed: true) { ExitCode = 125, Stderr = "QEMU guest agent is not running" };
            Assert.That(() => _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.EqualTo(Messages.Defender_NoAgent));
            Assert.That(_Calls, Does.Not.Contain("run defender-status 101"));
        }

        void SetAsync_WhenTamperKeepsItOn_ShouldExplainTamperProtection()
        {
            _Shell.Next = new NodeSshRun(false, "code 5", null, "rtp=1\nsvc=1\ntamper=1", CommandFailed: true) { ExitCode = 5 };
            Assert.That(() => _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.EqualTo(Messages.Defender_Tamper));
        }

        void SetAsync_WhenExitCode5WithoutMessage_ShouldGiveReadableReason()
        {
            _Shell.Next = new NodeSshRun(false, "code 5", null, "", CommandFailed: true) { ExitCode = 5 };
            Assert.That(() => _Service.SetAsync("dc1", 101, false, AppUser.System, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.Contains(Messages.Defender_SilentRefusal));
        }

        async Task GetAsync_WhenAgentTimesOut_ShouldSayTheAgentWasSlow()
        {
            _Shell.Next = new NodeSshRun(false, "code 125", null, "", CommandFailed: true) { ExitCode = 125, Stderr = "got timeout" };
            var state = await _Service.GetAsync("dc1", 101, AppUser.System, CancellationToken.None);
            Assert.That(state.Problem, Is.EqualTo(Messages.Defender_AgentSlow));
        }

        void Parse_WhenActive_ShouldReadActiveWithoutTamper()
        {
            var reading = DefenderRules.Parse("rtp=1\r\nsvc=1\r\ntamper=0\r\n");
            Assert.That(reading, Is.EqualTo(new DefenderReading(DefenderState.Active, true, false)));
        }

        void Parse_WhenDisabled_ShouldReadDisabled() =>
            Assert.That(DefenderRules.Parse("rtp=0\nsvc=1\ntamper=0").State, Is.EqualTo(DefenderState.Disabled));

        void Parse_WhenUnreadable_ShouldBeUnknown(string? output) =>
            Assert.That(DefenderRules.Parse(output).State, Is.EqualTo(DefenderState.Unknown));
    }

    private sealed class FakeShell(List<string> calls) : IDefenderShell
    {
        public NodeSshRun Next { get; set; } = new(true, null, null, "rtp=1\nsvc=1\ntamper=0") { ExitCode = 0 };

        public NodeSshRun? Status { get; set; }

        public string? AuditDetails { get; private set; }

        public Task<string?> ProblemAsync(GuestContext context, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<NodeSshRun> RunAsync(GuestContext context, NodeSshCommand command, AppUser user, string argument, string? auditDetails, CancellationToken ct)
        {
            calls.Add($"run {NodeSshRules.Wire(command)} {argument}");
            AuditDetails = auditDetails;
            return Task.FromResult(command == NodeSshCommand.DefenderStatus && Status is { } status ? status : Next);
        }
    }
}
