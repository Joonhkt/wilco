using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>IPsec tunnels read on a firewall: pfSense REST API, Stormshield API, swanctl, ipsec statusall, allowed SSH commands.</summary>
[TestFixture]
public sealed class FirewallParsersTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const string Phase1s = """
                                   {"code":200,"status":"ok","response_id":"SUCCESS","message":"","data":[
                                     {"id":0,"ikeid":1,"disabled":false,"descr":"Paris","remote_gateway":"198.51.100.10"},
                                     {"id":1,"ikeid":2,"disabled":false,"descr":"Metz","remote_gateway":"198.51.100.30"},
                                     {"id":2,"ikeid":4,"disabled":true,"descr":"Lille","remote_gateway":"203.0.113.90"}]}
                                   """;

    private const string Phase2s = """
                                   {"code":200,"status":"ok","data":[
                                     {"id":0,"ikeid":1,"disabled":false,"descr":"LAN Paris","localid_type":"network","localid_address":"172.22.0.0","localid_netbits":24,"remoteid_type":"network","remoteid_address":"10.0.100.0","remoteid_netbits":24},
                                     {"id":1,"ikeid":2,"disabled":false,"localid_type":"lan","remoteid_type":"address","remoteid_address":"172.23.0.5"}]}
                                   """;

    private const string Sas = """
                               {"code":200,"status":"ok","data":[
                                 {"con_id":"con1","state":"ESTABLISHED","local_host":"198.51.100.20","remote_host":"198.51.100.10","established":"3600","child_sas":[
                                   {"name":"con1","state":"INSTALLED","bytes_in":"1000","bytes_out":2000,"use_in":4,"use_out":"2","local_ts":["172.22.0.0/24"],"remote_ts":["10.0.100.0/24"]}]},
                                 {"con_id":"con9","state":"CONNECTING","remote_host":"192.0.2.9","child_sas":[]}]}
                               """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Swanctl_WhenSasAndConnectionsAreRead_ShouldGiveStatesNetworksBytesAndConfiguredOnes", Swanctl_WhenSasAndConnectionsAreRead_ShouldGiveStatesNetworksBytesAndConfiguredOnes),
            ("PfSense_WhenPhasesAndSasAreRead_ShouldMergeThemByIkeId", PfSense_WhenPhasesAndSasAreRead_ShouldMergeThemByIkeId),
            ("IpsecStatusAll_WhenConnectionsAndSasAreListed_ShouldGiveEachTunnelOnce", IpsecStatusAll_WhenConnectionsAndSasAreListed_ShouldGiveEachTunnelOnce),
            ("Stormshield_WhenPoliciesAndSasAreRead_ShouldGiveOneTunnelPerRemoteGateway", Stormshield_WhenPoliciesAndSasAreRead_ShouldGiveOneTunnelPerRemoteGateway),
            ("FirewallCommands_ShouldOnlyAllowFixedReadOnlyCommands", FirewallCommands_ShouldOnlyAllowFixedReadOnlyCommands),
            ("StormshieldStatus_WhenServerdRefuses_ShouldGiveItsMessage", StormshieldStatus_WhenServerdRefuses_ShouldGiveItsMessage),
            ("PfSense_WhenIkeIsUpButNoChildIsInstalled_ShouldSayConnecting", PfSense_WhenIkeIsUpButNoChildIsInstalled_ShouldSayConnecting),
            ("Swanctl_WhenNothingIsUp_ShouldGiveNoTunnelWithoutConfiguration", Swanctl_WhenNothingIsUp_ShouldGiveNoTunnelWithoutConfiguration));

        void Swanctl_WhenSasAndConnectionsAreRead_ShouldGiveStatesNetworksBytesAndConfiguredOnes()
        {
            var tunnels = FirewallParsers.Swanctl(ListSas, ListConns);

            var acme = tunnels.Single(t => t.Name == "client-acme");
            var paris = tunnels.Single(t => t.Name == "metz-paris");
            var lyon = tunnels.Single(t => t.Name == "metz-lyon");
            Assert.Multiple(() =>
            {
                Assert.That(acme is { State: TunnelState.Up, LocalAddress: "198.51.100.30", RemoteAddress: "192.0.2.50", EstablishedSeconds: 3600, BytesIn: 48213, BytesOut: 1203411, IdleSeconds: 1 },
                    Is.True);
                Assert.That(acme.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "192.168.50.0/24", "192.168.51.0/24" }));
                Assert.That(paris is { State: TunnelState.Connecting, RemoteAddress: "198.51.100.10" }, Is.True);
                Assert.That(paris.Children.Single().LocalNetworks, Is.EqualTo(new[] { "172.23.0.0/24" }), "réseaux repris de la configuration");
                Assert.That(lyon is { State: TunnelState.Down, RemoteAddress: "198.51.100.20" }, Is.True, "configuré sans SA");
                Assert.That(lyon.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "172.22.0.0/24" }));
            });
        }

        void PfSense_WhenPhasesAndSasAreRead_ShouldMergeThemByIkeId()
        {
            var tunnels = FirewallParsers.PfSense(Json(Phase1s), Json(Phase2s), Json(Sas));

            var paris = tunnels.Single(t => t.Name == "con1");
            var metz = tunnels.Single(t => t.Name == "con2");
            Assert.Multiple(() =>
            {
                Assert.That(tunnels.Select(t => t.Name), Is.EquivalentTo(new[] { "con1", "con2", "con9" }), "phase 1 désactivée ignorée, SA inconnue gardée");
                Assert.That(paris is { Description: "Paris", State: TunnelState.Up, BytesIn: 1000, BytesOut: 2000, IdleSeconds: 2, EstablishedSeconds: 3600 }, Is.True);
                Assert.That(paris.Children.Single().LocalNetworks, Is.EqualTo(new[] { "172.22.0.0/24" }));
                Assert.That(paris.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "10.0.100.0/24" }));
                Assert.That(metz is { State: TunnelState.Down, RemoteAddress: "198.51.100.30" }, Is.True, "configuré sans SA : non établi");
                Assert.That(metz.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "172.23.0.5/32" }));
                Assert.That(tunnels.Single(t => t.Name == "con9").State, Is.EqualTo(TunnelState.Connecting));
            });
        }

        void IpsecStatusAll_WhenConnectionsAndSasAreListed_ShouldGiveEachTunnelOnce()
        {
            var tunnels = FirewallParsers.IpsecStatusAll(StatusAll);

            var acme = tunnels.Single(t => t.Name == "client-acme");
            var paris = tunnels.Single(t => t.Name == "metz-paris");
            Assert.Multiple(() =>
            {
                Assert.That(tunnels, Has.Count.EqualTo(2));
                Assert.That(acme is { State: TunnelState.Up, RemoteAddress: "192.0.2.50", EstablishedSeconds: 3600, BytesIn: 48213, BytesOut: 1203411, IdleSeconds: 2 }, Is.True);
                Assert.That(acme.Children, Has.Count.EqualTo(1), "la SA installée remplace la ligne de configuration");
                Assert.That(acme.Children[0] is { Name: "client-acme", State: TunnelState.Up }, Is.True);
                Assert.That(acme.Children[0].RemoteNetworks, Is.EqualTo(new[] { "192.168.50.0/24" }));
                Assert.That(paris is { State: TunnelState.Connecting, RemoteAddress: "198.51.100.10" }, Is.True);
                Assert.That(paris.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "10.0.100.0/24" }));
            });
        }

        void Stormshield_WhenPoliciesAndSasAreRead_ShouldGiveOneTunnelPerRemoteGateway()
        {
            var tunnels = FirewallParsers.Stormshield(Spd, Sa);

            var paris = tunnels.Single(t => t.RemoteAddress == "198.51.100.10");
            var lyon = tunnels.Single(t => t.RemoteAddress == "198.51.100.20");
            Assert.Multiple(() =>
            {
                Assert.That(tunnels, Has.Count.EqualTo(2), "politiques entrantes et hors IPsec ignorées");
                Assert.That(paris is { Name: "Paris", State: TunnelState.Up, BytesOut: 101552, BytesIn: 282280, LocalAddress: "198.51.100.40" }, Is.True);
                Assert.That(paris.Children.Single().LocalNetworks, Is.EqualTo(new[] { "172.24.0.0/24" }));
                Assert.That(paris.Children.Single().RemoteNetworks, Is.EqualTo(new[] { "10.0.100.0/24" }));
                Assert.That(lyon.State, Is.EqualTo(TunnelState.Down), "aucune SA : non établi");
            });
        }

        void FirewallCommands_ShouldOnlyAllowFixedReadOnlyCommands()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirewallCommands.IsAllowed("swanctl --list-sas"), Is.True);
                Assert.That(FirewallCommands.IsAllowed("sudo -n ipsec statusall"), Is.True);
                Assert.That(FirewallCommands.IsAllowed("swanctl --terminate --ike metz-paris"), Is.False);
                Assert.That(FirewallCommands.IsAllowed("ipsec statusall; reboot"), Is.False);
                Assert.That(FirewallCommands.All.All(c => !c.Contains(';', StringComparison.Ordinal) && !c.Contains('|', StringComparison.Ordinal)), Is.True);
                Assert.That(FirewallCommands.Refused(1, "connecting to 'unix:///var/run/charon.vici' failed: Permission denied"), Is.True);
                Assert.That(FirewallCommands.Refused(0, ""), Is.False, "aucun tunnel : une réponse, pas un refus");
            });
        }

        void StormshieldStatus_WhenServerdRefuses_ShouldGiveItsMessage()
        {
            const string refused = """<?xml version="1.0"?><nws code="100" msg="OK"><serverd ret="200" code="00500100" msg="Unknown command"></serverd></nws>""";

            Assert.Multiple(() =>
            {
                Assert.That(FirewallParsers.StormshieldStatus(Sa), Is.EqualTo((true, (string?)null)));
                Assert.That(FirewallParsers.StormshieldStatus(refused), Is.EqualTo((false, (string?)"Unknown command")));
            });
        }

        void PfSense_WhenIkeIsUpButNoChildIsInstalled_ShouldSayConnecting()
        {
            const string sas = """{"data":[{"con_id":"con1","state":"ESTABLISHED","child_sas":[{"state":"INSTALLING","local_ts":["172.22.0.0/24"],"remote_ts":["10.0.100.0/24"]}]}]}""";

            var tunnel = FirewallParsers.PfSense(Json(Phase1s), Json(Phase2s), Json(sas)).Single(t => t.Name == "con1");

            Assert.That(tunnel.State, Is.EqualTo(TunnelState.Connecting));
        }

        void Swanctl_WhenNothingIsUp_ShouldGiveNoTunnelWithoutConfiguration()
        {
            Assert.That(FirewallParsers.Swanctl("", null), Is.Empty);
        }
    }

    private const string Spd = """
                               <?xml version="1.0"?><nws code="100" msg="OK"><serverd ret="101" code="00a01000" msg="Begin"><data format="section_line"><section title="Result">
                               <line><key name="src" value="172.24.0.0"/><key name="srcmask" value="24"/><key name="dst" value="10.0.100.0"/><key name="dstmask" value="24"/><key name="dir" value="out"/><key name="policy" value="ipsec"/><key name="srcgw" value="198.51.100.40"/><key name="dstgw" value="198.51.100.10"/><key name="dstgwname" value="Paris"/></line>
                               <line><key name="src" value="10.0.100.0"/><key name="srcmask" value="24"/><key name="dst" value="172.24.0.0"/><key name="dstmask" value="24"/><key name="dir" value="in"/><key name="policy" value="ipsec"/><key name="srcgw" value="198.51.100.10"/><key name="dstgw" value="198.51.100.40"/></line>
                               <line><key name="src" value="172.24.0.0"/><key name="srcmask" value="24"/><key name="dst" value="172.22.0.0"/><key name="dstmask" value="24"/><key name="dir" value="out"/><key name="policy" value="ipsec"/><key name="srcgw" value="198.51.100.40"/><key name="dstgw" value="198.51.100.20"/></line>
                               <line><key name="src" value="127.0.0.0"/><key name="srcmask" value="8"/><key name="dir" value="in"/><key name="policy" value="none"/></line>
                               </section></data></serverd><serverd ret="100" code="00a00100" msg="Ok"></serverd></nws>
                               """;

    private const string Sa = """
                              <?xml version="1.0"?><nws code="100" msg="OK"><serverd ret="101" code="00a01000" msg="Begin"><data format="section_line"><section title="Result">
                              <line><key name="src" value="198.51.100.40"/><key name="dst" value="198.51.100.10"/><key name="state" value="mature"/><key name="bytes" value="101552"/></line>
                              <line><key name="src" value="198.51.100.10"/><key name="dst" value="198.51.100.40"/><key name="state" value="mature"/><key name="bytes" value="282280"/></line>
                              </section></data></serverd><serverd ret="100" code="00a00100" msg="Ok"></serverd></nws>
                              """;

    private const string ListSas = """
                                   metz-paris: #3, CONNECTING, IKEv2, 4f1c0b9a2d3e5f60_i* 0000000000000000_r
                                     local  '198.51.100.30' @ 198.51.100.30[500]
                                     remote '%any' @ 198.51.100.10[500]
                                     establishing...
                                   client-acme: #7, ESTABLISHED, IKEv2, 1a2b3c4d5e6f7a8b_i 8b7a6f5e4d3c2b1a_r*
                                     local  'fw-metz' @ 198.51.100.30[4500]
                                     remote 'acme-gw' @ 192.0.2.50[4500]
                                     AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
                                     established 3600s ago, rekeying in 10234s
                                     acme-lan: #12, reqid 3, INSTALLED, TUNNEL, ESP:AES_GCM_16-256
                                       installed 1200s ago, rekeying in 2056s, expires in 2760s
                                       in  c3a1b2d4,  48213 bytes,   512 packets,     2s ago
                                       out c9e8f7a6, 1203411 bytes,  1290 packets,     1s ago
                                       local  172.23.200.0/24
                                       remote 192.168.50.0/24 192.168.51.0/24
                                   """;

    private const string ListConns = """
                                     metz-paris: IKEv2, no reauthentication, rekeying every 14400s
                                       local:  198.51.100.30
                                       remote: 198.51.100.10
                                       local pre-shared key authentication:
                                         id: 198.51.100.30
                                       metz-paris-lan: TUNNEL, rekeying every 3600s
                                         local:  172.23.0.0/24
                                         remote: 10.0.100.0/24
                                     metz-lyon: IKEv2, no reauthentication, rekeying every 14400s
                                       local:  198.51.100.30
                                       remote: 198.51.100.20
                                       metz-lyon-lan: TUNNEL, rekeying every 3600s
                                         local:  172.23.0.0/24
                                         remote: 172.22.0.0/24
                                     """;

    private const string StatusAll = """
                                     Status of IKE charon daemon (strongSwan 5.9.8, Linux 6.1.0-18-amd64, x86_64):
                                       uptime: 12 days, since Sep 24 10:12:44 2026
                                     Connections:
                                        metz-paris:  198.51.100.30...198.51.100.10  IKEv2, dpddelay=30s
                                        metz-paris:   local:  [198.51.100.30] uses pre-shared key authentication
                                        metz-paris:   child:  172.23.0.0/24 === 10.0.100.0/24 TUNNEL, dpdaction=restart
                                      client-acme:  198.51.100.30...192.0.2.50  IKEv2
                                      client-acme:   child:  172.23.200.0/24 === 192.168.50.0/24 TUNNEL
                                     Security Associations (1 up, 1 connecting):
                                        metz-paris[1]: CONNECTING, 198.51.100.30[%any]...198.51.100.10[%any]
                                      client-acme[4]: ESTABLISHED 60 minutes ago, 198.51.100.30[fw-metz]...192.0.2.50[acme-gw]
                                      client-acme[4]: IKEv2 SPIs: 1a2b3c4d5e6f7a8b_i 8b7a6f5e4d3c2b1a_r*, pre-shared key reauthentication in 2 hours
                                      client-acme{12}:  INSTALLED, TUNNEL, reqid 3, ESP SPIs: c3a1b2d4_i c9e8f7a6_o
                                      client-acme{12}:  AES_GCM_16_256, 48213 bytes_i (512 pkts, 2s ago), 1203411 bytes_o (1290 pkts, 1s ago), rekeying in 34 minutes
                                      client-acme{12}:   172.23.200.0/24 === 192.168.50.0/24
                                     """;
}
