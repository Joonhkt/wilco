using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Services;

/// <summary>
///     The encryption key that Proxmox generated for a PBS storage, kept in the vault before it is shown and for a short time ("stockage.ajout.cle"):
///     when the answer that carried it did not arrive, the next try of the same person gives it back.
/// </summary>
internal sealed class StorageKeptKeys(ICoffreSecrets vault, ISettingsService settings, TimeProvider time, ILogger<StorageKeptKeys> logger) : BackgroundService
{
    private const string Column = "Stockages.CleARendre";

    /// <summary>Pause between two searches for the keys whose time is over.</summary>
    private static readonly TimeSpan _Search = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>What the vault holds: the key, and the attempt it belongs to. <paramref name="Until" />: Unix seconds.</summary>
    private sealed record Kept(string Key, string Person, string Server, string Datastore, string Namespace, long Until)
    {
        public bool IsFor(string? server, string? datastore, string? @namespace) =>
            Server == Trimmed(server) && Datastore == Trimmed(datastore) && Namespace == Trimmed(@namespace);

        public override string ToString() => $"{nameof(Kept)} {{ Key = *** }}";
    }

    /// <summary>Keeps <paramref name="key" /> for the person who added the storage; never fails: the answer in progress still carries the key.</summary>
    public void Keep(string datacenterId, StorageAddRequest request, AppUser user, string key)
    {
        // Without a fingerprint, nothing could prove later that Proxmox still has this key.
        if (!user.IsPerson || PbsEncryptionRules.ReadKey(key).Fingerprint is null)
            return;
        var minutes = Math.Max(1, settings.GetInteger(StorageSettings.KeyMinutes));
        var kept = new Kept(key, user.Id, Trimmed(request.Server), Trimmed(request.Datastore), Trimmed(request.Namespace),
            time.GetUtcNow().AddMinutes(minutes).ToUnixTimeSeconds());
        try
        {
            vault.Ecrire(Entry(datacenterId, request.Id), JsonSerializer.Serialize(kept, _Json));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Encryption key of storage {Storage} not kept in the vault", request.Id);
        }
    }

    /// <summary>The key of a former try, for the same person and the same place, while Proxmox still has this very key on this storage.</summary>
    public async Task<string?> FindAsync(ProxmoxClient reader, string datacenterId, StorageAddRequest request, AppUser user, CancellationToken ct)
    {
        if (!user.IsPerson || Read(Entry(datacenterId, request.Id)) is not { } kept || kept.Person != user.Id
            || !kept.IsFor(request.Server, request.Datastore, request.Namespace))
            return null;
        var config = await reader.GetAsync<JsonElement>($"storage/{Uri.EscapeDataString(request.Id.Trim())}", ct: ct);
        string? Field(string name) => config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return PbsEncryptionRules.ReadKey(kept.Key).Fingerprint is { } fingerprint && fingerprint == PbsEncryptionRules.Fingerprint(Field("encryption-key"))
               && kept.IsFor(Field("server"), Field("datastore"), Field("namespace"))
            ? kept.Key
            : null;
    }

    /// <summary>Takes out of the vault the keys whose time is over, and those that cannot be read.</summary>
    internal void ForgetExpired()
    {
        foreach (var entry in vault.OfIntegration(Column).Where(entry => Read(entry) is null))
            vault.Effacer(entry);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_Search, time, stoppingToken);
                ForgetExpired();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            // An exception escaping from here would stop the API.
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Encryption keys whose time is over still in the vault");
            }
        }
    }

    /// <summary>What is kept there and still valid, otherwise null.</summary>
    private Kept? Read(CleSecret entry)
    {
        try
        {
            return vault.Lire(entry) is { } text && JsonSerializer.Deserialize<Kept>(text, _Json) is { Key: not null } kept
                                                 && kept.Until > time.GetUtcNow().ToUnixTimeSeconds()
                ? kept
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CleSecret Entry(string datacenterId, string storage) => SecretsIntegrations.Cle(Column, $"{datacenterId}:{storage.Trim()}");

    private static string Trimmed(string? value) => value?.Trim() ?? "";
}
