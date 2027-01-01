using System.Globalization;
using System.Security.Cryptography;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>
///     One-off transfer of the zone secrets (tokens of the datacenters and PBS servers, maintenance SSH key, passwords of the management
///     cards, integration secrets: <see cref="SecretsIntegrations" />) from the core database to the connector vault,
///     then erasure from the database. Idempotent: run at each startup after the migrations (and after a configuration
///     import), it only touches the columns still filled. Each secret is read back from the vault before its column is erased: a
///     vault that does not write leaves the database intact. Rollback: <see cref="RetourBaseAsync" />.
/// </summary>
internal sealed class CoffreTransfert(IDbContextFactory<WilcoDbContext> contexts, IEncryptionService encryption, ICoffreSecrets coffre,
    ILogger<CoffreTransfert> logger)
{
    /// <summary>
    ///     Stores into the vault each secret still in the database (access point tokens, maintenance SSH key, management card passwords)
    ///     and empties its column; returns the number of secrets transferred.
    /// </summary>
    public async Task<int> TransfererAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var endpoints = await db.Endpoints.Where(e => e.TokenSecret != "").ToListAsync(ct);
        foreach (var row in endpoints)
            row.TokenSecret = Ranger(CleSecret.DuPointAcces(row.Id), row.TokenSecret);
        var keys = await db.NodeSshKeys.Where(k => k.PrivateKey != "").ToListAsync(ct);
        foreach (var row in keys)
            row.PrivateKey = Ranger(CleSecret.DeLaCleSsh(), row.PrivateKey);
        var cards = await db.NodeManagementCards.Where(c => c.Password != "").ToListAsync(ct);
        foreach (var row in cards)
            row.Password = Ranger(CleSecret.DeLaCarte(row.DatacenterId, row.Node), row.Password);

        var integrations = 0;
        foreach (var colonne in _Integrations)
            integrations += await colonne.TransfererAsync(db, RangerLisible, ct);

        var count = endpoints.Count + keys.Count + cards.Count + integrations;
        if (count > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Coffre : {Endpoints} jeton(s) de point d'accès, {Keys} clé(s) SSH, {Cards} mot(s) de passe de carte, {Integrations} secret(s) d'intégration transféré(s) de la base au coffre, colonnes effacées",
                endpoints.Count, keys.Count, cards.Count, integrations);
        }

        return count;
    }

    /// <summary>Decrypts a column, stores it into the vault, reads it back; returns the emptied column
    /// (a different read-back leaves the whole database intact).</summary>
    private string Ranger(CleSecret cle, string colonne)
    {
        var secret = encryption.Decrypt(colonne);
        if (coffre.Lire(cle) is { Length: > 0 } kept && kept != secret)
            logger.LogWarning("Coffre : {Cle} avait un autre secret, remplacé par celui de la base : à ressaisir si ce n'est pas le bon", cle);
        coffre.Ecrire(cle, secret);
        if (coffre.Lire(cle) != secret)
            throw new InvalidOperationException($"Coffre : relecture différente pour {cle}, base laissée intacte.");
        return "";
    }

    /// <summary>
    ///     Like <see cref="Ranger" />, but an integration secret that cannot be decrypted (master key changed) stays in the database, flagged on
    ///     screen as before ("to enter again"), instead of stopping the startup; returns <c>null</c> in this case.
    /// </summary>
    private string? RangerLisible(CleSecret cle, string colonne)
    {
        try
        {
            return Ranger(cle, colonne);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            logger.LogWarning("Coffre : secret {Cle} indéchiffrable, laissé en base (à ressaisir)", cle);
            return null;
        }
    }

    /// <summary>
    ///     Rollback (before redeploying a version from before the vault): copies back into the database, encrypted with the master key, each vault secret
    ///     whose column is empty. The vault keeps its secrets. Returns the number of secrets copied back.
    /// </summary>
    public async Task<int> RetourBaseAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var copies = 0;
        foreach (var row in await db.Endpoints.Where(e => e.TokenSecret == "").ToListAsync(ct))
            if (Recopier(CleSecret.DuPointAcces(row.Id)) is { } chiffre)
                (row.TokenSecret, copies) = (chiffre, copies + 1);
        foreach (var row in await db.NodeSshKeys.Where(k => k.PrivateKey == "").ToListAsync(ct))
            if (Recopier(CleSecret.DeLaCleSsh()) is { } chiffre)
                (row.PrivateKey, copies) = (chiffre, copies + 1);
        foreach (var row in await db.NodeManagementCards.Where(c => c.Password == "").ToListAsync(ct))
            if (Recopier(CleSecret.DeLaCarte(row.DatacenterId, row.Node)) is { } chiffre)
                (row.Password, copies) = (chiffre, copies + 1);
        foreach (var colonne in _Integrations)
            copies += await colonne.RetourAsync(db, Recopier, ct);

        if (copies > 0)
            await db.SaveChangesAsync(ct);
        logger.LogWarning("Coffre : retour arrière, {Count} secret(s) recopié(s) du coffre vers la base", copies);
        return copies;
    }

    /// <summary>Vault secret encrypted with the master key, or <c>null</c> if it is not there.</summary>
    /// <summary>
    ///     Secrets the vault may hold, according to the database rows (same columns as the transfer) and the core secrets
    ///     (audit chain key, maintenance signing key): the backup copy reads them and puts them back.
    /// </summary>
    internal async Task<IReadOnlyList<CleSecret>> ClesConnuesAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var cles = new List<CleSecret> { AuditChainVault.CleDeLaChaine, CleSecret.DeLaSignature(), CleSecret.DeLaCleSsh() };
        foreach (var endpoint in await db.Endpoints.Select(e => e.Id).ToListAsync(ct))
            cles.Add(CleSecret.DuPointAcces(endpoint));
        foreach (var card in await db.NodeManagementCards.Select(c => new { c.DatacenterId, c.Node }).ToListAsync(ct))
            cles.AddRange([CleSecret.DeLaCarte(card.DatacenterId, card.Node), CleSecret.DeLAdresseDeLaCarte(card.DatacenterId, card.Node)]);
        foreach (var colonne in _Integrations)
            cles.AddRange(await colonne.ClesAsync(db, ct));
        return [.. cles.DistinctBy(c => c.Texte, StringComparer.Ordinal)];
    }

    private string? Recopier(CleSecret cle) => coffre.Lire(cle) is { Length: > 0 } secret ? encryption.Encrypt(secret)! : null;

    /// <summary>Secret columns of the integrations, each with the row that names its secret in the vault.</summary>
    private static readonly IColonneSecrete[] _Integrations =
    [
        new ColonneSecrete<IntegrationRow>(SecretsIntegrations.Integrations, db => db.Integrations, r => r.Type.ToString(), r => r.Secret, (r, v) => r.Secret = v),
        new ColonneSecrete<ReverseProxyRow>(SecretsIntegrations.ReverseProxies, db => db.ReverseProxies, r => r.Id, r => r.Secret, (r, v) => r.Secret = v),
        new ColonneSecrete<WebhookRow>(SecretsIntegrations.WebhookUrl, db => db.Webhooks, r => r.Id, r => r.Url, (r, v) => r.Url = v),
        new ColonneSecrete<WebhookRow>(SecretsIntegrations.WebhookSecret, db => db.Webhooks, r => r.Id, r => r.Secret, (r, v) => r.Secret = v),
        new ColonneSecrete<NotificationDestinationRow>(SecretsIntegrations.PersonalWebhookUrl, db => db.NotificationDestinations.Where(d => d.Route == NotificationRoute.Webhook),
            r => r.Id, r => r.Url, (r, v) => r.Url = v),
        new ColonneSecrete<NetworkFirewallRow>(SecretsIntegrations.Firewalls, db => db.NetworkFirewalls, r => r.Id, r => r.Secret, (r, v) => r.Secret = v),
        new ColonneSecrete<NetworkUnifiRow>(SecretsIntegrations.Unifi, db => db.NetworkUnifiControllers, r => r.Id, r => r.ApiKey, (r, v) => r.ApiKey = v),
        new ColonneSecrete<DockerKeyRow>(SecretsIntegrations.Docker, db => db.DockerKeys, r => r.Id.ToString(CultureInfo.InvariantCulture), r => r.PrivateKey,
            (r, v) => r.PrivateKey = v),
        new ColonneSecrete<SettingRow>(SecretsIntegrations.Ia, db => db.AppSettings.Where(s => s.Key == AiKeyStore.RowKey || s.Key == SecretsIntegrations.LokiRow), r => r.Key, r => r.Value,
            (r, v) => r.Value = v),
        // Prometheus and Grafana access tokens, secret of the client directory (same column, other rows).
        new ColonneSecrete<SettingRow>(SecretsIntegrations.Settings, db => db.AppSettings.Where(s => s.Key == Modules.Prometheus.PrometheusKeyStore.RowKey
                || s.Key == Modules.Grafana.GrafanaTokenStore.RowKey || s.Key == Portail.Annuaire.ClientDirectoryProvisioner.SecretRow), r => r.Key,
            r => r.Value, (r, v) => r.Value = v)
    ];

    private interface IColonneSecrete
    {
        /// <summary>Stores each filled value into the vault (<paramref name="ranger" />: new value, or <c>null</c> to leave it).</summary>
        Task<int> TransfererAsync(WilcoDbContext db, Func<CleSecret, string, string?> ranger, CancellationToken ct);

        /// <summary>Copies back into the database each vault secret whose value is empty (<paramref name="recopier" />: encrypted, or <c>null</c>).</summary>
        Task<int> RetourAsync(WilcoDbContext db, Func<CleSecret, string?> recopier, CancellationToken ct);

        Task<IEnumerable<CleSecret>> ClesAsync(WilcoDbContext db, CancellationToken ct);
    }

    private sealed record ColonneSecrete<T>(string Nom, Func<WilcoDbContext, IQueryable<T>> Lignes, Func<T, string> Id, Func<T, string?> Valeur,
        Action<T, string> Poser) : IColonneSecrete where T : class
    {
        public async Task<int> TransfererAsync(WilcoDbContext db, Func<CleSecret, string, string?> ranger, CancellationToken ct)
        {
            var count = 0;
            foreach (var row in await Lignes(db).ToListAsync(ct))
                if (Valeur(row) is { Length: > 0 } colonne && ranger(SecretsIntegrations.Cle(Nom, Id(row)), colonne) is { } vide)
                {
                    Poser(row, vide);
                    count++;
                }

            return count;
        }

        public async Task<IEnumerable<CleSecret>> ClesAsync(WilcoDbContext db, CancellationToken ct) =>
            // Null column: no secret, removed on purpose; one left in an older copy never comes back.
            (await Lignes(db).ToListAsync(ct)).Where(row => Valeur(row) is not null).Select(row => SecretsIntegrations.Cle(Nom, Id(row)));

        public async Task<int> RetourAsync(WilcoDbContext db, Func<CleSecret, string?> recopier, CancellationToken ct)
        {
            var count = 0;
            foreach (var row in await Lignes(db).ToListAsync(ct))
                if (Valeur(row) is "" && recopier(SecretsIntegrations.Cle(Nom, Id(row))) is { } chiffre)
                {
                    Poser(row, chiffre);
                    count++;
                }

            return count;
        }
    }
}
