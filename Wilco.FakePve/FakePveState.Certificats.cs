using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Node certificates (renewal on all nodes, datacenter page): on the first fake cluster, the second node has ACME
///     configured (GET /nodes/{nœud}/config: acmedomain0) and presents a Let's Encrypt certificate (pveproxy-ssl.pem); the others, the
///     cluster's self-signed certificate (pve-ssl.pem). A renewal (ACME task, or "updatecerts" of the SSH key) gives a new
///     certificate: new fingerprint, expiry pushed back (90 days with ACME, 2 years self-signed).
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, (int Count, DateTimeOffset At)> _CertRenewals = new(StringComparer.Ordinal);

    // Certificates page: imported certificates (POST certificates/custom), ACME domains set (PUT config), ACME accounts and plugins.
    private readonly Dictionary<string, (string Subject, DateTimeOffset NotAfter)> _CustomCerts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _AcmeDomains = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _StartallDelays = new(StringComparer.Ordinal);
    /// <summary>ACME accounts: name → directory (the "default" account is on the production directory, like a real account already there).</summary>
    private readonly Dictionary<string, string> _AcmeAccounts = new() { ["default"] = AcmeProduction };

    private const string AcmeProduction = "https://acme-v02.api.letsencrypt.org/directory";
    private readonly Dictionary<string, Dictionary<string, object?>> _AcmePlugins = new(StringComparer.Ordinal);

    /// <summary>ACME configured on this node (under lock): the second node of the first fake cluster, or a domain set by PUT config.</summary>
    private bool AcmeNode(string node) => _AcmeDomains.ContainsKey(node) || (Options.Seed == 1 && _Nodes.Count >= 3 && _Nodes[1].Name == node);

    /// <summary>PUT /nodes/{nœud}/config (acme, acmedomain0): ACME domain set; an empty domain removes it.</summary>
    internal void SetNodeConfig(string node, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (form.TryGetValue("acmedomain0", out var domain) && domain.StartsWith("domain=", StringComparison.Ordinal))
                _AcmeDomains[node] = domain;
            else if (form.ContainsKey("acmedomain0"))
                _AcmeDomains.Remove(node);
            if (form.TryGetValue("acme", out var account) && !_AcmeAccounts.ContainsKey(account.Replace("account=", "", StringComparison.Ordinal)))
                throw new FakePveException(500, $"ACME account '{account}' does not exist");
        }
    }

    /// <summary>POST /nodes/{nœud}/certificates/custom: PEM certificate and key; without "force", refused if a custom certificate exists.</summary>
    internal List<Dictionary<string, object?>> CustomCertificate(string node, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (!form.TryGetValue("certificates", out var pem) || !pem.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
                throw new FakePveException(500, "unable to parse certificate");
            if (!form.TryGetValue("key", out var key) || !key.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
                throw new FakePveException(500, "unable to parse key");
            if ((_CustomCerts.ContainsKey(node) || AcmeNode(node)) && form.GetValueOrDefault("force") != "1")
                throw new FakePveException(500, "Custom certificate exists but 'force' is not set.");
            _CustomCerts[node] = ($"/CN={node}.example.com", DateTimeOffset.UtcNow.AddDays(365));
            _AcmeDomains.Remove(node);
            Renewed(node);
            return CertificateList(node);
        }
    }

    internal List<Dictionary<string, object?>> AcmeAccounts()
    {
        lock (_Lock)
            return [.. _AcmeAccounts.Keys.Select(a => new Dictionary<string, object?> { ["name"] = a })];
    }

    /// <summary>GET /cluster/acme/account/{nom}: the account (account, directory, location, tos); unknown: 500, like Proxmox.</summary>
    internal Dictionary<string, object?> AcmeAccount(string name)
    {
        lock (_Lock)
        {
            if (!_AcmeAccounts.TryGetValue(name, out var directory))
                throw new FakePveException(500, $"ACME account config file '{name}' does not exist.");
            return new Dictionary<string, object?>
            {
                ["account"] = new Dictionary<string, object?> { ["status"] = "valid", ["contact"] = new[] { "mailto:admin@example.com" } },
                ["directory"] = directory,
                ["location"] = $"{directory.Replace("/directory", "", StringComparison.Ordinal)}/acme/acct/{Math.Abs(name.GetHashCode(StringComparison.Ordinal))}",
                ["tos"] = "https://letsencrypt.org/documents/LE-SA-v1.4-April-3-2024.pdf"
            };
        }
    }

    /// <summary>POST /cluster/acme/account: account registration task (name, contact); name already taken: 500.</summary>
    internal string AddAcmeAccount(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            var name = form.GetValueOrDefault("name") ?? "default";
            if (_AcmeAccounts.ContainsKey(name))
                throw new FakePveException(500, $"ACME account config file '{name}' already exists.");
            if (string.IsNullOrEmpty(form.GetValueOrDefault("contact")))
                throw new FakePveException(400, "Parameter verification failed.");
            _AcmeAccounts[name] = form.GetValueOrDefault("directory") is { Length: > 0 } directory ? directory : AcmeProduction;
            return NewTask(_Nodes[0].Name, "acmeregister", name, () => { }, "Registering new ACME account..");
        }
    }

    internal List<Dictionary<string, object?>> AcmePlugins()
    {
        lock (_Lock)
            return [.. _AcmePlugins.Values];
    }

    /// <summary>POST /cluster/acme/plugins (id, type, api, data) or PUT /cluster/acme/plugins/{id} (api, data).</summary>
    internal void SetAcmePlugin(string id, IReadOnlyDictionary<string, string> form, bool create)
    {
        lock (_Lock)
        {
            if (create == _AcmePlugins.ContainsKey(id))
                throw new FakePveException(500, create ? $"ACME plugin ID '{id}' already exists" : $"ACME plugin '{id}' not defined");
            _AcmePlugins[id] = new Dictionary<string, object?> { ["plugin"] = id, ["type"] = "dns", ["api"] = form.GetValueOrDefault("api") };
        }
    }

    /// <summary>GET /nodes/{nœud}/config: ACME domain on the ACME node, nothing otherwise (absent keys take their default).</summary>
    internal Dictionary<string, object?> NodeConfig(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var config = AcmeNode(node)
                ? new Dictionary<string, object?> { ["acme"] = "account=default", ["acmedomain0"] = _AcmeDomains.GetValueOrDefault(node, $"domain={node}.example.com"), ["digest"] = "f00d" }
                : new Dictionary<string, object?> { ["digest"] = "f00d" };
            // Number like Proxmox ("startall-onboot-delay": 30), absent when not set.
            if (_StartallDelays.TryGetValue(node, out var delay))
                config["startall-onboot-delay"] = delay;
            return config;
        }
    }

    /// <summary>Startup delay of the node's VMs ("startall-onboot-delay", in seconds), for the bulk start tests.</summary>
    public void SetStartallDelay(string node, int seconds)
    {
        lock (_Lock)
            _StartallDelays[node] = seconds;
    }

    /// <summary>
    ///     PUT (renew; without "force", refused more than 30 days before expiry) or POST (order) /nodes/{nœud}/certificates/acme/certificate:
    ///     task that installs the new certificate. Without ACME configured: 500 like Proxmox.
    /// </summary>
    internal string AcmeCertificate(string node, bool renew, bool force)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (!AcmeNode(node))
                throw new FakePveException(500, "No ACME domains defined for this node.");
            if (renew && !force && CertificateNotAfter(node) > DateTimeOffset.UtcNow.AddDays(30))
                throw new FakePveException(500, "Certificate does not expire within the next 30 days, and 'force' is not set.");
            return NewTask(node, renew ? "acmerenew" : "acmenewcert", "", () => Renewed(node), "Loading ACME account details");
        }
    }

    /// <summary>"updatecerts" of the SSH key: self-signed certificate regenerated.</summary>
    internal FakeShellAnswer UpdateCerts(string node)
    {
        lock (_Lock)
        {
            Renewed(node);
            return new FakeShellAnswer(0, ["(re)generate node files", "generate new node certificate", "merge authorized SSH keys", "certs=renewed"]);
        }
    }

    private void Renewed(string node) => _CertRenewals[node] = (_CertRenewals.GetValueOrDefault(node).Count + 1, DateTimeOffset.UtcNow);

    private DateTimeOffset CertificateNotAfter(string node)
    {
        if (_CertRenewals.TryGetValue(node, out var renewed))
            return renewed.At + (AcmeNode(node) ? TimeSpan.FromDays(90) : TimeSpan.FromDays(730));
        // The last node has a certificate that expires soon, for the Health page.
        if (_Nodes[^1].Name == node && !Options.LiveDemo)
            return DateTimeOffset.UtcNow.AddDays(12);
        return DateTimeOffset.UtcNow.AddDays(AcmeNode(node) ? Options.AcmeCertificateDays : 600);
    }

    /// <summary>
    ///     SHA-256 fingerprint specific to the node, the file and its renewal, in the Proxmox format (hexadecimal separated by ":"); the
    ///     original one of pve-ssl.pem does not change. An ACME renewal does not touch pve-ssl.pem.
    /// </summary>
    private string CertificateFingerprint(string node, string file)
    {
        var count = file == "pve-ssl.pem" && AcmeNode(node) ? 0 : _CertRenewals.GetValueOrDefault(node).Count;
        var seed = $"{Options.ClusterName}/{node}" + (file == "pve-ssl.pem" ? "" : "/" + file)
                   + (count == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"/{count}"));
        return string.Join(':', SHA256.HashData(Encoding.UTF8.GetBytes(seed)).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    /// <summary>GET /nodes/{nœud}/certificates/info (under lock): cluster authority, node certificate, and the ACME one if configured.</summary>
    private List<Dictionary<string, object?>> CertificateList(string node)
    {
        var notAfter = CertificateNotAfter(node).ToUnixTimeSeconds();
        var acme = AcmeNode(node);
        var list = new List<Dictionary<string, object?>>
        {
            new() { ["filename"] = "pve-root-ca.pem", ["subject"] = "/CN=Proxmox Virtual Environment", ["notafter"] = DateTimeOffset.UtcNow.AddYears(8).ToUnixTimeSeconds() },
            new()
            {
                ["filename"] = "pve-ssl.pem", ["subject"] = $"/OU=PVE Cluster Node/O=Proxmox Virtual Environment/CN={node}.example.com",
                ["notafter"] = acme ? DateTimeOffset.UtcNow.AddDays(600).ToUnixTimeSeconds() : notAfter, ["fingerprint"] = CertificateFingerprint(node, "pve-ssl.pem")
            }
        };
        if (!acme && _CustomCerts.TryGetValue(node, out var custom))
            list.Add(new Dictionary<string, object?>
            {
                ["filename"] = "pveproxy-ssl.pem", ["subject"] = custom.Subject, ["issuer"] = "/O=Example/CN=Example Issuing CA",
                ["notafter"] = custom.NotAfter.ToUnixTimeSeconds(), ["san"] = new[] { $"{node}.example.com" },
                ["fingerprint"] = CertificateFingerprint(node, "pveproxy-ssl.pem")
            });
        if (acme)
            list.Add(new Dictionary<string, object?>
            {
                ["filename"] = "pveproxy-ssl.pem", ["subject"] = $"/CN={node}.example.com", ["issuer"] = "/C=US/O=Let's Encrypt/CN=R11", ["notafter"] = notAfter,
                ["san"] = new[] { $"{node}.example.com" }, ["fingerprint"] = CertificateFingerprint(node, "pveproxy-ssl.pem")
            });
        return list;
    }
}

/// <summary>Certificate routes (FakePveState.Certificats): node configuration (ACME) and ACME order or renewal.</summary>
internal static class FakePveCertificatsApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/config", (string node) => FakePveApp.Data(state.NodeConfig(node)));
        api.MapPut("/nodes/{node}/config", async (string node, HttpRequest request) =>
        {
            state.SetNodeConfig(node, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPost("/nodes/{node}/certificates/custom", async (string node, HttpRequest request) =>
            FakePveApp.Data(state.CustomCertificate(node, await FakePveApp.FormAsync(request))));
        api.MapGet("/cluster/acme/account", () => FakePveApp.Data(state.AcmeAccounts()));
        api.MapGet("/cluster/acme/account/{name}", (string name) => FakePveApp.Data(state.AcmeAccount(name)));
        api.MapPost("/cluster/acme/account", async (HttpRequest request) => FakePveApp.Data(state.AddAcmeAccount(await FakePveApp.FormAsync(request))));
        api.MapGet("/cluster/acme/tos", () => FakePveApp.Data("https://letsencrypt.org/documents/LE-SA-v1.4-April-3-2024.pdf"));
        api.MapGet("/cluster/acme/plugins", () => FakePveApp.Data(state.AcmePlugins()));
        api.MapPost("/cluster/acme/plugins", async (HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.SetAcmePlugin(form.GetValueOrDefault("id") ?? "", form, create: true);
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/acme/plugins/{id}", async (string id, HttpRequest request) =>
        {
            state.SetAcmePlugin(id, await FakePveApp.FormAsync(request), create: false);
            return FakePveApp.Data(null);
        });
        api.MapPost("/nodes/{node}/certificates/acme/certificate", (string node) => FakePveApp.Data(state.AcmeCertificate(node, renew: false, force: false)));
        api.MapPut("/nodes/{node}/certificates/acme/certificate", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            return FakePveApp.Data(state.AcmeCertificate(node, renew: true, force: form.GetValueOrDefault("force") == "1"));
        });
    }
}
