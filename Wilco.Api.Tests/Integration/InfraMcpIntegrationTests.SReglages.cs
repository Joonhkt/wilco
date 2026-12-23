using System.Collections.Concurrent;
using System.IO.Compression;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Settings and integrations" against the fake Proxmox: reads without secrets, settings written like the screen
///     (security and address refused to a key, Steering group only), name retyped before removing a key, and no secret given (AI key,
///     tokens, passwords) in an answer, the audit or the log; each refusal leaves a "MCP outil" trace.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task SReglagesReads_WhenTheTokenReads_ShouldAnswerShortLinesWithoutSecrets()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var reads = new Dictionary<string, string>();
        foreach (var tool in new[] { "get_ai_key", "get_configuration_transfer", "get_configuration_transfer_demo", "get_grafana", "test_grafana", "list_integrations",
                     "get_loki", "test_loki", "list_pilotage_settings", "get_prometheus_collect", "list_settings" })
            reads[tool] = await TextAsync(mcp, tool, tool.StartsWith("list_", StringComparison.Ordinal) ? new() { ["limit"] = 500 } : []);
        var health = await TextAsync(mcp, "list_settings", new() { ["group"] = "santé", ["limit"] = 2 });
        var refused = await reader.CallToolAsync("list_settings", new Dictionary<string, object?>());
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(reads.Values.Where(t => t.TrimStart().StartsWith('{')), Is.Empty, "jamais de JSON");
            Assert.That(reads["list_settings"], Does.Contain("jobs.recents.max"));
            Assert.That(reads["list_pilotage_settings"], Does.Contain("pilotage.cout.ram").And.Not.Contain("jobs.recents.max"));
            Assert.That(health.Split('\n'), Has.Length.EqualTo(3), "deux lignes puis « et N de plus »");
            Assert.That(reads["list_integrations"], Does.Contain("Smtp").And.Contain("Teams"));
            Assert.That(reads["get_configuration_transfer"], Does.Contain("reglages"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP list_settings"), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task SReglagesWrites_WhenAllowedOrNot_ShouldActLikeTheScreenRefuseWhatTheApiRefusesAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var set = await TextAsync(mcp, "set_setting", new() { ["key"] = "jobs.recents.max", ["value"] = "52" });
        var stale = await mcp.CallToolAsync("set_setting", new Dictionary<string, object?> { ["key"] = "jobs.recents.max", ["value"] = "53", ["expectedValue"] = "40" });
        var reset = await TextAsync(mcp, "reset_setting", new() { ["key"] = "jobs.recents.max" });
        var security = await mcp.CallToolAsync("set_setting", new Dictionary<string, object?> { ["key"] = "securite.configuration.import-max", ["value"] = "60" });
        var address = await mcp.CallToolAsync("set_setting", new Dictionary<string, object?> { ["key"] = global::Entities.Settings.SecuritySettings.PublicAddress.Key, ["value"] = "https://x.example" });
        var cost = await TextAsync(mcp, "set_pilotage_setting", new() { ["key"] = "pilotage.cout.ram", ["value"] = "3" });
        var costBack = await TextAsync(mcp, "reset_pilotage_setting", new() { ["key"] = "pilotage.cout.ram" });
        var unknown = await mcp.CallToolAsync("reset_pilotage_setting", new Dictionary<string, object?> { ["key"] = "nexiste.pas" });
        var notPilotage = await mcp.CallToolAsync("set_pilotage_setting", new Dictionary<string, object?> { ["key"] = "jobs.recents.max", ["value"] = "52" });
        var notReader = await reader.CallToolAsync("set_setting", new Dictionary<string, object?> { ["key"] = "jobs.recents.max", ["value"] = "52" });
        var wrongCollect = await mcp.CallToolAsync("delete_prometheus_collect", new Dictionary<string, object?> { ["confirmName"] = "autre" });
        var collect = await TextAsync(mcp, "delete_prometheus_collect", new() { ["confirmName"] = "Prometheus" });
        var export = await TextAsync(mcp, "export_configuration_transfer", new() { ["parts"] = new[] { "themes" } });
        var verified = await TextAsync(mcp, "verify_configuration_transfer", new() { ["contentBase64"] = export.Split('\n')[^1].Trim() });
        var demo = await mcp.CallToolAsync("load_configuration_transfer_demo", new Dictionary<string, object?>());
        var push = await mcp.CallToolAsync("push_grafana", new Dictionary<string, object?>());
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(set, Does.Contain(": fait.").And.Contain("52"));
            Assert.That(Text(stale), Does.Contain("52"), "changé depuis : refusé avec la valeur en service");
            Assert.That(reset, Does.Contain("52"), "la valeur d'avant est rendue");
            Assert.That(security.IsError is true && address.IsError is true && notPilotage.IsError is true && notReader.IsError is true, Is.True);
            Assert.That(cost, Does.Contain(": fait.").And.Contain("3"));
            Assert.That(costBack, Does.Contain(": fait."));
            Assert.That(Text(wrongCollect), Does.Contain("Non confirmé"));
            Assert.That(collect, Does.Contain(": fait."));
            Assert.That(export, Does.Contain("themes"));
            Assert.That(verified, Does.Contain("themes"), "bilan de la vérification, rien d'écrit");
            Assert.That(demo.IsError is true && push.IsError is true, Is.True, "hors démo ; Grafana pas réglé");
            foreach (var tool in new[] { "set_setting", "set_pilotage_setting", "delete_prometheus_collect" })
                Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == $"MCP {tool}"), Is.True, $"refus de {tool} tracé");
            Assert.That(audit.Any(a => a.Action == AuditActions.SettingUpdate && a.EntityId == "jobs.recents.max"), Is.True, "écriture auditée comme l'écran");
            // Unknown key = "Paramètre refusé", no longer "Accès refusé HTTP 404".
            Assert.That(unknown.IsError is true && audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP reset_pilotage_setting"), Is.True);
        });
    }

    [Test]
    public async Task SReglagesSecrets_WhenASecretIsGiven_ShouldNeverReturnAuditOrLogIt()
    {
        const string aiKey = "sk-ant-cle-mcp-0123456789-secrete";
        const string grafanaToken = "glsa_Jeton-Grafana-42";
        const string lokiSecret = "Secret-Loki-42";
        const string semaphoreToken = "Jeton-Semaphore-42";
        const string password = "Mot-De-Passe-Export-42";
        var logs = new SecretLogCapture();
        await using var host = _Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        await using var mcp = await ConnectAsync(host, _Token);

        var results = new List<CallToolResult>
        {
            await mcp.CallToolAsync("set_ai_key", new Dictionary<string, object?> { ["key"] = aiKey }),
            await mcp.CallToolAsync("set_ai_key", new Dictionary<string, object?> { ["key"] = aiKey + " espace" }),
            await mcp.CallToolAsync("set_grafana_token", new Dictionary<string, object?> { ["token"] = grafanaToken }),
            await mcp.CallToolAsync("set_grafana_token", new Dictionary<string, object?> { ["token"] = grafanaToken + " espace" }),
            await mcp.CallToolAsync("set_loki_secret", new Dictionary<string, object?> { ["secret"] = lokiSecret }),
            await mcp.CallToolAsync("save_integration", new Dictionary<string, object?> { ["type"] = "Semaphore", ["enabled"] = false, ["url"] = "http://127.0.0.1:9", ["secret"] = semaphoreToken }),
            await mcp.CallToolAsync("test_integration", new Dictionary<string, object?> { ["type"] = "Semaphore" }),
            await mcp.CallToolAsync("list_integrations", new Dictionary<string, object?>()),
            await mcp.CallToolAsync("get_ai_key", new Dictionary<string, object?>()),
            await mcp.CallToolAsync("get_grafana", new Dictionary<string, object?>()),
            await mcp.CallToolAsync("get_loki", new Dictionary<string, object?>()),
        };
        var export = await mcp.CallToolAsync("export_configuration_transfer", new Dictionary<string, object?> { ["parts"] = new[] { "integrations", "reglages" } });
        results.Add(export);
        results.Add(await mcp.CallToolAsync("verify_configuration_transfer", new Dictionary<string, object?> { ["contentBase64"] = Text(export).Split('\n')[^1].Trim(), ["password"] = password }));
        var wrongKey = await mcp.CallToolAsync("delete_ai_key", new Dictionary<string, object?> { ["confirmName"] = "autre" });
        var removed = await mcp.CallToolAsync("delete_ai_key", new Dictionary<string, object?> { ["confirmName"] = "Claude" });
        results.Add(await mcp.CallToolAsync("save_integration", new Dictionary<string, object?> { ["type"] = "Semaphore", ["forgetCredential"] = true }));
        using var zip = new ZipArchive(new MemoryStream(Convert.FromBase64String(Text(export).Split('\n')[^1].Trim())));
        var exportZip = string.Concat(zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));

        var secrets = new[] { aiKey, grafanaToken, lokiSecret, semaphoreToken, password };
        var audit = await AuditAsync();
        var texts = results.Concat([wrongKey, removed]).Select(Text).Concat(logs.Messages).Append(exportZip)
            .Concat(audit.SelectMany(a => new[] { a.Details, a.DetailParts, a.EntityName, a.EntityId }));
        Assert.Multiple(() =>
        {
            Assert.That(results[0].IsError, Is.Not.True, Text(results[0]));
            Assert.That(results[1].IsError is true && results[3].IsError is true, Is.True, "secret refusé : erreur sans le secret");
            Assert.That(Text(results[7]), Does.Contain("Semaphore"), "intégration relue : secret défini, sans sa valeur");
            Assert.That(Text(wrongKey), Does.Contain("Non confirmé"));
            Assert.That(removed.IsError, Is.Not.True, Text(removed));
            Assert.That(logs.Messages, Is.Not.Empty, "journal capturé");
            Assert.That(texts.Where(t => t is not null && secrets.Any(s => t.Contains(s, StringComparison.Ordinal))), Is.Empty,
                "aucun secret dans une réponse, l'export, l'audit ou le journal");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_ai_key"), Is.True);
        });
    }

    private static async Task<McpClient> ConnectAsync(WebApplicationFactory<Program> host, string token)
    {
        var http = host.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    /// <summary>Everything the API writes to the log (messages and exceptions), at the levels the configuration lets through.</summary>
    private sealed class SecretLogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _Messages = new();

        public IReadOnlyList<string> Messages => [.. _Messages];

        public ILogger CreateLogger(string categoryName) => new Logger(_Messages);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue(formatter(state, exception) + " " + exception);
        }
    }
}
