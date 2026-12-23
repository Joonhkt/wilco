using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Integrations;

/// <summary>Test mailbox found behind the SMTP server: name and address of its web UI.</summary>
public sealed record TestMailboxInfo(TestMailboxKind Kind, string Name, string Url);

/// <summary>
///     Tells whether the SMTP server is a test mailbox (Mailpit, MailHog): mails stay there, nothing goes out. Probes the web UI, never
///     a public host, with no action other than two GET reads.
/// </summary>
public interface ITestMailboxProbe
{
    /// <summary>Test mailbox behind this SMTP server, or null (public host, no response, other service). Never throws.</summary>
    Task<TestMailboxInfo?> DetectAsync(string? host, CancellationToken ct);

    /// <summary>Same lookup for the saved and active mail service; null if it is not.</summary>
    Task<TestMailboxInfo?> ForConfiguredMailAsync(CancellationToken ct);
}

internal sealed class TestMailboxProbe(IHttpClientFactory http, ISettingsService settings, IIntegrationStore store, IMemoryCache cache, ILogger<TestMailboxProbe> logger)
    : ITestMailboxProbe
{
    public const string HttpClientName = "test-mailbox";

    public async Task<TestMailboxInfo?> ForConfiguredMailAsync(CancellationToken ct)
    {
        var smtp = await store.GetAsync(IntegrationType.Smtp, ct);
        return smtp.IsReady ? await DetectAsync(smtp.Url, ct) : null;
    }

    public async Task<TestMailboxInfo?> DetectAsync(string? host, CancellationToken ct)
    {
        if (!TestMailbox.IsPrivateHost(host))
            return null;
        var port = (int)settings.GetInteger(NotificationsSettings.TestMailboxPort);
        // Key = server + port: a change of settings redoes the lookup right away; the result (even "no") is kept.
        var key = $"test-mailbox|{host!.Trim().ToLowerInvariant()}|{port}";
        if (cache.TryGetValue(key, out TestMailboxInfo? known))
            return known;

        var found = await ProbeAsync(host.Trim(), port, ct);
        // A cancellation by the caller is not an answer: nothing is kept.
        if (!ct.IsCancellationRequested)
            cache.Set(key, found, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(NotificationsSettings.TestMailboxCacheMinutes))));
        return found;
    }

    /// <summary>
    ///     Server addresses at connection: only the private ones (<see cref="TestMailbox.IsPrivateAddress" />), refused if none remains. An internal name
    ///     (a single word, .internal, .local, .lan) that resolves only to a public or link-local address is never probed.
    /// </summary>
    internal static async Task<System.Net.IPAddress[]> ResolvePrivateAsync(string host, Func<string, CancellationToken, Task<System.Net.IPAddress[]>> resolve, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        var bare = host.Trim('[', ']');
        var addresses = System.Net.IPAddress.TryParse(bare, out var literal) ? [literal] : await resolve(bare, ct).WaitAsync(ct);
        // Dual-stack or .local name: one private address is enough, the connection is only made to the private addresses returned.
        var privateOnes = addresses.Where(TestMailbox.IsPrivateAddress).ToArray();
        if (privateOnes.Length == 0)
            throw new HttpRequestException(Entities.Localization.Text.F(Entities.Resources.Messages.Error_Outbound_Forbidden, bare));
        return privateOnes;
    }

    /// <summary>Probe handler: never any redirect or proxy, and each connection rechecks the resolved address.</summary>
    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = async (context, ct) =>
            await WebhookSender.ConnectAddressesAsync(await ResolvePrivateAsync(context.DnsEndPoint.Host, (host, token) => System.Net.Dns.GetHostAddressesAsync(host, token), ct),
                context.DnsEndPoint.Port, ct)
    };

    private async Task<TestMailboxInfo?> ProbeAsync(string host, int port, CancellationToken ct)
    {
        var url = TestMailbox.WebUrl(host, port);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(NotificationsSettings.TestMailboxTimeoutSeconds))));
        try
        {
            var client = http.CreateClient(HttpClientName);
            foreach (var path in new[] { TestMailbox.MailpitPath, TestMailbox.MailHogPath })
            {
                using var response = await client.GetAsync(new Uri(url.TrimEnd('/') + path), HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if (!response.IsSuccessStatusCode)
                    continue;
                await using var stream = await OutboundHttp.ReadBoundedAsync(response.Content, 256 * 1024, limit.Token);
                using var reader = new StreamReader(stream);
                if (TestMailbox.Recognize(path, await reader.ReadToEndAsync(limit.Token)) is { } kind)
                    return new TestMailboxInfo(kind, TestMailbox.Name(kind), url);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            logger.LogDebug("Boîte d'essai : pas de réponse de {Url} ({Reason})", url, ex.Message);
        }

        return null;
    }
}
