using global::Entities.Constants;
using global::Entities.Models;
using global::Entities.Services;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Services;

/// <summary>MCP tools: Docker (command, logs), network card, balloon, and "why_hidden".</summary>
[TestFixture]
public sealed class McpDockerNetworkTests
{
    private static readonly string[] _Admin = [UserRoles.DevOps, UserRoles.ReadInventory, UserRoles.PowerVm, UserRoles.ConfigureVm];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GuestConfig_WhenContainerIpOrGatewayGiven_ShouldAcceptOnlyCidrDhcpAndIpv4", GuestConfig_WhenContainerIpOrGatewayGiven_ShouldAcceptOnlyCidrDhcpAndIpv4),
            ("WithIp_WhenIpAndGatewayGiven_ShouldReplaceOrAddThemAndKeepTheRest", WithIp_WhenIpAndGatewayGiven_ShouldReplaceOrAddThemAndKeepTheRest),
            ("""Visible_WhenDockerCommandToolWithoutCommandsRight_ShouldHideIt ("run_docker_command")""", () => Visible_WhenDockerCommandToolWithoutCommandsRight_ShouldHideIt("run_docker_command")),
            ("""Visible_WhenDockerCommandToolWithoutCommandsRight_ShouldHideIt ("docker_logs")""", () => Visible_WhenDockerCommandToolWithoutCommandsRight_ShouldHideIt("docker_logs")),
            ("Exec_WhenCommandHasQuotes_ShouldQuoteContainerAndCommand", Exec_WhenCommandHasQuotes_ShouldQuoteContainerAndCommand),
            ("Why_WhenVisibleOrUnknown_ShouldSayIt", Why_WhenVisibleOrUnknown_ShouldSayIt),
            ("DockerRestart_WhenGranted_ShouldNeverCoverAVmReboot", DockerRestart_WhenGranted_ShouldNeverCoverAVmReboot),
            ("Why_WhenLaboToolWithoutLaboRole_ShouldNameTheLaboRoles", Why_WhenLaboToolWithoutLaboRole_ShouldNameTheLaboRoles),
            ("PlanConfigChanges_WhenIpOnVm_ShouldRefuse", PlanConfigChanges_WhenIpOnVm_ShouldRefuse),
            ("SetGuestBalloon_WhenMinimumDeclared_ShouldStartAtTheServiceFloor", SetGuestBalloon_WhenMinimumDeclared_ShouldStartAtTheServiceFloor),
            ("Why_WhenCommandsRightMissing_ShouldNameTheCommandsRight", Why_WhenCommandsRightMissing_ShouldNameTheCommandsRight),
            ("Why_WhenWriteRightMissing_ShouldNameTheDomainAndLevel", Why_WhenWriteRightMissing_ShouldNameTheDomainAndLevel),
            ("Why_WhenOnlyTheWriteRoleIsMissing_ShouldNotNameARoleAlreadyHeld", Why_WhenOnlyTheWriteRoleIsMissing_ShouldNotNameARoleAlreadyHeld),
            ("Why_WhenRoleMissing_ShouldNameTheRoles", Why_WhenRoleMissing_ShouldNameTheRoles),
            ("Mirror_WhenDockerToolsDeclared_ShouldBeInTheCommandsDomain", Mirror_WhenDockerToolsDeclared_ShouldBeInTheCommandsDomain),
            ("BalloonText_WhenStateGiven_ShouldWriteItsName", BalloonText_WhenStateGiven_ShouldWriteItsName));

        void GuestConfig_WhenContainerIpOrGatewayGiven_ShouldAcceptOnlyCidrDhcpAndIpv4()
        {
            (string? ip, string? gateway, bool valid)[] cases =
            [
                ("10.0.0.5", null, false),
                ("10.0.0.5/24,rate=1", null, false),
                ("10.0.0.5/24", "10.0.0.1,rate=1", false),
                ("10.0.0.5/24", "10.0.0.1", true),
                ("dhcp", "", true),
                (null, null, true),
            ];
            var fautes = new List<string>();
            foreach (var (ip, gateway, valid) in cases)
            {
                var obtenu = global::Entities.Validation.ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest
                {
                    Networks = [new NetworkUpdate { Key = "net0", Bridge = "vmbr0", Ip = ip, Gateway = gateway }]
                }) is null;
                if (!Equals(obtenu, valid))
                    fautes.Add($"({ip}, {gateway}) : attendu {valid}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void WithIp_WhenIpAndGatewayGiven_ShouldReplaceOrAddThemAndKeepTheRest()
        {
            const string nic = "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,ip=dhcp";
            Assert.Multiple(() =>
            {
                Assert.That(GuestConfigEdit.WithIp(nic, "10.0.0.5/24", "10.0.0.1"), Is.EqualTo("name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,ip=10.0.0.5/24,gw=10.0.0.1"));
                Assert.That(GuestConfigEdit.WithIp(nic, null, null), Is.EqualTo(nic), "rien demandé");
                Assert.That(GuestConfigEdit.WithIp(nic + ",gw=10.0.0.1", null, ""), Is.EqualTo(nic), "passerelle retirée");
            });
        }

        void Visible_WhenDockerCommandToolWithoutCommandsRight_ShouldHideIt(string tool) =>
            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Visible(tool, _Admin, [ApiTokenScopes.WriteAll]), Is.False);
                Assert.That(McpToolVisibility.Visible(tool, _Admin), Is.False, "jeton d'avant");
                Assert.That(McpToolVisibility.Visible(tool, _Admin, [ApiTokenScopes.CommandsGrant]), Is.True);
                Assert.That(McpToolVisibility.Visible(tool, [UserRoles.ReadInventory], [ApiTokenScopes.CommandsGrant]), Is.False, "rôle");
            });

        void Exec_WhenCommandHasQuotes_ShouldQuoteContainerAndCommand()
        {
            var command = DockerCommands.Exec("web", "echo 'a b'; ls", 30);
            Assert.Multiple(() =>
            {
                Assert.That(command.Script, Does.StartWith("docker exec 'web' sh -c 'if command -v timeout").And.EndWith(" sh 'echo '\\''a b'\\''; ls' 2>&1"));
                Assert.That(DockerCommands.LogsOnce("web", 50).Script, Is.EqualTo("docker logs --tail 50 'web' 2>&1"));
            });
        }

        void Why_WhenVisibleOrUnknown_ShouldSayIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Why("get_guest_balloon", _Admin, [ApiTokenScopes.ReadAll]), Does.Contain("get_guest_balloon"));
                Assert.That(McpToolVisibility.Visible("get_guest_balloon", _Admin, [ApiTokenScopes.ReadAll]), Is.True);
                Assert.That(McpToolVisibility.Why("nope_tool", _Admin, null), Does.Contain("nope_tool"));
            });

        void DockerRestart_WhenGranted_ShouldNeverCoverAVmReboot() =>
            Assert.Multiple(() =>
            {
                Assert.That(TokenArmingRules.FindGesture(TokenArmingRules.DockerRestart)?.McpOnly, Is.True);
                Assert.That(TokenArmingRules.Capability(TokenArmingRules.DockerRestart), Is.EqualTo(Capabilities.VmPower));
                Assert.That(TokenArmingRules.CoversTool([TokenArmingRules.DockerRestart], [101], [], null, TokenArmingRules.Reboot, 101, null, null), Is.False);
            });

        void Why_WhenLaboToolWithoutLaboRole_ShouldNameTheLaboRoles() =>
            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Why("create_environment", [UserRoles.Support], null), Does.Contain(UserRoles.WilcoLabo).And.Not.Contain("inconnu"));
                Assert.That(McpToolVisibility.Why("create_environment", [UserRoles.WilcoLabo], null), Does.Not.Contain(UserRoles.DevOps));
            });

        void PlanConfigChanges_WhenIpOnVm_ShouldRefuse()
        {
            var raw = new Dictionary<string, string> { ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0", ["cores"] = "1", ["memory"] = "512" };
            var request = new GuestConfigUpdateRequest { Networks = [new NetworkUpdate { Key = "net0", Bridge = "vmbr0", Ip = "10.0.0.5/24" }] };
            Assert.That(() => Wilco.Api.Services.GuestOperationsService.PlanConfigChanges(GuestType.Qemu, raw, request), Throws.Exception);
        }

        void SetGuestBalloon_WhenMinimumDeclared_ShouldStartAtTheServiceFloor()
        {
            var parameter = typeof(InfraMcpGestures).GetMethod(nameof(InfraMcpGestures.SetGuestBalloonAsync))!.GetParameters().Single(p => p.Name == "minimumMb");
            var range = (System.ComponentModel.DataAnnotations.RangeAttribute)Attribute.GetCustomAttribute(parameter, typeof(System.ComponentModel.DataAnnotations.RangeAttribute))!;
            Assert.That(Convert.ToInt64(range.Minimum, System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(BalloonRules.MinimumFloorMb));
        }

        void Why_WhenCommandsRightMissing_ShouldNameTheCommandsRight()
        {
            var text = McpToolVisibility.Why("run_docker_command", _Admin, [ApiTokenScopes.WriteAll]);
            Assert.That(text, Does.Contain("run_docker_command").And.Contain("commandes"));
        }

        void Why_WhenWriteRightMissing_ShouldNameTheDomainAndLevel()
        {
            var text = McpToolVisibility.Why("set_guest_network", _Admin, [ApiTokenScopes.ReadAll]);
            Assert.That(text, Does.Contain("set_guest_network").And.Contain("Inventaire : VM et LXC").And.Contain("écriture").And.Not.Contain("« vms »"));
        }

        void Why_WhenOnlyTheWriteRoleIsMissing_ShouldNotNameARoleAlreadyHeld()
        {
            var text = McpToolVisibility.Why("set_guest_balloon", [UserRoles.Support], [ApiTokenScopes.WriteAll]);
            Assert.That(text, Does.Contain("la fonction «").And.Not.Contain(UserRoles.Support));
        }

        void Why_WhenRoleMissing_ShouldNameTheRoles() =>
            Assert.That(McpToolVisibility.Why("run_guest_command", [UserRoles.ReadInventory], [ApiTokenScopes.CommandsGrant]), Does.Contain("la fonction «").And.Not.Contain("Wilco."));

        void Mirror_WhenDockerToolsDeclared_ShouldBeInTheCommandsDomain() =>
            Assert.That(ApiTokenScopes.DomainOfController("DockerCommandController"), Is.EqualTo(ApiTokenScopes.Commands));

        void BalloonText_WhenStateGiven_ShouldWriteItsName() =>
            Assert.That(InfraMcpRules.BalloonText(new GuestBalloonDto(BalloonState.NoDriver, 4096, null, 1024, 0, null, 30)), Does.Contain("État : pilote absent").And.Not.Contain("{").And.Not.Contain("null"));
    }
}
