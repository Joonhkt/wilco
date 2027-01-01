using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Portail.Annuaire;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>
///     Where a kept secret goes and how its server is checked: <paramref name="Addresses" /> it may be sent to, <paramref name="Terms" /> (account,
///     port, TLS check…) that must stay the same. A secret given for a destination never serves for another one.
/// </summary>
internal sealed record SecretDestination(IReadOnlyList<string> Addresses, IReadOnlyList<string?> Terms)
{
    /// <summary>The secret may still go to <paramref name="now" />: same terms, no address gained (one lost or moved changes nothing).</summary>
    public bool Covers(SecretDestination now) => Terms.SequenceEqual(now.Terms, StringComparer.Ordinal) && now.Addresses.All(Addresses.Contains);

    public string ToText() => JsonSerializer.Serialize(this);

    /// <summary>Null: text of another shape, or without one of its two lists.</summary>
    public static SecretDestination? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<SecretDestination>(text) is { Addresses: not null, Terms: not null } destination ? destination : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Destination of each secret of the vault, read from the row that uses it (import, replacement of the database, rescue copy).</summary>
internal static class SecretDestinations
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>Settings row that holds a secret → setting that says where it goes.</summary>
    public static readonly IReadOnlyDictionary<string, SettingDefinition> BoundSettings = new Dictionary<string, SettingDefinition>(StringComparer.Ordinal)
    {
        [SecretsIntegrations.LokiRow] = LokiSettings.Url,
        [PrometheusKeyStore.RowKey] = PrometheusSettings.Url,
        [GrafanaTokenStore.RowKey] = GrafanaSettings.Url,
        [ClientDirectoryProvisioner.SecretRow] = PortailSettings.DirectoryName
    };

    /// <summary>Datacenter or PBS server: the servers its tokens go to, whoever they belong to.</summary>
    public static SecretDestination OfServer(EndpointRow row) =>
        new([row.ApiUrl, .. row.FallbackUrls], [row.VerifyTls.ToString(), row.TlsFingerprint, row.TlsCaCertificate]);

    /// <summary>Token of the datacenter itself: its servers, for its own identifier.</summary>
    public static SecretDestination Of(EndpointRow row) => OfServer(row) is var server ? server with { Terms = [.. server.Terms, row.TokenId] } : server;

    public static SecretDestination Of(IntegrationRow row)
    {
        IntegrationOptions? options;
        try
        {
            options = JsonSerializer.Deserialize<IntegrationOptions>(row.Options, _Json);
        }
        catch (JsonException)
        {
            // Unreadable options: compared as they are.
            return new SecretDestination([row.Url], [Number(row.Port), row.Username, row.Options]);
        }

        return new SecretDestination([row.Url], [Number(row.Port), row.Username, options?.Security.ToString(), options?.SkipTlsVerification.ToString()]);
    }

    public static SecretDestination Of(ReverseProxyRow row) => new([row.Address], [row.Kind, Number(row.Port), row.Username, row.SkipTlsVerification.ToString()]);

    public static SecretDestination Of(DockerKeyRow row) => new([], [row.PublicKey]);

    public static SecretDestination Of(NodeSshKeyRow row) => new([], [row.PublicKey]);

    /// <summary>
    ///     Key of the vault → its destination, for every row of the database. The tokens of the people of a datacenter follow that of its
    ///     provisioning token (<see cref="ICoffreSecrets.DuPoint" />).
    /// </summary>
    public static async Task<Dictionary<CleSecret, SecretDestination>> ReadAsync(WilcoDbContext db, CancellationToken ct)
    {
        var all = new Dictionary<CleSecret, SecretDestination>();
        foreach (var row in await db.Endpoints.AsNoTracking().ToListAsync(ct))
            (all[CleSecret.DuPointAcces(row.Id)], all[CleSecret.DuProvisionnement(row.Id)]) = (Of(row), OfServer(row));
        foreach (var row in await db.NodeManagementCards.AsNoTracking().ToListAsync(ct))
        {
            var card = new SecretDestination([NodeHardwareRules.DestinationOf(row.Kind, row.Address) ?? row.Address], [row.Username]);
            (all[CleSecret.DeLaCarte(row.DatacenterId, row.Node)], all[CleSecret.DeLAdresseDeLaCarte(row.DatacenterId, row.Node)]) = (card, card);
        }

        foreach (var row in await db.NodeSshKeys.AsNoTracking().ToListAsync(ct))
            all[CleSecret.DeLaCleSsh()] = Of(row);
        foreach (var row in await db.DockerKeys.AsNoTracking().ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.Docker, Number(row.Id)!)] = Of(row);
        foreach (var row in await db.Integrations.AsNoTracking().ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.Integrations, row.Type.ToString())] = Of(row);
        foreach (var row in await db.ReverseProxies.AsNoTracking().ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.ReverseProxies, row.Id)] = Of(row);
        foreach (var row in await db.NetworkFirewalls.AsNoTracking().ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.Firewalls, row.Id)] =
                new SecretDestination([row.Address], [row.Kind, row.Mode, Number(row.Port), row.Username, row.SkipTlsVerification.ToString()]);
        foreach (var row in await db.NetworkUnifiControllers.AsNoTracking().ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.Unifi, row.Id)] = new SecretDestination([row.Url], [row.Site, row.SkipTlsVerification.ToString()]);
        // The address of a webhook is itself in the vault: the host shown beside it stands for it.
        foreach (var row in await db.Webhooks.AsNoTracking().ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.WebhookUrl, row.Id)] =
                all[SecretsIntegrations.Cle(SecretsIntegrations.WebhookSecret, row.Id)] = new SecretDestination([row.Host], []);
        foreach (var row in await db.NotificationDestinations.AsNoTracking().Where(d => d.Route == NotificationRoute.Webhook).ToListAsync(ct))
            all[SecretsIntegrations.Cle(SecretsIntegrations.PersonalWebhookUrl, row.Id)] = new SecretDestination([row.Host], [row.OwnerId]);

        var addresses = BoundSettings.Values.Select(d => d.Key).ToList();
        var saved = await db.AppSettings.AsNoTracking().Where(s => addresses.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, ct);
        foreach (var (row, address) in BoundSettings)
            all[SecretsIntegrations.Cle(SecretsIntegrations.Settings, row)] =
                new SecretDestination([BoundSecretRules.Origin(saved.GetValueOrDefault(address.Key, address.Default))], []);
        // The key of the AI provider only goes to its provider, whatever the database says.
        all[SecretsIntegrations.Cle(SecretsIntegrations.Ia, Services.AiKeyStore.RowKey)] = new SecretDestination([], []);
        return all;
    }

    /// <summary>
    ///     Secrets of the vault that the database would now send elsewhere than where they were given for, those of a row unknown until now
    ///     included (left under its identifier, they were never given for it).
    /// </summary>
    public static IEnumerable<CleSecret> Moved(Dictionary<CleSecret, SecretDestination> before, Dictionary<CleSecret, SecretDestination> now, ICoffreSecrets vault)
    {
        foreach (var (key, destination) in now)
            if (!before.TryGetValue(key, out var was) || !was.Covers(destination))
            {
                yield return key;
                if (key.Sorte == SorteSecret.Provisionnement)
                    foreach (var person in vault.DuPoint(key.PointAcces).Where(k => k.Sorte is SorteSecret.Personne or SorteSecret.Identite))
                        yield return person;
            }
    }

    /// <summary>Secrets whose row the database no longer has (a datacenter: those of its people too).</summary>
    public static IEnumerable<CleSecret> Removed(Dictionary<CleSecret, SecretDestination> before, Dictionary<CleSecret, SecretDestination> now, ICoffreSecrets vault) =>
        before.Keys.Where(k => !now.ContainsKey(k)).SelectMany(k => k.Sorte == SorteSecret.Provisionnement ? vault.DuPoint(k.PointAcces) : [k]);

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
///     Secrets taken out of the vault just before a commit: at no moment does a new address stand beside the previous secret. Not committed: they are
///     put back.
/// </summary>
internal sealed class VaultErasure(ICoffreSecrets vault)
{
    private readonly List<(CleSecret Key, string Value)> _Erased = [];

    public int Count => _Erased.Count;

    public void Erase(IEnumerable<CleSecret> keys)
    {
        foreach (var key in keys)
            if (vault.Lire(key) is { Length: > 0 } value)
            {
                _Erased.Add((key, value));
                vault.Effacer(key);
            }
    }

    public void PutBack()
    {
        foreach (var (key, value) in _Erased)
            vault.Ecrire(key, value);
        _Erased.Clear();
    }
}
