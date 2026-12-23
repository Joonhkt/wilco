namespace Wilco.FakePve;

/// <summary>
///     Host consistency (Health): apt repositories, time, DNS and accounts (2FA), in the real Proxmox VE 9 format. Deliberate anomalies
///     for the demo: the node with chrony stopped (second node of the first fake cluster) is 42 s ahead; root@pam has no 2FA (in the lively
///     demo, on the second fake cluster only: one chosen point, not the same three times). The first fake cluster has a subscription and
///     follows the enterprise repository, the second follows the no-subscription repository.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Clock lead of the node with chrony stopped (<see cref="Services" />).</summary>
    internal const int ClockDriftSeconds = 42;

    /// <summary>Repositories of the node as "repos" (SSH key) set them, otherwise the initial ones.</summary>
    internal Dictionary<string, object?> AptRepositoriesSet(string node)
    {
        lock (_Lock)
            return HostSetup(node).Repos is { } repos ? WithRepos(AptRepositories(node), repos) : AptRepositories(node);
    }

    /// <summary>GET /nodes/{node}/apt/repositories: a deb822 file and the "standard-repos" list (status 1 enabled, 0 disabled, absent: not configured).</summary>
    internal Dictionary<string, object?> AptRepositories(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var enterprise = Options.Seed == 1;
            var (uri, component) = enterprise
                ? ("https://enterprise.proxmox.com/debian/pve", "pve-enterprise")
                : ("http://download.proxmox.com/debian/pve", "pve-no-subscription");
            var path = enterprise ? "/etc/apt/sources.list.d/pve-enterprise.sources" : "/etc/apt/sources.list.d/proxmox.sources";
            return new Dictionary<string, object?>
            {
                ["digest"] = "8c1d0b6e5f4a3b2c1d0e9f8a7b6c5d4e3f2a1b0c",
                ["errors"] = Array.Empty<object>(),
                ["infos"] = new[] { new Dictionary<string, object?> { ["path"] = path, ["index"] = 0, ["kind"] = "origin", ["message"] = "Proxmox" } },
                ["files"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["path"] = path, ["file-type"] = "sources", ["digest"] = new[] { 140, 29, 11, 110 },
                        ["repositories"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["Types"] = new[] { "deb" }, ["URIs"] = new[] { uri }, ["Suites"] = new[] { "trixie" }, ["Components"] = new[] { component },
                                ["Enabled"] = 1, ["FileType"] = "sources", ["Comment"] = "",
                                ["Options"] = new[] { new Dictionary<string, object?> { ["Key"] = "Signed-By", ["Values"] = new[] { "/usr/share/keyrings/proxmox-archive-keyring.gpg" } } }
                            }
                        }
                    }
                },
                ["standard-repos"] = new[]
                {
                    Standard("enterprise", "Enterprise", enterprise ? 1 : 0),
                    Standard("no-subscription", "No-Subscription", enterprise ? null : 1),
                    Standard("test", "Test", null),
                    Standard("ceph-squid-enterprise", "Ceph Squid Enterprise", null),
                    Standard("ceph-squid-no-subscription", "Ceph Squid No-Subscription", null),
                    Standard("ceph-squid-test", "Ceph Squid Test", null)
                }
            };
        }

        static Dictionary<string, object?> Standard(string handle, string name, int? status)
        {
            var repo = new Dictionary<string, object?> { ["handle"] = handle, ["name"] = name, ["description"] = $"{name} repository." };
            if (status is { } s)
                repo["status"] = s;
            return repo;
        }
    }

    /// <summary>GET /nodes/{node}/time: time (epoch), local time (epoch shifted by the time zone) and time zone.</summary>
    internal Dictionary<string, object?> NodeTime(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var drift = Options.Seed == 1 && _Nodes.Count > 1 && _Nodes[1].Name == node ? ClockDriftSeconds : 0;
            var now = DateTimeOffset.UtcNow.AddSeconds(drift);
            return new Dictionary<string, object?>
            {
                ["time"] = now.ToUnixTimeSeconds(), ["localtime"] = now.ToUnixTimeSeconds() + (long)ParisOffset(now).TotalSeconds, ["timezone"] = "Europe/Paris"
            };
        }

        static TimeSpan ParisOffset(DateTimeOffset now)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris").GetUtcOffset(now);
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeSpan.FromHours(1);
            }
        }
    }

    /// <summary>GET /nodes/{node}/dns: same servers and same search domain on all the nodes of a fake cluster.</summary>
    internal Dictionary<string, object?> NodeDns(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            return new Dictionary<string, object?> { ["search"] = "demo.example.local", ["dns1"] = $"{SiteNet(Options.Seed, 0)}.1", ["dns2"] = "1.1.1.1" };
        }
    }

    /// <summary>
    ///     GET /access/users: accounts of the fake cluster (root@pam, an administrator, a disabled account); where root@pam has no 2FA, a
    ///     service account of the pve realm without 2FA or login ("Enforce 2FA on the realm").
    /// </summary>
    internal List<Dictionary<string, object?>> AccessUsers()
    {
        List<Dictionary<string, object?>> users =
        [
            new() { ["userid"] = "root@pam", ["enable"] = 1, ["expire"] = 0, ["realm-type"] = "pam", ["email"] = "root@demo.example.local" },
            new() { ["userid"] = "admin@pve", ["enable"] = 1, ["expire"] = 0, ["realm-type"] = "pve", ["firstname"] = "Admin" },
            new() { ["userid"] = "ancien@pve", ["enable"] = 0, ["expire"] = 0, ["realm-type"] = "pve" }
        ];
        if (!(Options.LiveDemo && Options.Seed != NoRootTwoFactorSeed))
            users.Add(new() { ["userid"] = "svc-backup@pve", ["enable"] = 1, ["expire"] = 0, ["realm-type"] = "pve" });
        return users;
    }

    /// <summary>Fake cluster of the lively demo whose root@pam has no 2FA (Lyon, the test one); outside the lively demo, all of them.</summary>
    internal const int NoRootTwoFactorSeed = 2;

    /// <summary>
    ///     GET /access/tfa: second factors per account (admin@pve with TOTP, with recovery codes; root@pam with TOTP except on the fake
    ///     cluster of the anomaly, <see cref="NoRootTwoFactorSeed" />).
    /// </summary>
    internal List<Dictionary<string, object?>> AccessTfa()
    {
        var tfa = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["userid"] = "admin@pve",
                ["entries"] = new[]
                {
                    new Dictionary<string, object?> { ["id"] = "totp-2f1c9e", ["type"] = "totp", ["description"] = "Téléphone", ["created"] = 1_760_000_000, ["enable"] = 1 },
                    new Dictionary<string, object?> { ["id"] = "recovery", ["type"] = "recovery", ["description"] = "", ["created"] = 1_760_000_000 }
                }
            }
        };
        if (Options.LiveDemo && Options.Seed != NoRootTwoFactorSeed)
            tfa.Add(new()
            {
                ["userid"] = "root@pam",
                ["entries"] = new[]
                {
                    new Dictionary<string, object?> { ["id"] = "totp-9a4d27", ["type"] = "totp", ["description"] = "Coffre de l'équipe", ["created"] = 1_760_000_000, ["enable"] = 1 }
                }
            });
        return tfa;
    }

    /// <summary>2FA enforced per realm (PUT /access/domains/{realm}, <c>tfa</c>).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _RealmTfa = new(StringComparer.Ordinal);

    /// <summary>GET /access/domains: the two original realms, with the 2FA enforced since (<c>tfa</c>).</summary>
    internal List<Dictionary<string, object?>> AccessDomains()
    {
        List<Dictionary<string, object?>> domains =
        [
            new() { ["realm"] = "pam", ["type"] = "pam", ["comment"] = "Linux PAM standard authentication" },
            new() { ["realm"] = "pve", ["type"] = "pve", ["comment"] = "Proxmox VE authentication server" }
        ];
        foreach (var domain in domains)
        {
            if (domain["realm"] is string realm && _RealmTfa.TryGetValue(realm, out var tfa))
                domain["tfa"] = tfa;
        }

        return domains;
    }

    /// <summary>Test: 2FA enforced on the realm (<c>tfa</c>), null without it.</summary>
    public string? RealmTwoFactor(string realm) => _RealmTfa.GetValueOrDefault(realm);

    /// <summary>Test: the account is active (not disabled by PUT <c>enable=0</c>).</summary>
    public bool UserEnabled(string userid) => !_DisabledUsers.GetValueOrDefault(userid);

    /// <summary>GET /access/domains/{realm}: one realm; unknown: 500 "domain '…' does not exist" like Proxmox.</summary>
    internal Dictionary<string, object?> AccessDomain(string realm) =>
        AccessDomains().FirstOrDefault(d => Equals(d["realm"], realm)) ?? throw new FakePveException(500, $"domain '{realm}' does not exist");

    /// <summary>PUT /access/domains/{realm}: only <c>tfa</c> is kept ("type=oath" or "type=yubico…", checked like Proxmox).</summary>
    internal IResult UpdateDomain(string realm, IReadOnlyDictionary<string, string>? form)
    {
        AccessDomain(realm);
        if (form is not null && form.TryGetValue("tfa", out var tfa))
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(tfa, "^type=(oath|yubico)(,.*)?$"))
                throw new FakePveException(400, "Parameter verification failed. (tfa)");
            _RealmTfa[realm] = tfa;
        }

        return FakePveApp.Data(null);
    }
}

/// <summary>Routes of the host consistency of the fake Proxmox (FakePveState.Coherence); apt/versions and network: Resilience, Noeuds.</summary>
internal static class FakePveCoherenceApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/apt/repositories", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.AptRepositoriesSet(node))));
        api.MapGet("/nodes/{node}/time", (string node) => FakePveApp.Data(state.NodeTime(node)));
        api.MapGet("/nodes/{node}/dns", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.NodeDns(node))));
        api.MapGet("/access/users", () => FakePveApp.Data(state.Audited("/access/groups", state.AccessUsersNow)));
        api.MapPut("/access/users/{userid}", async (string userid, HttpRequest request) => state.UpdateUser(userid, await FakePveApp.FormAsync(request)));
        api.MapGet("/access/tfa", () => FakePveApp.Data(state.Audited("/access/groups", state.AccessTfaWithRoot)));
        api.MapGet("/access/domains", () => FakePveApp.Data(state.AccessDomains()));
        api.MapGet("/access/domains/{realm}", (string realm) => FakePveApp.Data(state.AccessDomain(realm)));
        api.MapPut("/access/domains/{realm}", async (string realm, HttpRequest request) => state.UpdateDomain(realm, await FakePveApp.FormAsync(request)));
    }
}
