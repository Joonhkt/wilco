using System.Globalization;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Client management in the fake Semaphore: network variables, contacts and maintenance window of the clients'
///     environments, model environment ".reference", and outputs of the "Contrôler le tunnel VPN" templates (swanctl --list-sas then ping, on the
///     fw-metz-01 firewall) and "Lire les règles du pare-feu" (template and rules file of the client between their markers), in the format of an
///     Ansible debug. Intentional differences: Boréal VPN absent, Delta ping partly lost; ACME rules with one addition, Éole ones modified and
///     incomplete; configuration of Éole and Delta differing; Iris (just imported) never checked.
/// </summary>
internal static class FakeClientChecks
{
    /// <summary>Client firewalls (inventory of the fake Semaphore).</summary>
    public const string Firewall = "fw-metz-01";

    /// <summary>Deployment model environment ("Model Semaphore environment" setting).</summary>
    public const string ModelName = ".reference";

    /// <summary>Clients whose VPN and rules are never checked in the starting history.</summary>
    public static bool NeverChecked(FakeMetzClients.Client client) => client.Code == "iris";

    /// <summary>Variables of the model environment: target version and common settings expected at each client.</summary>
    public static JsonObject ModelVariables() => new()
    {
        ["app_version"] = "1.2.0", ["backup_retention"] = 14, ["smtp_relay"] = "relay.metz.example.local", ["timezone"] = "Europe/Paris",
        ["mariadb_version"] = "10.11", ["app_url"] = "https://app.{code}.example", ["public_ips"] = new JsonArray(),
        ["maintenance_window"] = ""
    };

    /// <summary>Variables added to a client's environment: common settings (with the intentional differences), network, contacts, window.</summary>
    public static void AddVariables(JsonObject variables, FakeMetzClients.Client client)
    {
        var i = client.Index;
        variables["backup_retention"] = client.Code == "eole" ? 7 : 14;
        if (client.Code != "delta")
            variables["smtp_relay"] = "relay.metz.example.local";
        variables["timezone"] = "Europe/Paris";
        variables["mariadb_version"] = "10.11";
        if (client.Code == "acme")
            variables["sql_edition"] = "standard";
        variables["app_url"] = $"https://app.{client.Code}.example";
        variables["units"] = 10 + 5 * i;
        variables["public_ips"] = new JsonArray(PublicIp(client));
        variables["nat_rules"] = new JsonArray(new JsonObject
        {
            ["public"] = PublicIp(client) + ":443", ["private"] = $"{LanIp(client, "app")}:443", ["comment"] = "application en HTTPS"
        });
        variables["whitelist"] = new JsonArray("198.51.100.0/28", new JsonObject { ["ip"] = $"192.0.2.{50 + i}", ["comment"] = "Siège du client" });
        variables["vpn_peers"] = new JsonArray(new JsonObject
        {
            ["peer"] = Peer(client), ["networks"] = new JsonArray(RemoteNetwork(client)), ["comment"] = "Pare-feu du client"
        });
        if (FakeMetzClients.Window(client.Code) is { } window)
            variables["maintenance_window"] = window;
        if (FakeMetzClients.Contact(client.Code) is { } contact)
            variables["contacts"] = contact;
    }

    /// <summary>Log of "Contrôler le tunnel VPN": tunnel state then ping of the remote IP.</summary>
    public static IReadOnlyList<string> VpnLines(FakeMetzClients.Client client)
    {
        var lines = new List<string> { "", FakeSemaphoreScripts.Stars("TASK [État des tunnels IPsec (swanctl --list-sas)]"), $"changed: [{Firewall}]", "" };
        lines.Add(FakeSemaphoreScripts.Stars("TASK [Afficher l'état du tunnel]"));
        if (client.Code == "boreal")
        {
            // No more SA for this client: swanctl lists nothing, the ping is skipped.
            lines.AddRange([$"ok: [{Firewall}] => {{", "    \"sas.stdout_lines\": []", "}", "", FakeSemaphoreScripts.Stars("TASK [Ping de l'IP distante]"),
                $"skipping: [{Firewall}]"]);
            return lines;
        }

        var target = RemoteHost(client);
        var sa = new[]
        {
            $"{client.Code}-ipsec: #{12 + client.Index}, ESTABLISHED, IKEv2, 1a2b3c4d5e6f7a8b_i* 9c8d7e6f5a4b3c2d_r",
            $"  local  '{Firewall}' @ 203.0.113.2[4500]",
            $"  remote '{Peer(client)}' @ {Peer(client)}[4500]",
            "  AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048",
            $"  established {2655 + client.Index * 3600}s ago, rekeying in 11291s",
            $"  {client.Code}-net: #{34 + client.Index}, reqid {3 + client.Index}, INSTALLED, TUNNEL, ESP:AES_CBC-256/HMAC_SHA2_256_128",
            "    installed 1255s ago, rekeying in 2003s, expires in 2345s",
            "    in  c1d2e3f4,  12345 bytes,   100 packets,     5s ago",
            "    out c5d6e7f8,  23456 bytes,   120 packets,     5s ago",
            $"    local  {LanNetwork(client)}",
            $"    remote {RemoteNetwork(client)}"
        };
        lines.Add($"ok: [{Firewall}] => {{");
        lines.Add("    \"sas.stdout_lines\": [");
        lines.AddRange(sa.Select((l, k) => $"        \"{l}\"{(k < sa.Length - 1 ? "," : "")}"));
        lines.AddRange(["    ]", "}", "", FakeSemaphoreScripts.Stars("TASK [Ping de l'IP distante]")]);
        var received = client.Code == "delta" ? 1 : 4;
        lines.Add(received < 4 ? $"fatal: [{Firewall}]: FAILED! => {{\"changed\": true, \"rc\": 1}}" : $"changed: [{Firewall}]");
        if (received < 4)
            lines.Add("...ignoring");
        var ping = new List<string> { $"PING {target} ({target}) 56(84) bytes of data." };
        ping.AddRange(Enumerable.Range(1, received).Select(seq => $"64 bytes from {target}: icmp_seq={seq} ttl=63 time={(11.8 + seq * 0.2 + client.Index).ToString("0.0", CultureInfo.InvariantCulture)} ms"));
        var average = (12.3 + client.Index).ToString("0.0", CultureInfo.InvariantCulture);
        ping.AddRange(["", $"--- {target} ping statistics ---", $"4 packets transmitted, {received} received, {(4 - received) * 25}% packet loss, time 3004ms",
            $"rtt min/avg/max/mdev = 11.9/{average}/12.8/0.3 ms"]);
        lines.AddRange(["", FakeSemaphoreScripts.Stars("TASK [Afficher le ping]"), $"ok: [{Firewall}] => {{", "    \"ping.stdout_lines\": ["]);
        lines.AddRange(ping.Select((l, k) => $"        \"{l}\"{(k < ping.Count - 1 ? "," : "")}"));
        lines.AddRange(["    ]", "}"]);
        return lines;
    }

    /// <summary>Log of "Lire les règles du pare-feu": rendered template, then rules file of the client, between their markers.</summary>
    public static IReadOnlyList<string> FirewallLines(FakeMetzClients.Client client)
    {
        var appVm = LanIp(client, "app");
        var db = LanIp(client, "db");
        string[] model =
        [
            "#ACTION         SOURCE          DEST            PROTO   DPORT", "?SECTION NEW", $"ACCEPT          net:$WHITELIST  dmz:{appVm}  tcp     443",
            $"ACCEPT          vpn             dmz:{appVm}  tcp     443", $"ACCEPT          vpn             dmz:{db}  tcp     3306", "Ping(ACCEPT)    vpn             dmz",
            "DROP            net             all"
        ];
        var rules = client.Code switch
        {
            "acme" => [.. model[..^1], $"ACCEPT          net:192.0.2.77  dmz:{appVm}  tcp     3389    # RDP du prestataire", model[^1]],
            // Éole: the application also open in HTTP to the VPN, and no more ping from the VPN.
            "eole" => model.Select(l => l.StartsWith("ACCEPT          vpn             dmz:" + appVm, StringComparison.Ordinal) ? $"ACCEPT          vpn             dmz:{appVm}  tcp     80,443" : l)
                .Where(l => !l.StartsWith("Ping(ACCEPT)", StringComparison.Ordinal)).ToArray(),
            _ => model
        };
        var shown = new List<string> { "BEGIN firewall-model" };
        shown.AddRange(model);
        shown.Add("END firewall-model");
        shown.Add("BEGIN firewall-rules");
        shown.AddRange(rules);
        shown.Add("END firewall-rules");
        var lines = new List<string>
        {
            "", FakeSemaphoreScripts.Stars("TASK [Rendre le modèle des règles]"), $"ok: [{Firewall}]", "", FakeSemaphoreScripts.Stars("TASK [Lire /etc/firewall/rules]"),
            $"ok: [{Firewall}]", "", FakeSemaphoreScripts.Stars("TASK [Afficher les règles]"), $"ok: [{Firewall}] => {{", "    \"msg\": ["
        };
        lines.AddRange(shown.Select((l, k) => $"        \"{l}\"{(k < shown.Count - 1 ? "," : "")}"));
        lines.AddRange(["    ]", "}"]);
        return lines;
    }

    private static string PublicIp(FakeMetzClients.Client client) => $"203.0.113.{10 + client.Index}";

    private static string Peer(FakeMetzClients.Client client) => $"198.51.100.{100 + client.Index}";

    private static string RemoteNetwork(FakeMetzClients.Client client) => $"192.168.{100 + client.Index}.0/24";

    private static string RemoteHost(FakeMetzClients.Client client) => $"192.168.{100 + client.Index}.10";

    // Same address plan as the QEMU agent of the fake Proxmox Metz: SiteNet(3, vlan).{10 + vmid % 100}.
    private static string LanNetwork(FakeMetzClients.Client client) => $"{FakePveState.SiteNet(FakePveState.MetzSeed, client.Vlan)}.0/24";

    private static string LanIp(FakeMetzClients.Client client, string role) =>
        $"{FakePveState.SiteNet(FakePveState.MetzSeed, client.Vlan)}.{10 + (client.Of(role) ?? client.Vms[0]).VmId % 100}";
}
