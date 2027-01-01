using Wilco.Connecteur.Proxmox;
using System.Reflection;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Free command in a VM or a container (run_guest_command): rights, arming, injection, limits, audit.</summary>
[TestFixture]
public sealed class GuestCommandTests
{
    private readonly List<string> _Calls = [];
    private IInventoryService _Inventory = null!;
    private IProxmoxClientFactory _Clients = null!;
    private FakeShell _Shell = null!;
    private ISettingsService _Settings = null!;
    private IAuditService _Audit = null!;
    private GuestCommandService _Service = null!;

    private static MethodInfo Run => typeof(GuestCommandController).GetMethod(nameof(GuestCommandController.RunAsync))!;

    [SetUp]
    public void SetUp()
    {
        _Calls.Clear();
        _Inventory = Substitute.For<IInventoryService>();
        _Clients = Substitute.For<IProxmoxClientFactory>();
        _Clients.EnsureNodeCommandArmedAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<NodeSshCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask).AndDoes(_ => _Calls.Add("arm"));
        Guest(101, GuestType.Qemu, GuestStatuses.Running);
        Guest(201, GuestType.Lxc, GuestStatuses.Running);
        Guest(102, GuestType.Qemu, GuestStatuses.Stopped);
        _Shell = new FakeShell(_Calls);
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(GuestCommandSettings.MaxSeconds).Returns(60L);
        _Settings.GetInteger(GuestCommandSettings.MaxOutputBytes).Returns(65536L);
        _Settings.GetInteger(GuestCommandSettings.MaxCommandBytes).Returns(4096L);
        _Audit = Substitute.For<IAuditService>();
        _Service = new GuestCommandService(_Inventory, _Shell, _Clients, _Settings, _Audit);
    }

    private void Guest(int vmId, GuestType type, string status) =>
        _Inventory.FindFreshGuestAsync("dc1", vmId, Arg.Any<CancellationToken>()).Returns(new GuestContext(TestData.Datacenter(),
            new GuestSummary { VmId = vmId, Name = $"g{vmId}", Node = "pve1", Type = type, Status = status, DatacenterId = "dc1", DatacenterName = "DC 1" }));

    private static GuestCommandRequest Cmd(string command) => new() { Command = command };

    [Test]
    public async Task RunAsync_WhenTheShellTimesOut_ShouldKeepTheNoAnswerMessage()
    {
        _Shell.Throw = new TimeoutException();

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.RunAsync("dc1", 201, Cmd("sleep 1"), AppUser.System, CancellationToken.None));

        Assert.That(refusal!.Message, Does.Contain("pas rendu la main"), "le message « le nœud n'a pas rendu la main après N s », pas un 504 générique");
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("NodeScript_WhenAProcessIsLeftInTheBackground_ShouldNeverWaitOnAPipe", () => { NodeScript_WhenAProcessIsLeftInTheBackground_ShouldNeverWaitOnAPipe(); return Task.CompletedTask; }),
            ("Controller_WhenRead_ShouldBeAdminOnlyStrictAndInItsOwnDomain", () => { Controller_WhenRead_ShouldBeAdminOnlyStrictAndInItsOwnDomain(); return Task.CompletedTask; }),
            ("NodeScript_WhenBuilt_ShouldPassTheDecodedCommandOnTheStandardInput", () => { NodeScript_WhenBuilt_ShouldPassTheDecodedCommandOnTheStandardInput(); return Task.CompletedTask; }),
            ("""Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64 ("echo \"a\"; rm -rf / $(id) `whoami` 'x' && y || z")""", () => { Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64("echo \"a\"; rm -rf / $(id) `whoami` 'x' && y || z"); return Task.CompletedTask; }),
            ("""Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64 ("ls\nreboot\r\nid")""", () => { Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64("ls\nreboot\r\nid"); return Task.CompletedTask; }),
            ("""Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64 ("a b  c | tee /tmp/x > /dev/null & : ${IFS} *")""", () => { Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64("a b  c | tee /tmp/x > /dev/null & : ${IFS} *"); return Task.CompletedTask; }),
            ("RunAsync_WhenContainerAnswers_ShouldArmThenRunAndReturnTheOutput", RunAsync_WhenContainerAnswers_ShouldArmThenRunAndReturnTheOutput),
            ("ReadErrorsAsync_WhenContainer_ShouldArmThenRunTheFixedJournalCommandAndMaskSecrets", ReadErrorsAsync_WhenContainer_ShouldArmThenRunTheFixedJournalCommandAndMaskSecrets),
            ("ReadOutput_WhenBinaryOutputGrowsOnceDecoded_ShouldCountTheBytesReceived", () => { ReadOutput_WhenBinaryOutputGrowsOnceDecoded_ShouldCountTheBytesReceived(); return Task.CompletedTask; }),
            ("ReadOutput_WhenTimedOut_ShouldSayIt", () => { ReadOutput_WhenTimedOut_ShouldSayIt(); return Task.CompletedTask; }),
            ("ExecDisabled_WhenQemuGaBlocksGuestExec_ShouldBeRecognised", () => { ExecDisabled_WhenQemuGaBlocksGuestExec_ShouldBeRecognised(); return Task.CompletedTask; }),
            ("Visible_WhenTokenHasNoCommandsRight_ShouldHideTheTool", () => { Visible_WhenTokenHasNoCommandsRight_ShouldHideTheTool(); return Task.CompletedTask; }),
            ("ReadOutput_WhenOverTheLimit_ShouldTruncateOnACharacterAndKeepTheCode", () => { ReadOutput_WhenOverTheLimit_ShouldTruncateOnACharacterAndKeepTheCode(); return Task.CompletedTask; }),
            ("Problem_WhenEmptyTooLongOrNul_ShouldRefuse", () => { Problem_WhenEmptyTooLongOrNul_ShouldRefuse(); return Task.CompletedTask; }),
            ("AllowsAction_WhenCommandsIsTicked_ShouldAllowCommandsOnly", () => { AllowsAction_WhenCommandsIsTicked_ShouldAllowCommandsOnly(); return Task.CompletedTask; }),
            ("TruncateUtf8_WhenMultiByteCharacterStraddlesTheLimit_ShouldCutBeforeIt", () => { TruncateUtf8_WhenMultiByteCharacterStraddlesTheLimit_ShouldCutBeforeIt(); return Task.CompletedTask; }),
            ("IsValidGrant_WhenCommandsRead_ShouldBeRefused", () => { IsValidGrant_WhenCommandsRead_ShouldBeRefused(); return Task.CompletedTask; }),
            ("ReadOutput_WhenNotLaunched_ShouldBeAFailureForTheAudit", () => { ReadOutput_WhenNotLaunched_ShouldBeAFailureForTheAudit(); return Task.CompletedTask; }),
            ("RunAsync_WhenTooLong_ShouldRefuseAuditedWithoutRunning", () => { RunAsync_WhenTooLong_ShouldRefuseAuditedWithoutRunning(); return Task.CompletedTask; }),
            ("RunAsync_WhenNotArmed_ShouldRefuseWithoutRunning", () => { RunAsync_WhenNotArmed_ShouldRefuseWithoutRunning(); return Task.CompletedTask; }),
            ("ReadErrorsAsync_WhenNotRunning_ShouldRefuseWithoutRunning", () => { ReadErrorsAsync_WhenNotRunning_ShouldRefuseWithoutRunning(); return Task.CompletedTask; }),
            ("RunAsync_WhenTheAgentIsMissing_ShouldSaySoClearly", () => { RunAsync_WhenTheAgentIsMissing_ShouldSaySoClearly(); return Task.CompletedTask; }),
            ("RunAsync_WhenTheGuestLeftTheNode_ShouldSayItComesFromWilco", () => { RunAsync_WhenTheGuestLeftTheNode_ShouldSayItComesFromWilco(); return Task.CompletedTask; }),
            ("RunAsync_WhenStopped_ShouldRefuseWithoutRunning", () => { RunAsync_WhenStopped_ShouldRefuseWithoutRunning(); return Task.CompletedTask; }),
            ("Answer_WhenTruncatedAndTimedOut_ShouldSayBoth", () => { Answer_WhenTruncatedAndTimedOut_ShouldSayBoth(); return Task.CompletedTask; }),
            ("AllowsAction_WhenTokenHasWriteAll_ShouldRefuseCommands", () => { AllowsAction_WhenTokenHasWriteAll_ShouldRefuseCommands(); return Task.CompletedTask; }),
            ("AllowsAction_WhenTokenIsFromBeforeOrNotAToken_ShouldRefuseCommands", () => { AllowsAction_WhenTokenIsFromBeforeOrNotAToken_ShouldRefuseCommands(); return Task.CompletedTask; }),
            ("AllowsAction_WhenTokenLacksTheDomain_ShouldRefuseCommands", () => { AllowsAction_WhenTokenLacksTheDomain_ShouldRefuseCommands(); return Task.CompletedTask; }),
            ("Argument_WhenLimitsAreOutOfBounds_ShouldClampThem", () => { Argument_WhenLimitsAreOutOfBounds_ShouldClampThem(); return Task.CompletedTask; }),
            ("""IsArgument_WhenForged_ShouldBeRefused ("vm101;id:60:1:YQ==")""", () => { IsArgument_WhenForged_ShouldBeRefused("vm101;id:60:1:YQ=="); return Task.CompletedTask; }),
            ("""IsArgument_WhenForged_ShouldBeRefused ("vm0101:60:1:YQ==")""", () => { IsArgument_WhenForged_ShouldBeRefused("vm0101:60:1:YQ=="); return Task.CompletedTask; }),
            ("""IsArgument_WhenForged_ShouldBeRefused ("host:60:1:YQ==")""", () => { IsArgument_WhenForged_ShouldBeRefused("host:60:1:YQ=="); return Task.CompletedTask; }),
            ("""IsArgument_WhenForged_ShouldBeRefused ("vm101:60:1:YQ== x")""", () => { IsArgument_WhenForged_ShouldBeRefused("vm101:60:1:YQ== x"); return Task.CompletedTask; }),
            ("""IsArgument_WhenForged_ShouldBeRefused ("vm101:6000:1:YQ==")""", () => { IsArgument_WhenForged_ShouldBeRefused("vm101:6000:1:YQ=="); return Task.CompletedTask; }),
            ("""IsArgument_WhenForged_ShouldBeRefused ("vm101:60:1:$(id)")""", () => { IsArgument_WhenForged_ShouldBeRefused("vm101:60:1:$(id)"); return Task.CompletedTask; }));

        void NodeScript_WhenAProcessIsLeftInTheBackground_ShouldNeverWaitOnAPipe()
        {
            var script = NodeSshRules.NodeScript();
            var start = script.IndexOf("guest-run)", StringComparison.Ordinal);
            var body = script[start..script.IndexOf(";;\n", script.IndexOf("rm -f \"$gr_out\" ;;", start, StringComparison.Ordinal), StringComparison.Ordinal)];
            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Contain("guest_keep $((gr_max + 1)) drop \"$gr_out\" env LC_ALL=C timeout -k 5 \"$gr_t\" pct exec \"$gr_vm\" -- /bin/sh -c \"$gr_sh\""));
                Assert.That(body, Does.Contain("trap 'rm -f \"$gr_out\"' EXIT"));
                Assert.That(body, Does.Contain("head -c \"$gr_max\" \"$gr_out\""));
                Assert.That(body, Does.Not.Contain("| head"), "aucun tube après la commande");
                Assert.That(GuestCommandRules.SecondsOf("guest-run ct201:60:4096:YQ=="), Is.EqualTo(60));
            });
        }

        void Controller_WhenRead_ShouldBeAdminOnlyStrictAndInItsOwnDomain() =>
            Assert.Multiple(() =>
            {
                // Infra admin by default (DevOps) + the dedicated function "VM command" (Wilco.VmCommand), no other base role.
                Assert.That(typeof(GuestCommandController).GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.GuestCommand));
                Assert.That(typeof(DockerCommandController).GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.GuestCommand));
                Assert.That(UserRoles.GuestCommand.Split(','), Is.EqualTo(new[] { UserRoles.DevOps, UserRoles.Of(Capabilities.VmCommand) }), "Admin infra et la fonction propre, rien d'autre");
                Assert.That(typeof(GuestCommandController).GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName, Is.EqualTo("strict"));
                Assert.That(ApiTokenScopes.DomainOfController(nameof(GuestCommandController)), Is.EqualTo(ApiTokenScopes.Commands));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.GuestRun), Is.True, "armée et auditée");
                Assert.That(ArmingExemptions.Match(NodeSshCommand.GuestRun), Is.Null, "jamais dispensée d'armement");
            });

        void NodeScript_WhenBuilt_ShouldPassTheDecodedCommandOnTheStandardInput()
        {
            var script = NodeSshRules.NodeScript();
            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("guest-run)"));
                Assert.That(script, Does.Contain("printf '%s' \"$gr_cmd\" | guest_keep $((gr_max + 1)) drop \"$gr_out\" env LC_ALL=C timeout -k 5 \"$gr_t\" pct exec \"$gr_vm\" -- /bin/sh -c \"$gr_sh\""));
                Assert.That(script, Does.Contain("qm guest exec \"$gr_vm\" --pass-stdin 1 --timeout \"$gr_t\" -- /bin/sh -c \"$gr_sh\""));
                Assert.That(script, Does.Not.Contain("eval \"$gr_cmd\"").And.Not.Contain("sh -c $gr_cmd").And.Not.Contain("sh -c \"$gr_cmd\""));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.GuestRun), Is.EqualTo(39));
            });
        }

        // ------------------------------------------------------------------ pure core: injection, limits
        void Argument_WhenCommandHasShellCharacters_ShouldCarryThemOnlyInBase64(string command)
        {
            var argument = GuestCommandRules.Argument(GuestType.Lxc, 201, 60, 65536, command)!;
            var b64 = argument.Split(':')[3];
            Assert.Multiple(() =>
            {
                Assert.That(GuestCommandRules.IsArgument(argument), Is.True);
                Assert.That(argument, Does.StartWith("ct201:60:65536:"));
                Assert.That(argument, Does.Match("^[a-z0-9:A-Z+/=]+$"), "aucun caractère du shell du nœud");
                Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(b64)), Is.EqualTo(command));
            });
        }

        // ------------------------------------------------------------------ service
        async Task RunAsync_WhenContainerAnswers_ShouldArmThenRunAndReturnTheOutput()
        {
            _Shell.Next = new NodeSshRun(true, null, null, "hello\nwilco-launched=1\nwilco-bytes=5\nwilco-exit=3\n");
            var result = await _Service.RunAsync("dc1", 201, Cmd("echo hello; exit 3"), AppUser.System, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(_Calls, Is.EqualTo(new[] { "arm", "run " + GuestCommandRules.Argument(GuestType.Lxc, 201, 60, 65536, "echo hello; exit 3") }));
                Assert.That(result.Output, Is.EqualTo("hello"));
                Assert.That(result.ExitCode, Is.EqualTo(3));
                Assert.That(_Shell.AuditDetails, Does.Contain("echo hello; exit 3"), "commande complète à l'audit");
            });
        }

        async Task ReadErrorsAsync_WhenContainer_ShouldArmThenRunTheFixedJournalCommandAndMaskSecrets()
        {
            _Settings.GetInteger(GuestCommandSettings.ErrorLines).Returns(50L);
            _Shell.Next = new NodeSshRun(true, null, null, "oct 01 sshd[1]: error password=hunter2\nwilco-launched=1\nwilco-bytes=40\nwilco-exit=0\n");
            var result = await _Service.ReadErrorsAsync("dc1", 201, AppUser.System, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(_Calls, Is.EqualTo(new[] { "arm", "run " + GuestCommandRules.Argument(GuestType.Lxc, 201, 60, 65536, GuestErrorsRules.Command(false, 50)) }));
                Assert.That(_Shell.AuditDetails, Does.Contain("journalctl"), "la commande fixe est à l'audit");
                Assert.That(result.Output, Does.Contain("sshd").And.Not.Contain("hunter2"));
            });
        }

        void ReadOutput_WhenBinaryOutputGrowsOnceDecoded_ShouldCountTheBytesReceived()
        {
            var binary = new string('\uFFFD', 10);
            var output = GuestCommandRules.ReadOutput(binary + "\nwilco-launched=1\nwilco-bytes=10\nwilco-exit=0\n", 10);
            var over = GuestCommandRules.ReadOutput(binary + "\nwilco-launched=1\nwilco-bytes=11\nwilco-exit=0\n", 10);
            Assert.Multiple(() =>
            {
                Assert.That(output.Truncated, Is.False, "10 octets reçus pour 10 permis, même si le texte décodé en fait 30");
                Assert.That(output.Text, Is.EqualTo(binary), "jamais recoupé sous la limite");
                Assert.That(over.Truncated, Is.True);
            });
        }

        void ExecDisabled_WhenQemuGaBlocksGuestExec_ShouldBeRecognised() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestCommandRules.ExecDisabled("Agent error: Command guest-exec has been disabled"), Is.True, "clones alma9");
                Assert.That(GuestCommandRules.ExecDisabled("guest-exec disabled in my notes"), Is.False, "sortie d'une commande, pas l'agent");
            });

        void ReadOutput_WhenTimedOut_ShouldSayIt()
        {
            var output = GuestCommandRules.ReadOutput("partial\n\nwilco-exit=124\n", 65536);
            Assert.Multiple(() =>
            {
                Assert.That(output.TimedOut, Is.True);
                Assert.That(output.Truncated, Is.False);
                Assert.That(output.Text, Is.EqualTo("partial\n"));
                Assert.That(GuestCommandRules.MaxOutputOf("guest-run vm101:60:4096:YQ=="), Is.EqualTo(4096));
            });
        }

        void Visible_WhenTokenHasNoCommandsRight_ShouldHideTheTool()
        {
            string[] roles = [UserRoles.DevOps, UserRoles.ReadInventory];
            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Visible("run_guest_command", roles, [ApiTokenScopes.WriteAll]), Is.False);
                Assert.That(McpToolVisibility.Visible("run_guest_command", roles), Is.False, "jeton d'avant");
                Assert.That(McpToolVisibility.Visible("run_guest_command", roles, [ApiTokenScopes.CommandsGrant]), Is.True);
            });
        }

        void ReadOutput_WhenOverTheLimit_ShouldTruncateOnACharacterAndKeepTheCode()
        {
            var output = GuestCommandRules.ReadOutput("ééé\nwilco-exit=0\n", 5);
            Assert.Multiple(() =>
            {
                Assert.That(output.Text, Is.EqualTo("éé"));
                Assert.That(output.Truncated, Is.True);
                Assert.That(output.ExitCode, Is.EqualTo(0));
            });
        }

        void Problem_WhenEmptyTooLongOrNul_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestCommandRules.Problem("  ", 4096), Is.EqualTo(Messages.GuestCommand_Empty));
                Assert.That(GuestCommandRules.Problem(new string('é', 2049), 4096), Does.Contain("4096"), "octets UTF-8, pas caractères");
                Assert.That(GuestCommandRules.Problem("a\0b", 4096), Is.EqualTo(Messages.GuestCommand_Invalid));
                Assert.That(GuestCommandRules.Problem("uptime", 4096), Is.Null);
            });

        void AllowsAction_WhenCommandsIsTicked_ShouldAllowCommandsOnly() =>
            Assert.Multiple(() =>
            {
                Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.CommandsGrant], typeof(GuestCommandController), Run, null), Is.True);
                Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.WriteAll, ApiTokenScopes.CommandsGrant],
                    typeof(GuestCommandController), Run, null), Is.True, "écriture de tout et commandes cochées");
                Assert.That(ApiTokenScopes.Allows([ApiTokenScopes.CommandsGrant], "vms", ApiTokenLevel.Write), Is.False);
            });

        void TruncateUtf8_WhenMultiByteCharacterStraddlesTheLimit_ShouldCutBeforeIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestCommandRules.TruncateUtf8("abcé", 4), Is.EqualTo("abc"));
                Assert.That(GuestCommandRules.TruncateUtf8("abcé", 5), Is.EqualTo("abcé"));
                Assert.That(GuestCommandRules.TruncateUtf8("a\U0001F600", 3), Is.EqualTo("a"));
            });

        void IsValidGrant_WhenCommandsRead_ShouldBeRefused() =>
            Assert.Multiple(() =>
            {
                Assert.That(ApiTokenScopes.IsValidGrant("commands:r"), Is.False);
                Assert.That(ApiTokenScopes.Normalize([ApiTokenScopes.WriteAll, ApiTokenScopes.CommandsGrant]), Is.EqualTo("*:w,commands:w"));
                Assert.That(ApiTokenScopes.Normalize([ApiTokenScopes.WriteAll]), Is.EqualTo(ApiTokenScopes.WriteAll));
            });

        void ReadOutput_WhenNotLaunched_ShouldBeAFailureForTheAudit() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestCommandRules.ReadOutput("x\nwilco-launched=0\nwilco-bytes=1\nwilco-exit=125\n", 10).Launched, Is.False);
                Assert.That(GuestCommandRules.ReadOutput("x\nwilco-launched=1\nwilco-bytes=1\nwilco-exit=125\n", 10).Launched, Is.True, "125 de la commande");
                Assert.That(GuestCommandRules.ReadOutput("x\nwilco-launched=0\nwilco-bytes=1\nwilco-exit=124\n", 10).TimedOut, Is.False);
            });

        void RunAsync_WhenTooLong_ShouldRefuseAuditedWithoutRunning()
        {
            _Settings.GetInteger(GuestCommandSettings.MaxCommandBytes).Returns(16L);
            Assert.That(() => _Service.RunAsync("dc1", 101, Cmd(new string('a', 17)), AppUser.System, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.Contains("16"));
            Assert.That(_Calls, Is.EqualTo(new[] { "arm" }));
            _ = _Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.GuestCommand, Arg.Any<string>(), "101", Arg.Is<AuditContext>(c => !c.Success));
        }

        void RunAsync_WhenNotArmed_ShouldRefuseWithoutRunning()
        {
            _Clients.EnsureNodeCommandArmedAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), NodeSshCommand.GuestRun, Arg.Any<CancellationToken>())
                .ThrowsAsync(ApiException.Forbidden("non armé"));
            Assert.That(() => _Service.RunAsync("dc1", 101, Cmd("id"), AppUser.System, CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(_Calls.Where(c => c.StartsWith("run", StringComparison.Ordinal)), Is.Empty, "refus de l'armement : aucune commande");
        }

        void ReadErrorsAsync_WhenNotRunning_ShouldRefuseWithoutRunning()
        {
            _Settings.GetInteger(GuestCommandSettings.ErrorLines).Returns(50L);
            Assert.That(() => _Service.ReadErrorsAsync("dc1", 102, AppUser.System, CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(_Calls.Where(c => c.StartsWith("run", StringComparison.Ordinal)), Is.Empty);
        }

        void RunAsync_WhenTheAgentIsMissing_ShouldSaySoClearly()
        {
            _Shell.Next = new NodeSshRun(true, null, null, "maint: QEMU guest agent of VM 101 not answering\nwilco-launched=0\nwilco-bytes=48\nwilco-exit=125\n");
            Assert.That(() => _Service.RunAsync("dc1", 101, Cmd("id"), AppUser.System, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.GuestCommand_NoAgent, "VM 101 g101")));
        }

        void RunAsync_WhenTheGuestLeftTheNode_ShouldSayItComesFromWilco()
        {
            _Shell.Next = new NodeSshRun(true, null, null, "maint: CT 201 absent from pve1\nwilco-launched=0\nwilco-bytes=31\nwilco-exit=3\n");
            Assert.That(() => _Service.RunAsync("dc1", 201, Cmd("id"), AppUser.System, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Message.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.GuestCommand_NotOnNode, "CT 201 g201", "pve1")));
        }

        void RunAsync_WhenStopped_ShouldRefuseWithoutRunning()
        {
            Assert.That(() => _Service.RunAsync("dc1", 102, Cmd("id"), AppUser.System, CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(_Calls, Is.EqualTo(new[] { "arm" }));
        }

        void Answer_WhenTruncatedAndTimedOut_ShouldSayBoth()
        {
            var text = InfraMcpCommands.Answer(new GuestCommandResultDto { Target = "VM 101", ExitCode = 124, TimedOut = true, Truncated = true, Output = "x", Seconds = 60 });
            Assert.That(text, Does.Contain("124").And.Contain(Messages.GuestCommand_Truncated.Trim()).And.EndWith("x"));
        }

        // ------------------------------------------------------------------ token rights
        void AllowsAction_WhenTokenHasWriteAll_ShouldRefuseCommands() =>
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.WriteAll], typeof(GuestCommandController), Run, null), Is.False);

        void AllowsAction_WhenTokenIsFromBeforeOrNotAToken_ShouldRefuseCommands() =>
            Assert.That(ApiTokenScopeMap.AllowsAction(null, typeof(GuestCommandController), Run, null), Is.False);

        void AllowsAction_WhenTokenLacksTheDomain_ShouldRefuseCommands() =>
            Assert.That(ApiTokenScopeMap.AllowsAction(["vms:w", "updates:w", ApiTokenScopes.ReadAll], typeof(GuestCommandController), Run, null), Is.False);

        void Argument_WhenLimitsAreOutOfBounds_ShouldClampThem() =>
            Assert.That(GuestCommandRules.Argument(GuestType.Qemu, 101, 9999, 99_999_999, "id"), Does.StartWith("vm101:600:1048576:"));

        void IsArgument_WhenForged_ShouldBeRefused(string argument) => Assert.That(GuestCommandRules.IsArgument(argument), Is.False);
    }

    private sealed class FakeShell(List<string> calls) : IGuestCommandShell
    {
        public NodeSshRun Next { get; set; } = new(true, null, null, "wilco-exit=0\n");
        public Exception? Throw { get; set; }
        public string? AuditDetails { get; private set; }

        public Task<string?> ProblemAsync(GuestContext context, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<NodeSshRun> RunAsync(GuestContext context, AppUser user, string argument, string auditDetails, CancellationToken ct)
        {
            calls.Add("run " + argument);
            AuditDetails = auditDetails;
            return Throw is null ? Task.FromResult(Next) : Task.FromException<NodeSshRun>(Throw);
        }
    }
}
