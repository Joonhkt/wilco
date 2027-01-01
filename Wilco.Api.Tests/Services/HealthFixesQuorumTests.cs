using Wilco.Connecteur.Proxmox;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"Quorum and network" actions of Health: pure core (MTU), then diagnosis and application.</summary>
[TestFixture]
public sealed class HealthFixesQuorumTests
{
    private static HealthFixContext Context(string check, string? subject = null) =>
        new(AppUser.System, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject });

    private static readonly DatacenterRecord _Datacenter = new() { Id = "dc1", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    private static NodeSummary Node(string name, bool online) => new() { DatacenterId = "dc1", DatacenterName = "DC", Name = name, Status = online ? "online" : "offline" };

    private static NodeHardwareDto Powerable() =>
        new() { Card = new ManagementCardDto { DatacenterId = "dc1", Node = "n2", Address = "10.0.0.2", Username = "u" }, Read = true, CanPowerOn = true };

    private static IInventoryService Inventory(params NodeSummary[] nodes)
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(_Datacenter);
        inventory.GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns(nodes);
        return inventory;
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("QuorumLost_WhenOffNodesCanBePoweredOn_ShouldPowerOnEachThroughTheServiceAndSayTheRisk", QuorumLost_WhenOffNodesCanBePoweredOn_ShouldPowerOnEachThroughTheServiceAndSayTheRisk),
            ("Plan_WhenTheBridgeGoesUp_ShouldRaiseBondSlavesThenBondThenBridge", () => { Plan_WhenTheBridgeGoesUp_ShouldRaiseBondSlavesThenBondThenBridge(); return Task.CompletedTask; }),
            ("Registry_WhenTheQuorumFixesAreRegistered_ShouldCoverTheirChecksAndNeverRunAlone", () => { Registry_WhenTheQuorumFixesAreRegistered_ShouldCoverTheirChecksAndNeverRunAlone(); return Task.CompletedTask; }),
            ("QuorumLost_WhenAllNodesAreOn_ShouldOfferToRestartCorosyncOnEachNodeAndNeverPowerOn", QuorumLost_WhenAllNodesAreOn_ShouldOfferToRestartCorosyncOnEachNodeAndNeverPowerOn),
            ("RestartOneByOneAsync_WhenEachCorosyncComesBackWithoutTheQuorum_ShouldGoOnToTheLastNode", RestartOneByOneAsync_WhenEachCorosyncComesBackWithoutTheQuorum_ShouldGoOnToTheLastNode),
            ("RestartOneByOneAsync_WhenACorosyncDoesNotComeBack_ShouldStopThereAndNameTheNode", RestartOneByOneAsync_WhenACorosyncDoesNotComeBack_ShouldStopThereAndNameTheNode),
            ("RestartOneByOneAsync_WhenTheQuorumComesBackLate_ShouldWaitForItAndLeaveTheOthersAlone", RestartOneByOneAsync_WhenTheQuorumComesBackLate_ShouldWaitForItAndLeaveTheOthersAlone),
            ("QuorumLost_WhenAnOffNodeHasNoIpmi_ShouldBlockAndNeverPowerOn", QuorumLost_WhenAnOffNodeHasNoIpmi_ShouldBlockAndNeverPowerOn),
            ("QuorumLost_WhenTheQuorumIsBack_ShouldNotRestartCorosyncOnEveryNode", QuorumLost_WhenTheQuorumIsBack_ShouldNotRestartCorosyncOnEveryNode),
            ("Plan_WhenASmallerPortIsAVlan_ShouldRaiseItsParentThenTheVlanThenTheBridge", () => { Plan_WhenASmallerPortIsAVlan_ShouldRaiseItsParentThenTheVlanThenTheBridge(); return Task.CompletedTask; }),
            ("QDeviceHost_WhenNodeKeysAreRead_ShouldPassOnlyValidKeysToTheHost", QDeviceHost_WhenNodeKeysAreRead_ShouldPassOnlyValidKeysToTheHost),
            ("Applied_WhenTheNetworkIsReadBack_ShouldCheckEachPlannedInterface", () => { Applied_WhenTheNetworkIsReadBack_ShouldCheckEachPlannedInterface(); return Task.CompletedTask; }),
            ("PortSubject_WhenWellFormedOrNot_ShouldSplitOrRefuse", () => { PortSubject_WhenWellFormedOrNot_ShouldSplitOrRefuse(); return Task.CompletedTask; }),
            ("Plan_WhenNothingDiffersOrTheInterfaceIsMissing_ShouldGiveNoLine", () => { Plan_WhenNothingDiffersOrTheInterfaceIsMissing_ShouldGiveNoLine(); return Task.CompletedTask; }),
            ("Plan_WhenTheBridgeGoesDown_ShouldLeaveTheLargerPortsAlone", () => { Plan_WhenTheBridgeGoesDown_ShouldLeaveTheLargerPortsAlone(); return Task.CompletedTask; }),
            ("TargetMtu_WhenMostNodesAgree_ShouldPickTheirMtu", () => { TargetMtu_WhenMostNodesAgree_ShouldPickTheirMtu(); return Task.CompletedTask; }),
            ("TargetMtu_WhenTied_ShouldPickTheLargest", () => { TargetMtu_WhenTied_ShouldPickTheLargest(); return Task.CompletedTask; }),
            ("QDeviceDown_WhenLightRead_ShouldNotProbeQnetd", QDeviceDown_WhenLightRead_ShouldNotProbeQnetd),
            ("QuorumLost_WhenTheIsolatedNodeIsFrozen_ShouldPowerCycleItPastTheOnlineState", QuorumLost_WhenTheIsolatedNodeIsFrozen_ShouldPowerCycleItPastTheOnlineState),
            ("IsolatedNodes_WhenOneNodeIsCutOffOrFrozen_ShouldNameOnlyIt", () => { IsolatedNodes_WhenOneNodeIsCutOffOrFrozen_ShouldNameOnlyIt(); return Task.CompletedTask; }));

        void IsolatedNodes_WhenOneNodeIsCutOffOrFrozen_ShouldNameOnlyIt()
        {
            static string Cfg(params (int Id, string State)[] peers) => "LINK ID 0 udp\n" + string.Join("\n", peers.Select(p => $"        nodeid:          {p.Id}:    {p.State}"));
            var names = new Dictionary<int, string> { [1] = "n1", [2] = "n2", [3] = "n3" };
            string[] all = ["n1", "n2", "n3"];
            // n3 sees itself alone: it sees n1 and n2 down, but n1 and n2 see each other (and see n3 down).
            var cutOff = new Dictionary<string, string>
            {
                ["n1"] = Cfg((2, "connected"), (3, "disconnected")), ["n2"] = Cfg((1, "connected"), (3, "disconnected")), ["n3"] = Cfg((1, "disconnected"), (2, "disconnected"))
            };
            Assert.That(CorosyncRules.IsolatedNodes(cutOff, names, all), Is.EqualTo(new[] { "n3" }));
            // n3 frozen: no read, but the other two say it is down.
            cutOff.Remove("n3");
            Assert.That(CorosyncRules.IsolatedNodes(cutOff, names, all), Is.EqualTo(new[] { "n3" }));
            // Everyone sees everyone: nobody stands apart.
            var healthy = all.ToDictionary(n => n, _ => Cfg((1, "connected"), (2, "connected"), (3, "connected")));
            Assert.That(CorosyncRules.IsolatedNodes(healthy, names, all), Is.Empty);
        }

        // The light read of the line does not probe qnetd over TCP; the dialog does.
        async Task QDeviceDown_WhenLightRead_ShouldNotProbeQnetd()
        {
            var client = DirectProxmox.Client(new ProxmoxConnection { DatacenterId = "dc1", DatacenterName = "DC", ApiUrl = "http://pve.test:8006", TokenId = "t@pve!x", TokenSecret = "s" },
                new HttpClient(new QDeviceStub()) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
                new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
            var reach = new CountingReach();
            var fix = new QDeviceDownFix(Inventory(Node("n1", true)), clients, reach, Substitute.For<ISettingsService>(), null!);
            var light = await fix.DiagnoseAsync(Context(HealthCheckIds.QDeviceDown) with { Light = true }, CancellationToken.None);
            Assert.That(light.TargetLabel, Is.EqualTo("10.0.0.9"));
            Assert.That(reach.Connects, Is.Zero, "aucune sonde qnetd en lecture légère");
        }

        // Quorum lost, n3 frozen: online for the inventory, silent on its links and reported down by the other two. "Set up"
        // restarts it through the management card, and execution passes the same flag as the plan (otherwise "still answers Proxmox" on click).
        async Task QuorumLost_WhenTheIsolatedNodeIsFrozen_ShouldPowerCycleItPastTheOnlineState()
        {
            static string Cfg(params (int Id, string State)[] peers) => "LINK ID 0 udp\n" + string.Join("\n", peers.Select(p => $"        nodeid:          {p.Id}:    {p.State}"));
            var client = DirectProxmox.Client(new ProxmoxConnection { DatacenterId = "dc1", DatacenterName = "DC", ApiUrl = "http://pve.test:8006", TokenId = "t@pve!x", TokenSecret = "s" },
                new HttpClient(new NodesStub()) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
                new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
            var tuning = Substitute.For<INodeTuningService>();
            tuning.CorosyncLinkOutputsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<IReadOnlyList<NodeSummary>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<string, string> { ["n1"] = Cfg((2, "connected"), (3, "disconnected")), ["n2"] = Cfg((1, "connected"), (3, "disconnected")) });
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n3", Arg.Any<CancellationToken>()).Returns(Powerable());
            var inventory = Inventory(Node("n1", true), Node("n2", true), Node("n3", true));
            inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([]);
            var fix = new QuorumLostFix(inventory, hardware, null!, tuning, clients);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.QuorumLost), CancellationToken.None);
            await fix.ApplyShownAsync(Context(HealthCheckIds.QuorumLost));

            Assert.That(diagnosis.Blocker, Is.Null, "redémarrage par la carte proposé");
            await hardware.Received(1).PowerCycleAsync("dc1", "n3", AppUser.System, Arg.Any<CancellationToken>(), true);
        }

        async Task QuorumLost_WhenOffNodesCanBePoweredOn_ShouldPowerOnEachThroughTheServiceAndSayTheRisk()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Powerable());
            var fix = new QuorumLostFix(Inventory(Node("n1", true), Node("n2", false), Node("n3", false)), hardware, null!);
            var diagnosis = await fix.DiagnoseAsync(Context("dc-quorum"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.Null);
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("n2\nn3"));
            Assert.That(diagnosis.Cause, Does.Contain("fencing"));
            Assert.That(fix.IsSafeAuto, Is.False);
            await fix.ApplyShownAsync(Context("dc-quorum"));
            await hardware.Received(1).PowerOnAsync("dc1", "n2", AppUser.System, Arg.Any<CancellationToken>());
            await hardware.Received(1).PowerOnAsync("dc1", "n3", AppUser.System, Arg.Any<CancellationToken>());
        }

        void Plan_WhenTheBridgeGoesUp_ShouldRaiseBondSlavesThenBondThenBridge()
        {
            IReadOnlyList<HostInterface> interfaces =
            [
                new("vmbr1", "bridge", 1500, ["bond0"]), new("bond0", "bond", 1500, ["eno1", "eno2"]), new("eno1", "eth", 1500, []), new("eno2", "eth", 9000, [])
            ];
            var plan = QuorumFixRules.Plan(interfaces, "vmbr1", 9000);
            Assert.That(plan.RefusedPort, Is.Null);
            Assert.That(plan.Lines.Select(l => l.Iface), Is.EqualTo(new[] { "eno1", "bond0", "vmbr1" }));
            Assert.That(plan.Lines.All(l => l.Values.Single() is { Key: "mtu", Value: "9000" }), Is.True);
        }

        void Registry_WhenTheQuorumFixesAreRegistered_ShouldCoverTheirChecksAndNeverRunAlone()
        {
            IHealthFix[] fixes =
            [
                new QuorumLostFix(null!, null!, null!), new TwoNodesQDeviceFix(null!, null!, null!, null!, null!, null!, null!, null!), new QDeviceDownFix(null!, null!, null!, null!, null!), new MtuAlignFix(null!, null!, null!, null!, null!, null!)
            ];
            var registry = new HealthFixRegistry(fixes);
            foreach (var check in new[] { "dc-quorum", "quorum-two-nodes", "quorum-qdevice", "network-bridge-mtu", "network-port-mtu" })
                Assert.That(registry.Find(check), Is.Not.Null, check);
            Assert.That(fixes.Any(f => f.IsSafeAuto || f.IsDeletion), Is.False);
        }

        // ------------------------------------------------------------------ dc-quorum
        async Task QuorumLost_WhenAllNodesAreOn_ShouldOfferToRestartCorosyncOnEachNodeAndNeverPowerOn()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            var fix = new QuorumLostFix(Inventory(Node("n1", true), Node("n2", true)), hardware, null!);
            var diagnosis = await fix.DiagnoseAsync(Context("dc-quorum"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.Null);
            Assert.That(diagnosis.Gesture, Is.EqualTo(global::Entities.Resources.Messages.Sante_Fix_Quorum_Restart));
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("n1\nn2"));
            await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        }

        // Finding older than the state: the cluster is well again by the time of the click.
        async Task QuorumLost_WhenTheQuorumIsBack_ShouldNotRestartCorosyncOnEveryNode()
        {
            var client = DirectProxmox.Client(new ProxmoxConnection { DatacenterId = "dc1", DatacenterName = "DC", ApiUrl = "http://pve.test:8006", TokenId = "t@pve!x", TokenSecret = "s" },
                new HttpClient(new QuorateStub()) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
                new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
            var tuning = Substitute.For<INodeTuningService>();
            tuning.CorosyncLinkOutputsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<IReadOnlyList<NodeSummary>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<string, string>());
            var fix = new QuorumLostFix(Inventory(Node("n1", true), Node("n2", true)), Substitute.For<INodeHardwareService>(), null!, tuning, clients);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.QuorumLost), CancellationToken.None);

            Assert.That(diagnosis.Blocker, Is.Not.Null, "quorum revenu : rien à redémarrer");
            Assert.That(async () => await fix.ApplyAsync(Context(HealthCheckIds.QuorumLost), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
        }

        // Quorum already lost: a node is back when its corosync answers, not when the quorum is.
        async Task RestartOneByOneAsync_WhenEachCorosyncComesBackWithoutTheQuorum_ShouldGoOnToTheLastNode()
        {
            var calls = new List<string>();
            await QuorumLostFix.RestartOneByOneAsync(["n1", "n2", "n3"], n => { calls.Add(n); return Task.CompletedTask; }, _ => Task.FromResult<bool?>(true),
                () => Task.FromResult<bool?>(false), () => Task.CompletedTask);
            Assert.That(calls, Is.EqualTo(new[] { "n1", "n2", "n3" }));

            calls.Clear();
            await QuorumLostFix.RestartOneByOneAsync(["n1", "n2"], n => { calls.Add(n); return Task.CompletedTask; }, _ => Task.FromResult<bool?>(null),
                () => Task.FromResult<bool?>(null), () => Task.CompletedTask);
            Assert.That(calls, Is.EqualTo(new[] { "n1", "n2" }), "links not readable: the restart, successful, is enough");
        }

        async Task RestartOneByOneAsync_WhenACorosyncDoesNotComeBack_ShouldStopThereAndNameTheNode()
        {
            var calls = new List<string>();
            await Assert.ThatAsync(() => QuorumLostFix.RestartOneByOneAsync(["n1", "n2", "n3"], n => { calls.Add(n); return Task.CompletedTask; },
                n => Task.FromResult<bool?>(n != "n2"), () => Task.FromResult<bool?>(false), () => Task.CompletedTask),
                Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>().With.Message.Contains("n2"));
            Assert.That(calls, Is.EqualTo(new[] { "n1", "n2" }));
        }

        async Task RestartOneByOneAsync_WhenTheQuorumComesBackLate_ShouldWaitForItAndLeaveTheOthersAlone()
        {
            var calls = new List<string>();
            var reads = 0;
            await QuorumLostFix.RestartOneByOneAsync(["n1", "n2"], n => { calls.Add(n); return Task.CompletedTask; }, _ => Task.FromResult<bool?>(reads > 0),
                () => Task.FromResult<bool?>(++reads >= 2), () => { reads++; return Task.CompletedTask; });
            Assert.That(calls, Is.EqualTo(new[] { "n1" }));
        }

        async Task QuorumLost_WhenAnOffNodeHasNoIpmi_ShouldBlockAndNeverPowerOn()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n2", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto());
            var fix = new QuorumLostFix(Inventory(Node("n1", true), Node("n2", false)), hardware, null!);
            Assert.That((await fix.DiagnoseAsync(Context("dc-quorum"), CancellationToken.None)).Blocker, Does.Contain("n2"));
            Assert.That(async () => await fix.ApplyAsync(Context("dc-quorum"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        }

        void Plan_WhenASmallerPortIsAVlan_ShouldRaiseItsParentThenTheVlanThenTheBridge()
        {
            IReadOnlyList<HostInterface> interfaces = [new("vmbr1", "bridge", 1500, ["eno1.10"]), new("eno1.10", "vlan", 1500, ["eno1"]), new("eno1", "eth", 1500, [])];
            var plan = QuorumFixRules.Plan(interfaces, "vmbr1", 9000);
            Assert.That(plan.RefusedPort, Is.Null);
            Assert.That(plan.Lines.Select(l => l.Iface), Is.EqualTo(new[] { "eno1", "eno1.10", "vmbr1" }));
            IReadOnlyList<HostInterface> ovs = [new("vmbr1", "bridge", 1500, ["port1"]), new("port1", "OVSPort", 1500, [])];
            Assert.That(QuorumFixRules.Plan(ovs, "vmbr1", 9000).RefusedPort, Is.EqualTo("port1"), "un port OVS plus petit reste refusé");
        }

        // ------------------------------------------------------------------ QDevice
        Task QDeviceHost_WhenNodeKeysAreRead_ShouldPassOnlyValidKeysToTheHost()
        {
            const string key = "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABAQC0123456789abcdef";
            Assert.That(NodeSshRules.RootPublicKey($"pubkey={key} root@pve-1"), Is.EqualTo(key), "commentaire retiré");
            Assert.That(NodeSshRules.RootPublicKey("pubkey=ssh-rsa AAAA;id"), Is.Null);
            Assert.That(NodeSshRules.QnetdInstallArgument([key, key]), Is.EqualTo("ssh-rsa:AAAAB3NzaC1yc2EAAAADAQABAAABAQC0123456789abcdef"), "doublon retiré");
            Assert.That(NodeSshRules.QnetdInstallArgument([key + " x"]), Is.Null, "jamais de commentaire vers le script");
            Assert.That(NodeSshRules.QnetdInstallArgument([]), Is.Null);
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.RootPubkey), Is.False);
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.QnetdInstall), Is.True);
            return Task.CompletedTask;
        }

        void Applied_WhenTheNetworkIsReadBack_ShouldCheckEachPlannedInterface()
        {
            var lines = QuorumFixRules.Plan([new("vmbr1", "bridge", 1500, ["eno1"]), new("eno1", "eth", 1500, [])], "vmbr1", 9000).Lines;
            Assert.That(QuorumFixRules.Applied([new("vmbr1", "bridge", 9000, ["eno1"]), new("eno1", "eth", 9000, [])], lines, 9000), Is.True);
            Assert.That(QuorumFixRules.Applied([new("vmbr1", "bridge", 9000, ["eno1"]), new("eno1", "eth", 1500, [])], lines, 9000), Is.False);
            Assert.That(QuorumFixRules.Applied([], lines, 9000), Is.False);
        }

        void PortSubject_WhenWellFormedOrNot_ShouldSplitOrRefuse()
        {
            Assert.That(QuorumFixRules.PortSubject("n1/vmbr1/eno1"), Is.EqualTo(("n1", "vmbr1", "eno1")));
            Assert.That(QuorumFixRules.PortSubject("n1/vmbr1"), Is.Null);
            Assert.That(QuorumFixRules.PortSubject(null), Is.Null);
        }

        void Plan_WhenNothingDiffersOrTheInterfaceIsMissing_ShouldGiveNoLine()
        {
            IReadOnlyList<HostInterface> interfaces = [new("vmbr1", "bridge", 9000, ["eno1"]), new("eno1", "eth", 9000, [])];
            Assert.That(QuorumFixRules.Plan(interfaces, "vmbr1", 9000).Lines, Is.Empty);
            Assert.That(QuorumFixRules.Plan(interfaces, "vmbr9", 9000).Lines, Is.Empty);
        }

        void Plan_WhenTheBridgeGoesDown_ShouldLeaveTheLargerPortsAlone()
        {
            IReadOnlyList<HostInterface> interfaces = [new("vmbr1", "bridge", 9000, ["eno1"]), new("eno1", "eth", 9000, [])];
            Assert.That(QuorumFixRules.Plan(interfaces, "vmbr1", 1500).Lines.Select(l => l.Iface), Is.EqualTo(new[] { "vmbr1" }));
        }

        // ------------------------------------------------------------------ pure core (MTU)
        void TargetMtu_WhenMostNodesAgree_ShouldPickTheirMtu() =>
            Assert.That(QuorumFixRules.TargetMtu(new Dictionary<int, IReadOnlyList<string>> { [1500] = ["a"], [9000] = ["b", "c"] }), Is.EqualTo(9000));

        void TargetMtu_WhenTied_ShouldPickTheLargest() =>
            Assert.That(QuorumFixRules.TargetMtu(new Dictionary<int, IReadOnlyList<string>> { [9000] = ["a"], [1500] = ["b"] }), Is.EqualTo(9000));
    }

    /// <summary>Counted network trials (the interface is internal: no NSubstitute substitute), never reachable.</summary>
    private sealed class CountingReach : INodeReachability
    {
        public int Connects { get; private set; }

        public Task<ReachResult> PingAsync(string host, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(false));

        public Task<ReachResult> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
        {
            Connects++;
            return Task.FromResult(new ReachResult(false));
        }
    }

    /// <summary>Fake Proxmox: "cluster/config/nodes" in the real format, three nodes.</summary>
    private sealed class NodesStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"name":"n1","nodeid":"1"},{"name":"n2","nodeid":"2"},{"name":"n3","nodeid":"3"}]}""")
            });
    }

    /// <summary>Fake Proxmox: two nodes, quorum held.</summary>
    private sealed class QuorateStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("cluster/status", StringComparison.Ordinal)
                    ? """{"data":[{"type":"cluster","id":"cluster","name":"c","quorate":1,"nodes":2},{"type":"node","id":"node/n1","name":"n1","online":1}]}"""
                    : """{"data":[{"name":"n1","nodeid":"1"},{"name":"n2","nodeid":"2"}]}""")
            });
    }

    /// <summary>Fake Proxmox: "cluster/config/qdevice" in the real format, QDevice disconnected.</summary>
    private sealed class QDeviceStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":{"QNetd host":"10.0.0.9","State":"Disconnected"}}""")
            });
    }

    [Test]
    public async Task QuorumLost_WhenTheOffNodeIsInMaintenance_ShouldNotPowerItOn()
    {
        var hardware = Substitute.For<INodeHardwareService>();
        hardware.GetAsync("dc1", "n2", Arg.Any<CancellationToken>()).Returns(Powerable() with { Maintenance = "Maintenance de n2 : arrêter" });
        hardware.GetAsync("dc1", "n3", Arg.Any<CancellationToken>()).Returns(Powerable());
        var fix = new QuorumLostFix(Inventory(Node("n1", true), Node("n2", false), Node("n3", false)), hardware, null!);

        var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.QuorumLost), CancellationToken.None);
        await fix.ApplyShownAsync(Context(HealthCheckIds.QuorumLost));

        Assert.Multiple(() =>
        {
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("n3"));
            Assert.That(diagnosis.Cause, Does.Contain("Maintenance de n2 : arrêter"), "la maintenance est nommée");
        });
        await hardware.DidNotReceive().PowerOnAsync("dc1", "n2", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        await hardware.Received(1).PowerOnAsync("dc1", "n3", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }
}
