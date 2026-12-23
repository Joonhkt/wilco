using Entities.Resources;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP reads of AI, connectors, settings and common, against the fake Proxmox: a short text like
///     the API, never an error, and never the value of a secret (AI key, secret and address of a webhook, secret of a provider, directory
///     password).
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string SecretWebhookUrl = "http://fake-services.test/hook/AAA-TOKEN-IN-THE-ADDRESS";
    private const string SecretWebhook = "webhook-secret-ZZZ-9981";
    private const string SecretProvider = "provider-client-secret-QQQ-7742";
    private const string SecretDirectory = "directory-bind-password-WWW-5513";
    private const string SecretAiKey = "sk-ant-api03-AI-KEY-SECRET-VVV-3320-xxxx";

    private async Task SeedSettingsSecretsAsync()
    {
        using var scope = _Factory.Services.CreateScope();
        var user = AppUser.System;
        await scope.ServiceProvider.GetRequiredService<IWebhookService>().SaveAsync(null,
            new WebhookRequest { Name = "secret-hook-mcp", Format = WebhookFormat.Json, Url = SecretWebhookUrl, Secret = SecretWebhook }, user, CancellationToken.None);
        var store = scope.ServiceProvider.GetRequiredService<ISignInMethodStore>();
        await store.AddProviderAsync(new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO MCP", Issuer = "https://idp.example.com", ClientId = "client-sso-mcp", Secret = SecretProvider,
            SecretExpiresOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(40)), Scopes = "openid profile", GroupsClaim = "groups"
        }, user, CancellationToken.None);
        await store.SetDirectoryAsync(new DirectorySettingsRequest
        {
            Server = "ldap.example.com", BindUser = "cn=reader,dc=example,dc=com", Password = SecretDirectory, BaseDn = "dc=example,dc=com"
        }, user, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IAiExplainService>().SetKeyAsync(SecretAiKey, user, CancellationToken.None);
    }

    [Test]
    public async Task LectReglagesSecrets_WhenTheSettingsHoldSecrets_ShouldShowSetOrNotSetAndNeverTheirValue()
    {
        await SeedSettingsSecretsAsync();
        await using var mcp = await ConnectAsync(_Token);

        var hooks = await TextAsync(mcp, "list_webhooks", []);
        var methods = await TextAsync(mcp, "get_sign_in_method", []);
        var status = await TextAsync(mcp, "get_ai_status", []);
        var rules = await TextAsync(mcp, "get_notification_rule", []);
        var address = await TextAsync(mcp, "get_public_address", []);
        var everything = string.Join('\n', hooks, methods, status, rules, address);

        Assert.Multiple(() =>
        {
            Assert.That(hooks, Does.Contain("secret-hook-mcp").And.Contain("fake-services.test").And.Contain("Has secret"));
            Assert.That(methods, Does.Contain("client-sso-mcp").And.Contain("ldap.example.com").And.Contain("Has secret").And.Contain(Messages.Mcp_Prop_HasPassword));
            Assert.That(status, Does.Contain(Messages.Mcp_Prop_Available));
            foreach (var secret in new[] { SecretWebhookUrl, "AAA-TOKEN-IN-THE-ADDRESS", SecretWebhook, SecretProvider, SecretDirectory, SecretAiKey })
                Assert.That(everything, Does.Not.Contain(secret), "valeur de secret rendue : " + secret);
        });
    }

    [Test]
    public async Task LectReglagesReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_ai_status", []), ("list_ai_conversations", []), ("get_notification_rule", []), ("get_notification_rule_pending", []),
                     ("get_notification_silence", dc), ("get_public_address", []), ("get_sign_in_method", []), ("get_probe_alerts", []), ("get_probe_config", []),
                     ("list_trash", []), ("list_webhooks", []), ("list_my_ssh_key", [])
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_notification_rule"], Does.Contain("Events"));
            Assert.That(answers["get_probe_config"], Does.Contain("Sha256"));
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task LectReglagesConnectors_WhenNothingIsSetUp_ShouldRefuseInPlainTextNotWithAnException()
    {
        await using var mcp = await ConnectAsync(_Token);

        var texts = new List<string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_connector_projects", []), ("get_connector_semaphore_readiness", []), ("get_connector_registry_readiness", []),
                     ("get_connector_templates", new() { ["projectId"] = 1 }), ("get_connector_environments", new() { ["projectId"] = 1 }),
                     ("get_connector_tasks", new() { ["projectId"] = 1 }), ("get_connector_task", new() { ["projectId"] = 1, ["taskId"] = 1 }),
                     ("get_connector_task_output", new() { ["projectId"] = 1, ["taskId"] = 1 }), ("get_connector_connections", []), ("get_connector_monitors", []),
                     ("preview_probe_migration", []), ("get_probe_status", [])
                 })
            texts.Add(Text(await mcp.CallToolAsync(tool, args)));

        Assert.That(texts, Has.All.Not.Empty.And.All.Not.Contain("An error occurred"));
        Assert.That(texts.Last(), Does.Contain("Gatus"), "sondes sans Gatus réglé : le refus de l'API, en clair");
    }

    [Test]
    public async Task LectReglagesTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("list_webhooks").And.Contain("get_sign_in_method").And.Contain("get_connector_tasks").And.Contain("get_ai_load_advice"));
            Assert.That(read, Does.Not.Contain("list_webhooks"), "webhooks : rôle de gestion des intégrations");
            Assert.That(read, Does.Not.Contain("get_sign_in_method"), "méthodes de connexion : rôle de gestion des réglages");
            Assert.That(read, Does.Not.Contain("get_connector_tasks"), "connecteurs : rôle de gestion des intégrations");
            Assert.That(all, Does.Not.Contain("delete_ai").And.Not.Contain("retry_ai"), "les actions de l'IA qui écrivent n'ont pas d'outil");
        });
    }
}
