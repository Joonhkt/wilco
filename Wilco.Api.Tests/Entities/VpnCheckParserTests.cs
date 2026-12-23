using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VPN check of a client: output of swanctl --list-sas then of the ping, as Ansible shows it in the Semaphore log.</summary>
[TestFixture]
public sealed class VpnCheckParserTests
{
    private static readonly string[] _Established =
    [
        "acme-ipsec: #12, ESTABLISHED, IKEv2, 1a2b3c4d5e6f7a8b_i* 9c8d7e6f5a4b3c2d_r",
        "  local  'fw-metz-01' @ 203.0.113.2[4500]",
        "  remote '198.51.100.100' @ 198.51.100.100[4500]",
        "  AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048",
        "  established 2655s ago, rekeying in 11291s",
        "  acme-net: #34, reqid 3, INSTALLED, TUNNEL, ESP:AES_CBC-256/HMAC_SHA2_256_128",
        "    installed 1255s ago, rekeying in 2003s, expires in 2345s",
        "    local  172.17.0.0/24",
        "    remote 10.40.0.0/24 10.41.0.0/24"
    ];

    private static IEnumerable<string> Ping(int received) =>
    [
        "PING 10.40.0.10 (10.40.0.10) 56(84) bytes of data.",
        "64 bytes from 10.40.0.10: icmp_seq=1 ttl=63 time=12.1 ms",
        "--- 10.40.0.10 ping statistics ---",
        $"4 packets transmitted, {received} received, {(4 - received) * 25}% packet loss, time 3004ms",
        "rtt min/avg/max/mdev = 11.9/12.3/12.8/0.3 ms"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenTunnelIsEstablishedAndPingAnswers_ShouldBeUp", Parse_WhenTunnelIsEstablishedAndPingAnswers_ShouldBeUp),
            ("Parse_WhenIkeIsConnectingOrChildNotInstalled_ShouldBeTunnelDown", Parse_WhenIkeIsConnectingOrChildNotInstalled_ShouldBeTunnelDown),
            ("Parse_WhenBsdPingOutput_ShouldReadStatsAndAverage", Parse_WhenBsdPingOutput_ShouldReadStatsAndAverage),
            ("Parse_WhenNoPingAnswers_ShouldBeCritical", Parse_WhenNoPingAnswers_ShouldBeCritical),
            ("Parse_WhenLinesAreAnsibleJsonStrings_ShouldReadThemLikeRawOutput", Parse_WhenLinesAreAnsibleJsonStrings_ShouldReadThemLikeRawOutput),
            ("Parse_WhenTaskFailedWithoutAnyTunnel_ShouldBeFailed", Parse_WhenTaskFailedWithoutAnyTunnel_ShouldBeFailed),
            ("Parse_WhenSeveralConnections_ShouldPickTheOneOfTheClient", Parse_WhenSeveralConnections_ShouldPickTheOneOfTheClient),
            ("Parse_WhenPingIsPartlyLost_ShouldWarn", Parse_WhenPingIsPartlyLost_ShouldWarn),
            ("Parse_WhenSwanctlListsNothingAndTaskSucceeded_ShouldBeTunnelDown", Parse_WhenSwanctlListsNothingAndTaskSucceeded_ShouldBeTunnelDown));

        void Parse_WhenTunnelIsEstablishedAndPingAnswers_ShouldBeUp()
        {
            var vpn = VpnCheckParser.Parse([.. _Established, .. Ping(4)], "acme", taskSucceeded: true);

            Assert.Multiple(() =>
            {
                Assert.That(vpn.State, Is.EqualTo(ClientVpnState.Up));
                Assert.That(vpn.Level, Is.EqualTo(ClientCheckLevel.Ok));
                Assert.That(vpn.Tunnel, Is.EqualTo("acme-ipsec"));
                Assert.That(vpn.TunnelState, Is.EqualTo("ESTABLISHED"));
                Assert.That(vpn.Peer, Is.EqualTo("198.51.100.100"));
                Assert.That(vpn.EstablishedSeconds, Is.EqualTo(2655));
                Assert.That(vpn.RemoteNetworks, Is.EqualTo(new[] { "10.40.0.0/24", "10.41.0.0/24" }));
                Assert.That(vpn.PingTarget, Is.EqualTo("10.40.0.10"));
                Assert.That((vpn.PingSent, vpn.PingReceived), Is.EqualTo((4, 4)));
                Assert.That(vpn.PingAverageMs, Is.EqualTo(12.3).Within(0.001));
            });
        }

        void Parse_WhenIkeIsConnectingOrChildNotInstalled_ShouldBeTunnelDown()
        {
            var connecting = VpnCheckParser.Parse(["acme-ipsec: #12, CONNECTING, IKEv2, 1a2b_i* 0000_r"], "acme", taskSucceeded: true);
            var noChild = VpnCheckParser.Parse([_Established[0], "  acme-net: #34, reqid 3, REKEYING, TUNNEL, ESP:AES_CBC-256"], "acme", taskSucceeded: true);

            Assert.Multiple(() =>
            {
                Assert.That((connecting.State, connecting.TunnelState), Is.EqualTo((ClientVpnState.TunnelDown, "CONNECTING")));
                Assert.That(noChild.State, Is.EqualTo(ClientVpnState.TunnelDown), "IKE établi sans SA enfant installée");
            });
        }

        void Parse_WhenBsdPingOutput_ShouldReadStatsAndAverage()
        {
            string[] ping =
            [
                "PING 10.40.0.10 (10.40.0.10): 56 data bytes", "--- 10.40.0.10 ping statistics ---",
                "4 packets transmitted, 4 packets received, 0.0% packet loss", "round-trip min/avg/max/stddev = 0.412/0.538/0.689/0.101 ms"
            ];

            var vpn = VpnCheckParser.Parse([.. _Established, .. ping], "acme", taskSucceeded: true);

            Assert.That((vpn.State, vpn.PingAverageMs), Is.EqualTo((ClientVpnState.Up, (double?)0.538)));
        }

        void Parse_WhenNoPingAnswers_ShouldBeCritical()
        {
            var vpn = VpnCheckParser.Parse([.. _Established, .. Ping(0)], "acme", taskSucceeded: false);

            Assert.Multiple(() =>
            {
                Assert.That((vpn.State, vpn.Level), Is.EqualTo((ClientVpnState.PingFailed, ClientCheckLevel.Critical)));
                Assert.That(vpn.PingAverageMs, Is.Null, "pas de moyenne sans réponse");
            });
        }

        void Parse_WhenLinesAreAnsibleJsonStrings_ShouldReadThemLikeRawOutput()
        {
            var json = new List<string> { "ok: [fw-metz-01] => {", "    \"sas.stdout_lines\": [" };
            json.AddRange(_Established.Select(l => $"        \"{l}\","));
            json.AddRange(Ping(4).Select(l => $"        \"{l}\","));
            json.AddRange(["    ]", "}"]);

            var vpn = VpnCheckParser.Parse(json, "acme", taskSucceeded: true);

            Assert.That((vpn.State, vpn.Tunnel, vpn.PingReceived), Is.EqualTo((ClientVpnState.Up, "acme-ipsec", 4)));
        }

        void Parse_WhenTaskFailedWithoutAnyTunnel_ShouldBeFailed()
        {
            var vpn = VpnCheckParser.Parse(["fatal: [fw-metz-01]: UNREACHABLE! => {\"msg\": \"ssh: connect to host fw-metz-01 port 22: Connection timed out\"}"], "acme",
                taskSucceeded: false);

            Assert.That((vpn.State, vpn.Level), Is.EqualTo((ClientVpnState.Failed, ClientCheckLevel.Warning)));
        }

        void Parse_WhenSeveralConnections_ShouldPickTheOneOfTheClient()
        {
            string[] lines = ["boreal-ipsec: #3, CONNECTING, IKEv2, a_i* b_r", .. _Established];

            var vpn = VpnCheckParser.Parse(lines, "acme", taskSucceeded: true);

            Assert.That(vpn.Tunnel, Is.EqualTo("acme-ipsec"));
        }

        void Parse_WhenPingIsPartlyLost_ShouldWarn()
        {
            var vpn = VpnCheckParser.Parse([.. _Established, .. Ping(1)], "acme", taskSucceeded: true);

            Assert.That((vpn.State, vpn.Level, vpn.PingReceived), Is.EqualTo((ClientVpnState.PingFailed, ClientCheckLevel.Warning, 1)));
        }

        void Parse_WhenSwanctlListsNothingAndTaskSucceeded_ShouldBeTunnelDown()
        {
            var vpn = VpnCheckParser.Parse(["ok: [fw-metz-01] => {", "    \"sas.stdout_lines\": []", "}", "skipping: [fw-metz-01]"], "boreal", taskSucceeded: true);

            Assert.That((vpn.State, vpn.Level, vpn.Tunnel), Is.EqualTo((ClientVpnState.TunnelDown, ClientCheckLevel.Critical, (string?)null)));
        }
    }
}
