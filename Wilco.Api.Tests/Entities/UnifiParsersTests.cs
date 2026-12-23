using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>UniFi controller: site, devices, clients and their port, networks, site-to-site VPNs configured and read.</summary>
[TestFixture]
public sealed class UnifiParsersTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Vpns_ShouldMergeTheLiveStateIntoTheConfiguredTunnels", Vpns_ShouldMergeTheLiveStateIntoTheConfiguredTunnels),
            ("Devices_ShouldReadStateVersionAndKindFromFeaturesOrModel", Devices_ShouldReadStateVersionAndKindFromFeaturesOrModel),
            ("WithPorts_ShouldAddTheSwitchPortOfWiredClientsAndKeepClassicOnlyOnes", WithPorts_ShouldAddTheSwitchPortOfWiredClientsAndKeepClassicOnlyOnes),
            ("VpnState_ShouldTranslateUnifiStates", VpnState_ShouldTranslateUnifiStates),
            ("Site_WhenTheReferenceOrNameIsGiven_ShouldGiveItsIdAndReference", Site_WhenTheReferenceOrNameIsGiven_ShouldGiveItsIdAndReference),
            ("Networks_ShouldKeepLanNetworksWithTheGatewayAddress", Networks_ShouldKeepLanNetworksWithTheGatewayAddress));

        void Vpns_ShouldMergeTheLiveStateIntoTheConfiguredTunnels()
        {
            var configured = UnifiParsers.ConfiguredVpns(Json(Networkconf));
            var live = Json("""
                            {"data":[{"id":"v1","name":"Paris ⇄ Lyon","status":"CONNECTED","remoteHost":"198.51.100.20","localNetworks":["10.0.100.0/24"],"uptimeSeconds":86000},
                                     {"id":"v2","name":"Paris ⇄ Metz","status":"DISCONNECTED","remoteHost":"198.51.100.30"}]}
                            """);

            var vpns = UnifiParsers.Vpns(live, configured);

            var lyon = vpns.Single(v => v.Name == "Paris ⇄ Lyon");
            Assert.Multiple(() =>
            {
                Assert.That(configured.Select(v => v.State), Is.EqualTo(new[] { TunnelState.Unknown, TunnelState.Unknown, TunnelState.Down }));
                Assert.That(lyon is { State: TunnelState.Up, EstablishedSeconds: 86000 }, Is.True);
                Assert.That(lyon.Children.Single().LocalNetworks, Is.EqualTo(new[] { "10.0.100.0/24" }));
                Assert.That(lyon.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "172.22.0.0/24" }), "réseaux distants repris de la configuration");
                Assert.That(vpns.Single(v => v.Name == "Paris ⇄ Metz").State, Is.EqualTo(TunnelState.Down));
                Assert.That(vpns.Single(v => v.Name == "Ancien").State, Is.EqualTo(TunnelState.Down), "désactivé");
            });
        }

        void Devices_ShouldReadStateVersionAndKindFromFeaturesOrModel()
        {
            var page = Json("""
                            {"offset":0,"limit":200,"count":4,"totalCount":4,"data":[
                              {"id":"1","name":"udm","model":"UDM Pro","macAddress":"74:AC:B9:10:00:01","ipAddress":"10.0.100.1","state":"ONLINE","firmwareVersion":"4.1.13","features":["switching","gateway"]},
                              {"id":"2","name":"usw","model":"USW Pro 24 PoE","ipAddress":"10.0.100.2","state":"ONLINE","features":["switching"]},
                              {"id":"3","name":"ap","model":"U6 Pro","ipAddress":"10.0.100.4","state":"OFFLINE"},
                              {"id":"4","model":"UXG Lite","state":"UPDATING"}]}
                            """);

            var devices = UnifiParsers.Devices(page);

            Assert.Multiple(() =>
            {
                Assert.That(devices.Select(d => d.Kind), Is.EqualTo(new[] { UnifiDeviceKind.Gateway, UnifiDeviceKind.Switch, UnifiDeviceKind.AccessPoint, UnifiDeviceKind.Gateway }));
                Assert.That(devices[0] is { Online: true, Version: "4.1.13", Mac: "74:ac:b9:10:00:01", Ip: "10.0.100.1" }, Is.True);
                Assert.That(devices[2].Online, Is.False);
                Assert.That(devices[3] is { Name: "UXG Lite", Online: false, State: "UPDATING" }, Is.True);
                Assert.That(UnifiParsers.Page(page), Is.EqualTo((4, 4)));
            });
        }

        void WithPorts_ShouldAddTheSwitchPortOfWiredClientsAndKeepClassicOnlyOnes()
        {
            var clients = UnifiParsers.Clients(Json("""
                                                    {"data":[{"type":"WIRED","name":"pve-01","ipAddress":"10.0.100.11","macAddress":"BC:24:11:AA:00:11","uplinkDeviceId":"2"},
                                                             {"type":"WIRELESS","name":"pc","ipAddress":"10.0.100.161","macAddress":"3c:22:fb:0d:41:9e","uplinkDeviceId":"3"}]}
                                                    """));
            var classic = Json("""
                               {"meta":{"rc":"ok"},"data":[{"mac":"bc:24:11:aa:00:11","ip":"10.0.100.11","is_wired":true,"sw_mac":"74:ac:b9:10:00:02","sw_port":3},
                                                           {"mac":"00:1b:a9:42:17:0c","ip":"10.0.100.150","hostname":"imprimante","is_wired":true,"sw_mac":"74:ac:b9:10:00:02","sw_port":12}]}
                               """);

            var merged = UnifiParsers.WithPorts(clients, classic);

            Assert.Multiple(() =>
            {
                Assert.That(merged, Has.Count.EqualTo(3));
                Assert.That(merged[0] is { Mac: "bc:24:11:aa:00:11", Port: 3, UplinkDeviceId: "2", UplinkMac: "74:ac:b9:10:00:02", Wired: true }, Is.True);
                Assert.That(merged[1] is { Wired: false, Port: null }, Is.True);
                Assert.That(merged[2] is { Name: "imprimante", Port: 12 }, Is.True);
            });
        }

        void VpnState_ShouldTranslateUnifiStates()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UnifiParsers.VpnState("connected"), Is.EqualTo(TunnelState.Up));
                Assert.That(UnifiParsers.VpnState("CONNECTING"), Is.EqualTo(TunnelState.Connecting));
                Assert.That(UnifiParsers.VpnState("DISCONNECTED"), Is.EqualTo(TunnelState.Down));
                Assert.That(UnifiParsers.VpnState(null), Is.EqualTo(TunnelState.Unknown));
            });
        }

        void Site_WhenTheReferenceOrNameIsGiven_ShouldGiveItsIdAndReference()
        {
            var sites = Json("""{"offset":0,"limit":25,"count":2,"totalCount":2,"data":[{"id":"aaa","internalReference":"default","name":"Default"},{"id":"bbb","internalReference":"k3x9","name":"Lyon"}]}""");

            Assert.Multiple(() =>
            {
                Assert.That(UnifiParsers.Site(sites, "default"), Is.EqualTo(("aaa", "default")));
                Assert.That(UnifiParsers.Site(sites, "lyon"), Is.EqualTo(("bbb", "k3x9")));
                Assert.That(UnifiParsers.Site(sites, "absent"), Is.Null);
            });
        }

        void Networks_ShouldKeepLanNetworksWithTheGatewayAddress()
        {
            var networks = UnifiParsers.Networks(Json(Networkconf));

            Assert.Multiple(() =>
            {
                Assert.That(networks.Select(n => n.Subnet), Is.EqualTo(new[] { "10.0.100.1/24", "10.0.120.1/24" }));
                Assert.That(networks[1].Vlan, Is.EqualTo(20));
            });
        }
    }

    private const string Networkconf = """
                                       {"meta":{"rc":"ok"},"data":[
                                         {"_id":"n1","name":"LAN","purpose":"corporate","ip_subnet":"10.0.100.1/24","enabled":true},
                                         {"_id":"n2","name":"dmz","purpose":"corporate","ip_subnet":"10.0.120.1/24","vlan_enabled":true,"vlan":20},
                                         {"_id":"n3","name":"WAN","purpose":"wan"},
                                         {"_id":"v1","name":"Paris ⇄ Lyon","purpose":"site-vpn","enabled":true,"ipsec_peer_ip":"198.51.100.20","remote_vpn_subnets":["172.22.0.0/24"]},
                                         {"_id":"v2","name":"Paris ⇄ Metz","purpose":"site-vpn","enabled":true,"ipsec_peer_ip":"198.51.100.30","remote_vpn_subnets":["172.23.0.0/24"]},
                                         {"_id":"v3","name":"Ancien","purpose":"site-vpn","enabled":false,"ipsec_peer_ip":"203.0.113.90","remote_vpn_subnets":["172.20.0.0/24"]}]}
                                       """;
}
