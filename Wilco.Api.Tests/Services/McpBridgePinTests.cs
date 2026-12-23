using global::Entities.Models;
using global::Entities.Services;
using global::Entities.Validation;
using global::Entities.Resources;
using System.Globalization;

namespace Wilco.Api.Tests.Services;

/// <summary>MCP tools: create_container on a bridge + VLAN, card pinning armed, container named in the request.</summary>
[TestFixture]
public sealed class McpBridgePinTests
{
    private const string Pin = "pve1 : enp1s0 → nic0 / enp2s0 → nic1";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NewLxcBridge_WhenGiven_ShouldAcceptOnlyAValidCard", NewLxcBridge_WhenGiven_ShouldAcceptOnlyAValidCard),
            ("NicPin_WhenListed_ShouldBeAMaintenanceGestureOnTheDatacenter", NicPin_WhenListed_ShouldBeAMaintenanceGestureOnTheDatacenter),
            ("CoversTool_WhenDockerRestartGranted_ShouldCoverThatContainerOnly", CoversTool_WhenDockerRestartGranted_ShouldCoverThatContainerOnly),
            ("CreateValues_WhenBridgeWithoutVnet_ShouldPutTheCardOnTheBridge", CreateValues_WhenBridgeWithoutVnet_ShouldPutTheCardOnTheBridge),
            ("BridgeNet_WhenVlanAndFixedIp_ShouldWriteTagIpAndGateway", BridgeNet_WhenVlanAndFixedIp_ShouldWriteTagIpAndGateway),
            ("Create_WhenNicPinMixedWithCreate_ShouldRefuse", Create_WhenNicPinMixedWithCreate_ShouldRefuse),
            ("Create_WhenDockerRestartNamesOneVmAndItsContainer_ShouldAccept", Create_WhenDockerRestartNamesOneVmAndItsContainer_ShouldAccept),
            ("""Create_WhenDockerRestartNamesBadly_ShouldRefuse (new[] { 101, 102 }, new[] { "nginx" })""", () => Create_WhenDockerRestartNamesBadly_ShouldRefuse(new[] { 101, 102 }, new[] { "nginx" })),
            ("""Create_WhenDockerRestartNamesBadly_ShouldRefuse (new[] { 101 }, new[] { "nginx", "redis" })""", () => Create_WhenDockerRestartNamesBadly_ShouldRefuse(new[] { 101 }, new[] { "nginx", "redis" })),
            ("""Create_WhenDockerRestartNamesBadly_ShouldRefuse (new[] { 101 }, new[] { "-bad" })""", () => Create_WhenDockerRestartNamesBadly_ShouldRefuse(new[] { 101 }, new[] { "-bad" })),
            ("""Create_WhenDockerRestartNamesBadly_ShouldRefuse (new[] { 1 }, new[] { "nginx" })""", () => Create_WhenDockerRestartNamesBadly_ShouldRefuse(new[] { 1 }, new[] { "nginx" })),
            ("Describe_WhenVmGestureNamesAContainer_ShouldPutItInParentheses", Describe_WhenVmGestureNamesAContainer_ShouldPutItInParentheses),
            ("BridgeNet_WhenNoIp_ShouldUseDhcpWithoutGateway", BridgeNet_WhenNoIp_ShouldUseDhcpWithoutGateway),
            ("Create_WhenNicPinNamesNodeAndCards_ShouldAccept", Create_WhenNicPinNamesNodeAndCards_ShouldAccept),
            ("""Create_WhenNicPinNameWithoutCards_ShouldRefuse ("pve1")""", () => Create_WhenNicPinNameWithoutCards_ShouldRefuse("pve1")),
            ("""Create_WhenNicPinNameWithoutCards_ShouldRefuse ("pve1 : enp1s0")""", () => Create_WhenNicPinNameWithoutCards_ShouldRefuse("pve1 : enp1s0")),
            ("""Create_WhenNicPinNameWithoutCards_ShouldRefuse ("pve1 : enp1s0 → nic0, pve2 : enp1s0 → nic0")""", () => Create_WhenNicPinNameWithoutCards_ShouldRefuse("pve1 : enp1s0 → nic0, pve2 : enp1s0 → nic0")),
            ("Create_WhenNicPinAskedOutsideATool_ShouldRefuse", Create_WhenNicPinAskedOutsideATool_ShouldRefuse),
            ("Create_WhenVmGestureWithoutNamedElementGetsAName_ShouldRefuse", Create_WhenVmGestureWithoutNamedElementGetsAName_ShouldRefuse));

        void NewLxcBridge_WhenGiven_ShouldAcceptOnlyAValidCard()
        {
            (string bridge, int? vlan, string? ip, string? gateway, bool accepted)[] cases =
            [
                ("vmbr0", null, null, null, true),
                ("vmbr0", 4094, "10.0.0.5/24", "10.0.0.1", true),
                ("vmbr0", 0, null, null, false),
                ("vmbr0", 4095, null, null, false),
                ("vmbr0,tag=1", null, null, null, false),
                ("vmbr0", null, "10.0.0.5", null, false),
                ("vmbr0", null, "dhcp", "10.0.0.1", false),
                ("vmbr0", null, "10.0.0.5/24", "10.0.0.1,gw6=x", false),
            ];
            var fautes = new List<string>();
            foreach (var (bridge, vlan, ip, gateway, accepted) in cases)
            {
                var obtenu = ProxmoxValidator.NewLxcBridge(bridge, vlan, ip, gateway) is null;
                if (!Equals(obtenu, accepted))
                    fautes.Add($"({bridge}, {vlan}, {ip}, {gateway}) : attendu {accepted}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void NicPin_WhenListed_ShouldBeAMaintenanceGestureOnTheDatacenter() =>
            Assert.Multiple(() =>
            {
                Assert.That(TokenArmingRules.FindGesture(TokenArmingRules.NicPin), Is.EqualTo(TokenArmingRules.FindGesture(TokenArmingRules.NicPin)! with
                    { McpOnly = true, OnDatacenter = true }));
                Assert.That(TokenArmingRules.Capability(TokenArmingRules.NicPin), Is.EqualTo(global::Entities.Constants.Capabilities.NodesMaintenance));
                Assert.That(TokenArmingRules.NicPinName("pve1", [("enp1s0", "nic0"), ("enp2s0", "nic1")]), Is.EqualTo(Pin));
                Assert.That(TokenArmingRules.CoversTool([TokenArmingRules.NicPin], [], [Pin], null, TokenArmingRules.NicPin, null, Pin, null), Is.True);
                Assert.That(TokenArmingRules.CoversTool([TokenArmingRules.NicPin], [], [Pin], null, TokenArmingRules.NicPin, null, "pve1 : enp1s0 → nic0", null),
                    Is.False, "autres cartes");
            });

        void CoversTool_WhenDockerRestartGranted_ShouldCoverThatContainerOnly() =>
            Assert.Multiple(() =>
            {
                string[] gestures = [TokenArmingRules.DockerRestart];
                Assert.That(TokenArmingRules.CoversTool(gestures, [101], ["web1", "nginx"], null, TokenArmingRules.DockerRestart, 101, "nginx", null), Is.True);
                Assert.That(TokenArmingRules.CoversTool(gestures, [101], ["web1", "nginx"], null, TokenArmingRules.DockerRestart, 101, "redis", null), Is.False);
                Assert.That(TokenArmingRules.CoversTool(gestures, [101], ["web1"], null, TokenArmingRules.DockerRestart, 101, "nginx", null), Is.False, "demande d'avant");
            });

        void CreateValues_WhenBridgeWithoutVnet_ShouldPutTheCardOnTheBridge()
        {
            var request = new NewLxcRequest { Bridge = "vmbr0", VlanTag = 30, Storage = "local-lvm", DiskGb = 8, Cores = 1, MemoryMb = 512, Password = "secret" };
            Assert.That(NewLxcRules.CreateValues(123, "ct1", "local:vztmpl/d.tar.zst", request, null)["net0"], Is.EqualTo("name=eth0,bridge=vmbr0,tag=30,ip=dhcp"));
        }

        void BridgeNet_WhenVlanAndFixedIp_ShouldWriteTagIpAndGateway() =>
            Assert.That(NewLxcRules.BridgeNet(new NewLxcRequest { Bridge = "vmbr0", VlanTag = 20, Ip = "10.0.20.5/24", Gateway = "10.0.20.1" }),
                Is.EqualTo("name=eth0,bridge=vmbr0,tag=20,ip=10.0.20.5/24,gw=10.0.20.1"));

        void Create_WhenNicPinMixedWithCreate_ShouldRefuse() =>
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.NicPin, TokenArmingRules.Create], Names = [Pin] }, 60, true),
                Is.EqualTo(Messages.Error_TokenArming_NoObject));

        void Create_WhenDockerRestartNamesOneVmAndItsContainer_ShouldAccept() =>
            Assert.That(TokenArmingValidator.Create(
                new TokenArmingRequestCreate { Gestures = [TokenArmingRules.DockerRestart], VmIds = [101], Names = ["nginx"] }, 60, true), Is.Null);

        void Create_WhenDockerRestartNamesBadly_ShouldRefuse(int[] vmIds, string[] names) =>
            Assert.That(TokenArmingValidator.Create(
                new TokenArmingRequestCreate { Gestures = [TokenArmingRules.DockerRestart], VmIds = vmIds, Names = names }, 60, true), Is.EqualTo(vmIds is [1]
                ? string.Format(CultureInfo.CurrentCulture, Messages.Error_TokenArming_BadVmId, 1)
                : Messages.Error_TokenArming_NoObject));

        void Describe_WhenVmGestureNamesAContainer_ShouldPutItInParentheses() =>
            Assert.That(TokenArmingRules.Describe([TokenArmingRules.DockerRestart], [101], ["web1", "nginx"], null),
                Does.EndWith("web1 (nginx)"));

        void BridgeNet_WhenNoIp_ShouldUseDhcpWithoutGateway() =>
            Assert.That(NewLxcRules.BridgeNet(new NewLxcRequest { Bridge = "vmbr1" }), Is.EqualTo("name=eth0,bridge=vmbr1,ip=dhcp"));

        void Create_WhenNicPinNamesNodeAndCards_ShouldAccept() =>
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.NicPin], Names = [Pin] }, 60, true), Is.Null);

        void Create_WhenNicPinNameWithoutCards_ShouldRefuse(string name) =>
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.NicPin], Names = [name] }, 60, true), Is.EqualTo(Messages.Error_TokenArming_NoObject));

        void Create_WhenNicPinAskedOutsideATool_ShouldRefuse() =>
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.NicPin], Names = [Pin] }, 60), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_TokenArming_UnknownGesture, TokenArmingRules.NicPin)));

        void Create_WhenVmGestureWithoutNamedElementGetsAName_ShouldRefuse() =>
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [101], Names = ["x"] }, 60), Is.EqualTo(Messages.Error_TokenArming_NoObject));
    }
}
