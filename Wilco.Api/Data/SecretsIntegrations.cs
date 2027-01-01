using Entities.Interfaces;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>
///     Integration secrets in the connector vault: the database column stays empty (<c>""</c>:
///     "in the vault", <c>null</c>: no secret) except in rollback (<c>Wilco:VaultBackToDatabase</c>), where it is also
///     written, encrypted. Reading: inherited column (not transferred yet) first, otherwise the vault. Never logs a secret.
/// </summary>
internal sealed class SecretsIntegrations(IEncryptionService encryption, ICoffreSecrets coffre, IOptions<WilcoOptions> options)
{
    public const string Integrations = "Integrations.Secret";
    public const string ReverseProxies = "ReverseProxies.Secret";
    public const string WebhookUrl = "Webhooks.Url";
    public const string WebhookSecret = "Webhooks.Secret";
    public const string PersonalWebhookUrl = "NotificationDestinations.Url";
    public const string Firewalls = "NetworkFirewalls.Secret";
    public const string Unifi = "NetworkUnifiControllers.ApiKey";
    public const string Docker = "DockerKeys.PrivateKey";
    public const string Settings = "AppSettings.Value";
    public const string Ia = Settings;

    /// <summary>Settings row (<see cref="Ia" /> column) that names in the vault the Loki password or token.</summary>
    public const string LokiRow = "systeme.loki.identifiant";

    public static CleSecret Cle(string colonne, string id) => CleSecret.DeLIntegration(colonne, id);

    /// <summary>Stores <paramref name="secret" /> into the vault; returns the column value: <c>""</c>, or the encrypted secret in rollback.</summary>
    public string Ranger(string colonne, string id, string secret)
    {
        Ecrire(colonne, id, secret);
        return Colonne(secret);
    }

    /// <summary>Column value alone, for a row saved with <see cref="VaultSaveExtensions.SaveWithVaultAsync" />: the vault follows with <see cref="Ecrire" />.</summary>
    public string Colonne(string secret) => options.Value.VaultBackToDatabase ? encryption.Encrypt(secret)! : "";

    public void Ecrire(string colonne, string id, string secret) => coffre.Ecrire(Cle(colonne, id), secret);

    /// <summary>Removes the secret from the vault (secret erased, row deleted).</summary>
    public void Effacer(string colonne, string id) => coffre.Effacer(Cle(colonne, id));

    /// <summary>
    ///     Secret in clear text (in memory only): inherited column decrypted if it is filled (a column that cannot be decrypted throws as
    ///     before), otherwise the vault; <c>null</c> without a secret.
    /// </summary>
    public string? Lire(string colonne, string id, string? stored) =>
        stored is null ? null : stored.Length > 0 ? encryption.Decrypt(stored) : coffre.Lire(Cle(colonne, id));
}
