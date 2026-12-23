using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Keys and accounts expected by the fake firewalls and the fake UniFi controller of the fake services (variables FAKEPVE_PFSENSE_KEY,
///     FAKEPVE_STORMSHIELD_USER, FAKEPVE_STORMSHIELD_PASSWORD, FAKEPVE_UNIFI_KEY).
/// </summary>
public sealed record FakeNetworkOptions
{
    public string PfSenseKey { get; init; } = "demo-pfsense-key";
    public string StormshieldUser { get; init; } = "wilco-ro";
    public string StormshieldPassword { get; init; } = "demo-stormshield";
    public string UnifiKey { get; init; } = "demo-unifi-key";

    /// <summary>
    ///     Live demo (FAKEPVE_DEMO=1): the Paris ⇄ Lyon and Paris ⇄ Metz VPNs established on both sides, the Lille site negotiating on the
    ///     pfSense; otherwise the test topology (Paris ⇄ Metz down, Lille disabled).
    /// </summary>
    public bool LiveDemo { get; init; }

    public static FakeNetworkOptions FromEnvironment() => new()
    {
        LiveDemo = Env("FAKEPVE_DEMO") is "1" or "true",
        PfSenseKey = Env("FAKEPVE_PFSENSE_KEY") ?? "demo-pfsense-key",
        StormshieldUser = Env("FAKEPVE_STORMSHIELD_USER") ?? "wilco-ro",
        StormshieldPassword = Env("FAKEPVE_STORMSHIELD_PASSWORD") ?? "demo-stormshield",
        UnifiKey = Env("FAKEPVE_UNIFI_KEY") ?? "demo-unifi-key"
    };

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}

/// <summary>
///     Fake firewalls and fake UniFi controller of the Network report (demo and tests), in the real format, read only. Demo topology:
///     Paris (10.0.100.0/24) goes out through a UniFi gateway (UDM Pro 10.0.100.1) that carries the site-to-site VPNs "Paris ⇄ Lyon"
///     (connected) and
///     "Paris ⇄ Metz" (disconnected, the demo outage); Lyon (172.22.0.0/24) through a pfSense read through its REST API (pfSense-pkg-RESTAPI
///     v2:
///     Paris established, Metz configured without SA, Nantes office established, old site disabled); Metz (172.23.0.0/24) through a
///     Shorewall/strongSwan
///     read over SSH (metz-paris negotiating, metz-lyon configured without SA, client-acme established); a Stormshield (172.24.0.0/24) read
///     through its API.
/// </summary>
public static class FakeNetworkAppliances
{
    public const string UnifiSiteId = "88f7af54-98f8-306a-a1c7-c9349722b1f6";

    /// <summary>SSH host key fingerprint of the fake strongSwan ("SHA256:…" like SSH.NET).</summary>
    public const string StrongSwanHostKey = "SHA256:Zm9vYmFyZmFrZXN0cm9uZ3N3YW5ob3N0a2V5MDE";

    private static readonly DateTimeOffset _Started = DateTimeOffset.UtcNow;

    private static long Up(long baseSeconds) => baseSeconds + (long)(DateTimeOffset.UtcNow - _Started).TotalSeconds;

    public static void Map(WebApplication app, FakeNetworkOptions options)
    {
        MapPfSense(app.MapGroup("/pfsense"), options);
        MapStormshield(app.MapGroup("/stormshield"), options);
        MapStrongSwan(app.MapGroup("/strongswan"), options.LiveDemo);
        MapUnifi(app.MapGroup("/unifi"), options);
    }

    // ============================================================================ pfSense (pfSense-pkg-RESTAPI v2)

    private static void MapPfSense(RouteGroupBuilder pf, FakeNetworkOptions options)
    {
        pf.MapGet("/api/v2/vpn/ipsec/phase1s", (HttpRequest r) => PfSenseAnswer(r, options, PfSensePhase1s(options.LiveDemo)));
        pf.MapGet("/api/v2/vpn/ipsec/phase2s", (HttpRequest r) => PfSenseAnswer(r, options, PfSensePhase2s(options.LiveDemo)));
        pf.MapGet("/api/v2/status/ipsec/sas", (HttpRequest r) => PfSenseAnswer(r, options, PfSenseSas(options.LiveDemo)));
        pf.MapGet("/api/v2/firewall/states", (HttpRequest r) => PfSenseAnswer(r, options, PfSenseStates()));
    }

    /// <summary>
    ///     Links: addresses of the demo VMs, as in the fake Proxmox (172.21.{n % 200}.{n % 250 + 2}); the numbers absent from a datacenter
    ///     are ignored by wilco (only the connections that touch a known VM become links).
    /// </summary>
    private static string VmIp(int vmId) => string.Create(CultureInfo.InvariantCulture, $"172.21.{vmId % 200}.{vmId % 250 + 2}");

    /// <summary>
    ///     Websites (number a multiple of 3) reached from the Internet through NAT 443 → 80; applications (number % 7 = 3) to their database
    ///     (number % 5 = 2).
    /// </summary>
    private static IEnumerable<(string Src, int SrcPort, string Dst, int DstPort, string? NatDst, int? NatPort)> DemoConnections()
    {
        var port = 50000;
        // Links view, firewall and reverse proxy scenario (FAKEPVE_LINKS_DEMO): Internet to traefik-01, NAT 443 → 443.
        yield return ("198.51.100.77", port++, "172.21.0.41", 443, "198.51.100.20", 443);
        foreach (var web in Enumerable.Range(100, 60).Where(n => n % 3 == 0).Take(6))
            yield return ("198.51.100.77", port++, VmIp(web), 80, "198.51.100.20", 443);
        var dbs = Enumerable.Range(100, 60).Where(n => n % 5 == 2).ToList();
        foreach (var (app, index) in Enumerable.Range(100, 60).Where(n => n % 7 == 3).Select((n, i) => (n, i)))
            yield return (VmIp(app), port++, VmIp(dbs[index % dbs.Count]), 5432, null, null);
    }

    private static JsonArray PfSenseStates() =>
    [
        .. DemoConnections().Select(c => (JsonNode)new JsonObject
        {
            ["interface"] = c.NatDst is null ? "lan" : "wan", ["protocol"] = "tcp", ["direction"] = c.NatDst is null ? "out" : "in",
            ["source"] = $"{c.Src}:{c.SrcPort}",
            ["destination"] = c.NatDst is null ? $"{c.Dst}:{c.DstPort}" : $"{c.Dst}:{c.DstPort} ({c.NatDst}:{c.NatPort})",
            ["state"] = "ESTABLISHED:ESTABLISHED", ["age"] = "00:12:41", ["expires_in"] = "23:59:58", ["packets_total"] = 1204, ["bytes_total"] = 914_221
        }),
        new JsonObject
        {
            ["interface"] = "lan", ["protocol"] = "udp", ["direction"] = "out", ["source"] = "172.22.0.10:53122", ["destination"] = "172.22.0.1:53",
            ["state"] = "MULTIPLE:SINGLE", ["age"] = "00:00:12", ["expires_in"] = "00:00:48", ["packets_total"] = 2, ["bytes_total"] = 160
        }
    ];

    /// <summary>MONITOR CONNECTION (Stormshield): same connections, one line of keys each.</summary>
    private static IEnumerable<Dictionary<string, string>> StormshieldConnections() =>
        DemoConnections().Select(c => new Dictionary<string, string>
        {
            ["proto"] = "tcp", ["src"] = c.Src, ["srcport"] = c.SrcPort.ToString(CultureInfo.InvariantCulture), ["dst"] = c.Dst,
            ["dstport"] = c.DstPort.ToString(CultureInfo.InvariantCulture), ["state"] = "data", ["sent"] = "48213", ["rcvd"] = "1203411", ["duration"] = "761"
        });

    /// <summary>conntrack -L -p tcp --state ESTABLISHED: same connections; the NAT is read in the reply (real source, real port).</summary>
    private static string Conntrack()
    {
        var text = new StringBuilder();
        foreach (var c in DemoConnections())
        {
            var (shownDst, shownPort) = c.NatDst is null ? (c.Dst, c.DstPort) : (c.NatDst, c.NatPort!.Value);
            text.Append(CultureInfo.InvariantCulture,
                $"tcp      6 431999 ESTABLISHED src={c.Src} dst={shownDst} sport={c.SrcPort} dport={shownPort} src={c.Dst} dst={c.Src} sport={c.DstPort} dport={c.SrcPort} [ASSURED] mark=0 use=1\n");
        }

        return text.Append(CultureInfo.InvariantCulture, $"conntrack v1.4.7 (conntrack-tools): {DemoConnections().Count()} flow entries have been shown.\n").ToString();
    }

    /// <summary>Envelope of pfSense-pkg-RESTAPI: code, status, response_id, message, data; key refused: 401 AUTH_FAILED.</summary>
    private static IResult PfSenseAnswer(HttpRequest request, FakeNetworkOptions options, JsonArray data)
    {
        if (request.Headers["X-API-Key"].ToString() != options.PfSenseKey)
            return Results.Text(new JsonObject
            {
                ["code"] = 401, ["status"] = "unauthorized", ["response_id"] = "AUTH_FAILED", ["message"] = "Authentication failed.", ["data"] = new JsonArray()
            }.ToJsonString(), "application/json", statusCode: 401);
        return Results.Text(new JsonObject { ["code"] = 200, ["status"] = "ok", ["response_id"] = "SUCCESS", ["message"] = "", ["data"] = data }.ToJsonString(),
            "application/json");
    }

    private static JsonArray PfSensePhase1s(bool live) =>
    [
        Phase1(0, 1, "Paris", "198.51.100.10", false), Phase1(1, 2, "Metz", "198.51.100.30", false), Phase1(2, 3, "Bureau Nantes", "203.0.113.77", false),
        live ? Phase1(3, 4, "Lille", "203.0.113.90", false) : Phase1(3, 4, "Ancien site Lille", "203.0.113.90", true)
    ];

    private static JsonObject Phase1(int id, int ikeid, string descr, string remote, bool disabled) => new()
    {
        ["id"] = id, ["ikeid"] = ikeid, ["disabled"] = disabled, ["descr"] = descr, ["iketype"] = "ikev2", ["protocol"] = "inet", ["interface"] = "wan",
        ["remote_gateway"] = remote, ["authentication_method"] = "pre_shared_key", ["myid_type"] = "myaddress", ["peerid_type"] = "peeraddress"
    };

    private static JsonArray PfSensePhase2s(bool live) =>
    [
        Phase2(0, 1, "LAN Paris", "172.22.0.0", 24, "10.0.100.0", 24), Phase2(1, 2, "LAN Metz", "172.22.0.0", 24, "172.23.0.0", 24),
        Phase2(2, 3, "Nantes", "172.22.0.0", 24, "192.168.10.0", 24), Phase2(3, 4, "Lille", "172.22.0.0", 24, "172.20.0.0", 24, disabled: !live)
    ];

    private static JsonObject Phase2(int id, int ikeid, string descr, string local, int localBits, string remote, int remoteBits, bool disabled = false) => new()
    {
        ["id"] = id, ["ikeid"] = ikeid, ["uniqid"] = $"5f{ikeid:x2}c0ffee{id:x2}", ["reqid"] = id + 1, ["disabled"] = disabled, ["descr"] = descr, ["mode"] = "tunnel",
        ["localid_type"] = "network", ["localid_address"] = local, ["localid_netbits"] = localBits, ["remoteid_type"] = "network",
        ["remoteid_address"] = remote, ["remoteid_netbits"] = remoteBits, ["protocol"] = "esp"
    };

    private static JsonArray PfSenseSas(bool live)
    {
        var sas = new JsonArray(
            Sa("con1", 5, "198.51.100.10", Up(86400), Child("con1", 7, 1, "172.22.0.0/24", "10.0.100.0/24", 18_734_221_312, 9_211_442_005)),
            Sa("con3", 9, "203.0.113.77", Up(7200), Child("con3", 11, 3, "172.22.0.0/24", "192.168.10.0/24", 52_118_004, 310_772_918)));
        // Live demo: Metz established, Lille negotiating (IKE in progress, no child SA installed).
        if (live)
        {
            sas.Add(Sa("con2", 7, "198.51.100.30", Up(43_200), Child("con2", 9, 2, "172.22.0.0/24", "172.23.0.0/24", 2_418_331_904, 1_902_114_560)));
            sas.Add(Sa("con4", 13, "203.0.113.90", 0, null, "CONNECTING"));
        }
        return sas;
    }

    private static JsonObject Sa(string con, int unique, string remote, long established, JsonObject? child, string state = "ESTABLISHED") => new()
    {
        ["con_id"] = con, ["uniqueid"] = unique, ["version"] = 2, ["state"] = state, ["local_host"] = "198.51.100.20", ["local_port"] = "4500",
        ["local_id"] = "198.51.100.20", ["remote_host"] = remote, ["remote_port"] = "4500", ["remote_id"] = remote, ["initiator_spi"] = "8a1b2c3d4e5f6a7b",
        ["responder_spi"] = "7b6a5f4e3d2c1b8a", ["encr_alg"] = "AES_CBC", ["encr_keysize"] = 256, ["integ_alg"] = "HMAC_SHA2_256_128",
        ["prf_alg"] = "PRF_HMAC_SHA2_256", ["dh_group"] = "MODP_2048", ["established"] = established, ["rekey_time"] = 21_000,
        ["child_sas"] = child is null ? new JsonArray() : new JsonArray(child)
    };

    private static JsonObject Child(string con, int unique, int reqid, string local, string remote, long bytesIn, long bytesOut) => new()
    {
        ["name"] = con, ["uniqueid"] = unique, ["reqid"] = reqid, ["state"] = "INSTALLED", ["mode"] = "TUNNEL", ["protocol"] = "ESP", ["encap"] = true,
        ["spi_in"] = "c1a2b3d4", ["spi_out"] = "d4b3a2c1", ["encr_alg"] = "AES_GCM_16", ["encr_keysize"] = 256, ["bytes_in"] = bytesIn, ["packets_in"] = bytesIn / 900,
        ["use_in"] = 1, ["bytes_out"] = bytesOut, ["packets_out"] = bytesOut / 900, ["use_out"] = 2, ["rekey_time"] = 2_900, ["life_time"] = 3_400,
        ["install_time"] = 300, ["local_ts"] = new JsonArray(local), ["remote_ts"] = new JsonArray(remote)
    };

    // ============================================================================ Stormshield (HTTPS "sslclient" API)

    private const string StormshieldCookie = "NETASQ_sslclient=4b1d0c0ffee";
    private const string StormshieldSession = "a3f5c0de11";

    private static void MapStormshield(RouteGroupBuilder sns, FakeNetworkOptions options)
    {
        sns.MapPost("/auth/admin.html", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var ok = Decode(form["uid"]) == options.StormshieldUser && Decode(form["pswd"]) == options.StormshieldPassword && form["app"] == "sslclient";
            if (!ok)
                return Results.Text("""<?xml version="1.0"?><nws code="100" msg="OK"><msg>AUTH_FAILED</msg></nws>""", "text/xml");
            request.HttpContext.Response.Headers.Append("Set-Cookie", StormshieldCookie + "; path=/; secure; HttpOnly");
            return Results.Text("""<?xml version="1.0"?><nws code="100" msg="OK"><msg>AUTH_SUCCESS</msg></nws>""", "text/xml");
        });
        sns.MapPost("/api/auth/login", (HttpRequest request) => request.Headers.Cookie.ToString().Contains(StormshieldCookie, StringComparison.Ordinal)
            ? Results.Text($"""<?xml version="1.0"?><nws code="100" msg="OK"><sessionid>{StormshieldSession}</sessionid><protocol>1.2</protocol><sessionlevel>base,mon_read</sessionlevel><serial>SN310A00000000</serial></nws>""", "text/xml")
            : Results.Text("""<?xml version="1.0"?><nws code="203" msg="Authentication required"></nws>""", "text/xml", statusCode: 401));
        sns.MapGet("/api/command", (HttpRequest request, string? sessionid, string? cmd) =>
        {
            if (sessionid != StormshieldSession || !request.Headers.Cookie.ToString().Contains(StormshieldCookie, StringComparison.Ordinal))
                return Results.Text("""<?xml version="1.0"?><nws code="203" msg="Authentication required"></nws>""", "text/xml", statusCode: 401);
            return cmd switch
            {
                "MONITOR GETSPD" => Results.Text(SectionLines(StormshieldSpd()), "text/xml"),
                "MONITOR GETSA" => Results.Text(SectionLines(StormshieldSa()), "text/xml"),
                _ when cmd?.StartsWith("MONITOR CONNECTION ", StringComparison.Ordinal) == true => Results.Text(SectionLines(StormshieldConnections()), "text/xml"),
                "QUIT" => Results.Text("""<?xml version="1.0"?><nws code="100" msg="OK"><serverd ret="100" code="00a00100" msg="Ok"></serverd></nws>""", "text/xml"),
                _ => Results.Text("""<?xml version="1.0"?><nws code="100" msg="OK"><serverd ret="200" code="00500100" msg="Unknown command"></serverd></nws>""", "text/xml")
            };
        });
    }

    private static string? Decode(string? base64)
    {
        try
        {
            return base64 is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Policies: to Paris (established) and to Lyon (without SA), in both directions.</summary>
    private static IEnumerable<Dictionary<string, string>> StormshieldSpd() =>
    [
        Policy("172.24.0.0", "10.0.100.0", "out", "198.51.100.40", "198.51.100.10", "Paris", "Net_Paris"),
        Policy("10.0.100.0", "172.24.0.0", "in", "198.51.100.10", "198.51.100.40", "Paris", "Net_Paris"),
        Policy("172.24.0.0", "172.22.0.0", "out", "198.51.100.40", "198.51.100.20", "Lyon", "Net_Lyon"),
        new() { ["src"] = "127.0.0.0", ["srcmask"] = "8", ["dst"] = "127.0.0.0", ["dstmask"] = "8", ["dir"] = "in", ["policy"] = "none", ["spid"] = "13" }
    ];

    private static Dictionary<string, string> Policy(string src, string dst, string dir, string srcgw, string dstgw, string peer, string net) => new()
    {
        ["src"] = src, ["srcmask"] = "24", ["srcname"] = dir == "out" ? "Network_internals" : net, ["dst"] = dst, ["dstmask"] = "24",
        ["dstname"] = dir == "out" ? net : "Network_internals", ["dir"] = dir, ["policy"] = "ipsec", ["enc"] = "esp", ["mode"] = "tunnel", ["level"] = "unique",
        ["srcgw"] = srcgw, ["dstgw"] = dstgw, ["dstgwname"] = peer, ["spid"] = "16", ["seq"] = "2"
    };

    private static IEnumerable<Dictionary<string, string>> StormshieldSa() =>
    [
        new()
        {
            ["src"] = "198.51.100.40", ["dst"] = "198.51.100.10", ["type"] = "esp", ["mode"] = "tunnel", ["spi"] = "6599678", ["reqid"] = "16385", ["enc"] = "aes-gcm-16",
            ["state"] = "mature", ["lifetime"] = "465", ["bytes"] = "101552", ["maxlifetime"] = "3600", ["maxbytes"] = "0"
        },
        new()
        {
            ["src"] = "198.51.100.10", ["dst"] = "198.51.100.40", ["type"] = "esp", ["mode"] = "tunnel", ["spi"] = "106673664", ["reqid"] = "16386", ["enc"] = "aes-gcm-16",
            ["state"] = "mature", ["lifetime"] = "465", ["bytes"] = "282280", ["maxlifetime"] = "3600", ["maxbytes"] = "0"
        }
    ];

    /// <summary>"section_line" response of serverd: 101 (start of data), lines of keys, then 100 (end).</summary>
    private static string SectionLines(IEnumerable<Dictionary<string, string>> lines)
    {
        var text = new StringBuilder("""<?xml version="1.0"?><nws code="100" msg="OK"><serverd ret="101" code="00a01000" msg="Begin" uid="wilco-ro"><data format="section_line"><section title="Result">""");
        foreach (var line in lines)
        {
            text.Append("<line>");
            foreach (var (name, value) in line)
                text.Append(CultureInfo.InvariantCulture, $"""<key name="{name}" value="{System.Security.SecurityElement.Escape(value)}"/>""");
            text.Append("</line>");
        }

        return text.Append("""</section></data></serverd><serverd ret="100" code="00a00100" msg="Ok"></serverd></nws>""").ToString();
    }

    // ============================================================================ strongSwan over SSH (simulated, no SSH connection)

    /// <summary>
    ///     Not an API endpoint: the wilco SSH session played in the demo (Wilco:DemoNetwork:FirewallShellUrl). The "root" account reads swanctl
    ///     directly, another account through "sudo -n"; a host whose name contains "legacy" only has "ipsec" (strongSwan 5, stroke).
    /// </summary>
    private static void MapStrongSwan(RouteGroupBuilder ssh, bool live)
    {
        ssh.MapGet("/ssh/connect", (string? host) => string.IsNullOrWhiteSpace(host) || host.StartsWith("dead", StringComparison.Ordinal)
            ? Results.Text("Connection refused", "text/plain", statusCode: 502)
            : Results.Json(new { hostKey = StrongSwanHostKey }));
        ssh.MapGet("/ssh", (string? host, string? user, string? command) =>
        {
            var legacy = host?.Contains("legacy", StringComparison.Ordinal) == true;
            var sudo = command?.StartsWith("sudo -n ", StringComparison.Ordinal) == true;
            var plain = sudo ? command![8..] : command ?? "";
            if (!sudo && user != "root" && plain.StartsWith("swanctl", StringComparison.Ordinal) && !legacy)
                return Answer(1, "connecting to 'unix:///var/run/charon.vici' failed: Permission denied\nError: connecting to 'default' URI failed: Permission denied\n");
            // conntrack: root reads it; another account is not allowed to, and sudo -n asks for a password (right "to be allowed").
            if (plain.StartsWith("conntrack", StringComparison.Ordinal))
            {
                return (user, sudo) switch
                {
                    ("root", false) => Answer(0, Conntrack()),
                    (_, true) => Answer(1, "sudo: a password is required\n"),
                    _ => Answer(1, "conntrack v1.4.7 (conntrack-tools): Operation failed: Operation not permitted\n")
                };
            }
            return (plain, legacy) switch
            {
                ("swanctl --list-sas" or "swanctl --list-conns", true) => Answer(127, $"bash: line 1: swanctl: command not found\n"),
                ("swanctl --list-sas", false) => Answer(0, live ? LiveSwanctlSas() : SwanctlSas()),
                ("swanctl --list-conns", false) => Answer(0, SwanctlConns),
                ("ipsec statusall", _) => Answer(0, StatusAll()),
                _ => Answer(126, "permission denied\n")
            };
        });
    }

    private static IResult Answer(int exit, string output) => Results.Json(new { exit, output });

    private static string SwanctlSas() => $"""
                                           metz-paris: #3, CONNECTING, IKEv2, 4f1c0b9a2d3e5f60_i* 0000000000000000_r
                                             local  '198.51.100.30' @ 198.51.100.30[500]
                                             remote '%any' @ 198.51.100.10[500]
                                             establishing...
                                           client-acme: #7, ESTABLISHED, IKEv2, 1a2b3c4d5e6f7a8b_i 8b7a6f5e4d3c2b1a_r*
                                             local  'fw-metz.example.com' @ 198.51.100.30[4500]
                                             remote 'acme-gw' @ 192.0.2.50[4500]
                                             AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
                                             established {Up(3600)}s ago, rekeying in 10234s
                                             acme-lan: #12, reqid 3, INSTALLED, TUNNEL, ESP:AES_GCM_16-256
                                               installed 1200s ago, rekeying in 2056s, expires in 2760s
                                               in  c3a1b2d4,  48213 bytes,   512 packets,     2s ago
                                               out c9e8f7a6, 1203411 bytes,  1290 packets,     1s ago
                                               local  172.23.200.0/24
                                               remote 192.168.50.0/24

                                           """;

    /// <summary>Live demo: metz-paris and metz-lyon established (Metz, Paris and Lyon networks), client-acme established.</summary>
    private static string LiveSwanctlSas() => $"""
                                               metz-paris: #3, ESTABLISHED, IKEv2, 4f1c0b9a2d3e5f60_i* 6e5d4c3b2a190807_r
                                                 local  '198.51.100.30' @ 198.51.100.30[4500]
                                                 remote '198.51.100.10' @ 198.51.100.10[4500]
                                                 AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
                                                 established {Up(86_000)}s ago, rekeying in 8120s
                                                 metz-paris-lan: #9, reqid 1, INSTALLED, TUNNEL, ESP:AES_GCM_16-256
                                                   installed 900s ago, rekeying in 2400s, expires in 3100s
                                                   in  c5d1e2f3, 9211442 bytes, 10240 packets,     1s ago
                                                   out c3f2e1d5, 18734221 bytes, 20480 packets,     1s ago
                                                   local  172.23.0.0/24
                                                   remote 10.0.100.0/24
                                               metz-lyon: #5, ESTABLISHED, IKEv2, 2b3c4d5e6f708192_i* 9281706f5e4d3c2b_r
                                                 local  '198.51.100.30' @ 198.51.100.30[4500]
                                                 remote '198.51.100.20' @ 198.51.100.20[4500]
                                                 AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
                                                 established {Up(43_200)}s ago, rekeying in 9310s
                                                 metz-lyon-lan: #10, reqid 2, INSTALLED, TUNNEL, ESP:AES_GCM_16-256
                                                   installed 700s ago, rekeying in 2600s, expires in 3300s
                                                   in  d1e2f3c5, 1902114 bytes, 2113 packets,     3s ago
                                                   out e2f3c5d1, 2418331 bytes, 2687 packets,     2s ago
                                                   local  172.23.0.0/24
                                                   remote 172.22.0.0/24
                                               client-acme: #7, ESTABLISHED, IKEv2, 1a2b3c4d5e6f7a8b_i 8b7a6f5e4d3c2b1a_r*
                                                 local  'fw-metz.example.com' @ 198.51.100.30[4500]
                                                 remote 'acme-gw' @ 192.0.2.50[4500]
                                                 AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
                                                 established {Up(3600)}s ago, rekeying in 10234s
                                                 acme-lan: #12, reqid 3, INSTALLED, TUNNEL, ESP:AES_GCM_16-256
                                                   installed 1200s ago, rekeying in 2056s, expires in 2760s
                                                   in  c3a1b2d4,  48213 bytes,   512 packets,     2s ago
                                                   out c9e8f7a6, 1203411 bytes,  1290 packets,     1s ago
                                                   local  172.23.200.0/24
                                                   remote 192.168.50.0/24

                                               """;

    private const string SwanctlConns = """
                                        metz-paris: IKEv2, no reauthentication, rekeying every 14400s
                                          local:  198.51.100.30
                                          remote: 198.51.100.10
                                          local pre-shared key authentication:
                                            id: 198.51.100.30
                                          remote pre-shared key authentication:
                                            id: 198.51.100.10
                                          metz-paris-lan: TUNNEL, rekeying every 3600s
                                            local:  172.23.0.0/24
                                            remote: 10.0.100.0/24
                                        metz-lyon: IKEv2, no reauthentication, rekeying every 14400s
                                          local:  198.51.100.30
                                          remote: 198.51.100.20
                                          local pre-shared key authentication:
                                            id: 198.51.100.30
                                          remote pre-shared key authentication:
                                            id: 198.51.100.20
                                          metz-lyon-lan: TUNNEL, rekeying every 3600s
                                            local:  172.23.0.0/24
                                            remote: 172.22.0.0/24
                                        client-acme: IKEv2, no reauthentication, rekeying every 14400s
                                          local:  198.51.100.30
                                          remote: 192.0.2.50
                                          local pre-shared key authentication:
                                            id: fw-metz.example.com
                                          remote pre-shared key authentication:
                                            id: acme-gw
                                          acme-lan: TUNNEL, rekeying every 3600s
                                            local:  172.23.200.0/24
                                            remote: 192.168.50.0/24

                                        """;

    private static string StatusAll() => """
                                         Status of IKE charon daemon (strongSwan 5.9.8, Linux 6.1.0-18-amd64, x86_64):
                                           uptime: 12 days, since Sep 24 10:12:44 2026
                                           worker threads: 11 of 16 idle, 5/0/0/0 working, job queue: 0/0/0/0, scheduled: 4
                                         Listening IP addresses:
                                           198.51.100.30
                                           172.23.0.1
                                         Connections:
                                            metz-paris:  198.51.100.30...198.51.100.10  IKEv2, dpddelay=30s
                                            metz-paris:   local:  [198.51.100.30] uses pre-shared key authentication
                                            metz-paris:   remote: [198.51.100.10] uses pre-shared key authentication
                                            metz-paris:   child:  172.23.0.0/24 === 10.0.100.0/24 TUNNEL, dpdaction=restart
                                          client-acme:  198.51.100.30...192.0.2.50  IKEv2
                                          client-acme:   local:  [fw-metz.example.com] uses pre-shared key authentication
                                          client-acme:   remote: [acme-gw] uses pre-shared key authentication
                                          client-acme:   child:  172.23.200.0/24 === 192.168.50.0/24 TUNNEL
                                         Security Associations (1 up, 1 connecting):
                                            metz-paris[1]: CONNECTING, 198.51.100.30[%any]...198.51.100.10[%any]
                                          client-acme[4]: ESTABLISHED 60 minutes ago, 198.51.100.30[fw-metz.example.com]...192.0.2.50[acme-gw]
                                          client-acme[4]: IKEv2 SPIs: 1a2b3c4d5e6f7a8b_i 8b7a6f5e4d3c2b1a_r*, pre-shared key reauthentication in 2 hours
                                          client-acme[4]: IKE proposal: AES_CBC_256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
                                          client-acme{12}:  INSTALLED, TUNNEL, reqid 3, ESP SPIs: c3a1b2d4_i c9e8f7a6_o
                                          client-acme{12}:  AES_GCM_16_256, 48213 bytes_i (512 pkts, 2s ago), 1203411 bytes_o (1290 pkts, 1s ago), rekeying in 34 minutes
                                          client-acme{12}:   172.23.200.0/24 === 192.168.50.0/24

                                         """;

    // ============================================================================ UniFi (Network Integration v1 and classic API)

    private static void MapUnifi(RouteGroupBuilder unifi, FakeNetworkOptions options)
    {
        var integration = "/proxy/network/integration/v1";
        unifi.MapGet($"{integration}/sites", (HttpRequest r) => UnifiPage(r, options, [new JsonObject { ["id"] = UnifiSiteId, ["internalReference"] = "default", ["name"] = "Default" }]));
        unifi.MapGet($"{integration}/sites/{{site}}/devices", (HttpRequest r, string site) => UnifiSite(r, options, site) ?? UnifiPage(r, options, UnifiDevices()));
        unifi.MapGet($"{integration}/sites/{{site}}/clients", (HttpRequest r, string site) => UnifiSite(r, options, site) ?? UnifiPage(r, options, UnifiClients()));
        unifi.MapGet($"{integration}/sites/{{site}}/vpn/site-to-site-tunnels", (HttpRequest r, string site) =>
            UnifiSite(r, options, site) ?? UnifiPage(r, options, UnifiVpns(options.LiveDemo)));
        unifi.MapGet("/proxy/network/api/s/{site}/stat/sta", (HttpRequest r, string site) => Classic(r, options, site, UnifiStations()));
        unifi.MapGet("/proxy/network/api/s/{site}/rest/networkconf", (HttpRequest r, string site) => Classic(r, options, site, UnifiNetworkconf()));
    }

    private static IResult? Unauthorized(HttpRequest request, FakeNetworkOptions options) =>
        request.Headers["X-API-KEY"].ToString() == options.UnifiKey
            ? null
            : Results.Text(new JsonObject
            {
                ["statusCode"] = 401, ["statusName"] = "UNAUTHORIZED", ["code"] = "api.authentication.missing-credentials", ["message"] = "Missing credentials",
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), ["requestPath"] = request.Path.Value
            }.ToJsonString(), "application/json", statusCode: 401);

    private static IResult? UnifiSite(HttpRequest request, FakeNetworkOptions options, string site) =>
        Unauthorized(request, options) ?? (site == UnifiSiteId
            ? null
            : Results.Text(new JsonObject { ["statusCode"] = 404, ["statusName"] = "NOT_FOUND", ["code"] = "api.site.not-found", ["message"] = $"Site {site} not found" }
                .ToJsonString(), "application/json", statusCode: 404));

    /// <summary>Page of the official API: offset, limit, count, totalCount, data (offset and limit parameters read).</summary>
    private static IResult UnifiPage(HttpRequest request, FakeNetworkOptions options, JsonArray all)
    {
        if (Unauthorized(request, options) is { } refused)
            return refused;
        var offset = int.TryParse(request.Query["offset"], CultureInfo.InvariantCulture, out var o) ? o : 0;
        var limit = int.TryParse(request.Query["limit"], CultureInfo.InvariantCulture, out var l) ? l : 25;
        var page = all.Skip(offset).Take(limit).Select(n => n?.DeepClone()).ToArray();
        return Results.Text(new JsonObject
        {
            ["offset"] = offset, ["limit"] = limit, ["count"] = page.Length, ["totalCount"] = all.Count, ["data"] = new JsonArray(page)
        }.ToJsonString(), "application/json");
    }

    private static IResult Classic(HttpRequest request, FakeNetworkOptions options, string site, JsonArray data)
    {
        if (Unauthorized(request, options) is { } refused)
            return refused;
        return site == "default"
            ? Results.Text(new JsonObject { ["meta"] = new JsonObject { ["rc"] = "ok" }, ["data"] = data }.ToJsonString(), "application/json")
            : Results.Text(new JsonObject { ["meta"] = new JsonObject { ["rc"] = "error", ["msg"] = "api.err.NoSiteContext" }, ["data"] = new JsonArray() }.ToJsonString(),
                "application/json", statusCode: 400);
    }

    private const string Udm = "6f1c2a9e-0d4b-4c8e-9a51-3b7d2e8f0a01";
    private const string Switch = "6f1c2a9e-0d4b-4c8e-9a51-3b7d2e8f0a02";
    private const string Aggregation = "6f1c2a9e-0d4b-4c8e-9a51-3b7d2e8f0a03";
    private const string AccessPoint = "6f1c2a9e-0d4b-4c8e-9a51-3b7d2e8f0a04";

    private static JsonArray UnifiDevices() =>
    [
        Device(Udm, "udm-paris", "UDM Pro", "74:ac:b9:10:00:01", "10.0.100.1", "ONLINE", "4.1.13", "switching", "gateway"),
        Device(Switch, "usw-paris-baie", "USW Pro 24 PoE", "74:ac:b9:10:00:02", "10.0.100.2", "ONLINE", "7.1.26", "switching"),
        Device(Aggregation, "usw-paris-agg", "USW Aggregation", "74:ac:b9:10:00:03", "10.0.100.3", "ONLINE", "7.1.26", "switching"),
        Device(AccessPoint, "ap-paris-bureau", "U6 Pro", "74:ac:b9:10:00:04", "10.0.100.4", "OFFLINE", "6.6.77", "accessPoint")
    ];

    private static JsonObject Device(string id, string name, string model, string mac, string ip, string state, string firmware, params string[] features) => new()
    {
        ["id"] = id, ["name"] = name, ["model"] = model, ["supported"] = true, ["macAddress"] = mac, ["ipAddress"] = ip, ["state"] = state,
        ["firmwareVersion"] = firmware, ["firmwareUpdatable"] = false, ["features"] = new JsonArray([.. features.Select(f => (JsonNode)f)]),
        ["interfaces"] = new JsonArray("ports")
    };

    /// <summary>Clients: the three nodes and the PBS of Paris (10.0.100.11 to 13, 10.0.100.20), a printer, a Wi-Fi workstation.</summary>
    private static JsonArray UnifiClients() =>
    [
        Client("WIRED", "pve-01", "10.0.100.11", "bc:24:11:aa:00:11", Switch), Client("WIRED", "pve-02", "10.0.100.12", "bc:24:11:aa:00:12", Switch),
        Client("WIRED", "pve-03", "10.0.100.13", "bc:24:11:aa:00:13", Switch), Client("WIRED", "pbs-paris", "10.0.100.20", "bc:24:11:aa:00:20", Aggregation),
        Client("WIRED", "imprimante-accueil", "10.0.100.150", "00:1b:a9:42:17:0c", Switch), Client("WIRELESS", "pc-compta", "10.0.100.161", "3c:22:fb:0d:41:9e", AccessPoint)
    ];

    private static JsonObject Client(string type, string name, string ip, string mac, string uplink) => new()
    {
        ["type"] = type, ["id"] = $"c1{mac.Replace(":", "", StringComparison.Ordinal)}", ["name"] = name, ["connectedAt"] = "2026-10-01T06:12:44Z",
        ["ipAddress"] = ip, ["macAddress"] = mac, ["uplinkDeviceId"] = uplink
    };

    /// <summary>Classic API stat/sta: switch port ("sw_port") of the wired clients.</summary>
    private static JsonArray UnifiStations() =>
    [
        Station("bc:24:11:aa:00:11", "10.0.100.11", "pve-01", "74:ac:b9:10:00:02", 1), Station("bc:24:11:aa:00:12", "10.0.100.12", "pve-02", "74:ac:b9:10:00:02", 2),
        Station("bc:24:11:aa:00:13", "10.0.100.13", "pve-03", "74:ac:b9:10:00:02", 3), Station("bc:24:11:aa:00:20", "10.0.100.20", "pbs-paris", "74:ac:b9:10:00:03", 5),
        Station("00:1b:a9:42:17:0c", "10.0.100.150", "imprimante-accueil", "74:ac:b9:10:00:02", 12),
        new JsonObject
        {
            ["_id"] = "65f0c0ffee000006", ["mac"] = "3c:22:fb:0d:41:9e", ["ip"] = "10.0.100.161", ["hostname"] = "pc-compta", ["is_wired"] = false, ["ap_mac"] = "74:ac:b9:10:00:04",
            ["essid"] = "Bureau", ["network"] = "LAN", ["vlan"] = 0
        }
    ];

    private static JsonObject Station(string mac, string ip, string name, string switchMac, int port) => new()
    {
        ["_id"] = $"65f0{mac.Replace(":", "", StringComparison.Ordinal)}", ["mac"] = mac, ["ip"] = ip, ["hostname"] = name, ["is_wired"] = true,
        ["sw_mac"] = switchMac, ["sw_port"] = port, ["sw_depth"] = 1, ["network"] = "LAN", ["vlan"] = 0, ["uptime"] = 431_220
    };

    private static JsonArray UnifiNetworkconf() =>
    [
        new JsonObject
        {
            ["_id"] = "5f0c0ffee0000001", ["name"] = "LAN", ["purpose"] = "corporate", ["ip_subnet"] = "10.0.100.1/24", ["vlan_enabled"] = false, ["enabled"] = true,
            ["dhcpd_enabled"] = false
        },
        new JsonObject
        {
            ["_id"] = "5f0c0ffee0000002", ["name"] = "dmz", ["purpose"] = "corporate", ["ip_subnet"] = "10.0.120.1/24", ["vlan_enabled"] = true, ["vlan"] = 20,
            ["enabled"] = true
        },
        Vpn("5f0c0ffee0000003", "Paris ⇄ Lyon", "198.51.100.20", "172.22.0.0/24"),
        Vpn("5f0c0ffee0000004", "Paris ⇄ Metz", "198.51.100.30", "172.23.0.0/24")
    ];

    private static JsonObject Vpn(string id, string name, string peer, string remote) => new()
    {
        ["_id"] = id, ["name"] = name, ["purpose"] = "site-vpn", ["vpn_type"] = "ipsec-vpn", ["enabled"] = true, ["ipsec_peer_ip"] = peer,
        ["ipsec_local_ip"] = "198.51.100.10", ["ipsec_key_exchange"] = "ikev2", ["remote_vpn_subnets"] = new JsonArray(remote)
    };

    /// <summary>Site-to-site VPNs of the official API: Lyon connected, Metz disconnected (the test outage; connected in live demo).</summary>
    private static JsonArray UnifiVpns(bool live) =>
    [
        new JsonObject
        {
            ["id"] = "5f0c0ffee0000003", ["name"] = "Paris ⇄ Lyon", ["type"] = "IPSEC", ["status"] = "CONNECTED", ["remoteHost"] = "198.51.100.20",
            ["localNetworks"] = new JsonArray("10.0.100.0/24"), ["remoteNetworks"] = new JsonArray("172.22.0.0/24"), ["uptimeSeconds"] = Up(86_000)
        },
        new JsonObject
        {
            ["id"] = "5f0c0ffee0000004", ["name"] = "Paris ⇄ Metz", ["type"] = "IPSEC", ["status"] = live ? "CONNECTED" : "DISCONNECTED",
            ["remoteHost"] = "198.51.100.30", ["localNetworks"] = new JsonArray("10.0.100.0/24"), ["remoteNetworks"] = new JsonArray("172.23.0.0/24"),
            ["uptimeSeconds"] = live ? Up(85_000) : null
        }
    ];
}
