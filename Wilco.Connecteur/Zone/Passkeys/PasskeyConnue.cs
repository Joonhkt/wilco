using System.Text.Json;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>State of a passkey known to the connector.</summary>
public enum EtatPasskey
{
    /// <summary>Registered, waiting for the countersignature of a known admin: signs nothing.</summary>
    EnAttente,

    /// <summary>Countersigned (or anchor of the connector): signs scopes.</summary>
    Active,
}

/// <summary>
///     Passkey known to the connector: its public key (not a secret), its person, its counter. <see cref="Admin" />: passkey of an admin,
///     the only one able to countersign. <see cref="Simulee" />: simulated passkey of the demo and tests, refused by the real verifier.
/// </summary>
public sealed record PasskeyConnue(
    string Id,
    string Oid,
    string Nom,
    byte[] ClePublique,
    byte[] UserHandle,
    uint Compteur,
    bool Admin,
    EtatPasskey Etat,
    DateTimeOffset Ajoutee,
    DateTimeOffset? Utilisee,
    bool Simulee,
    string? Upn = null)
{
    public override string ToString() => $"PasskeyConnue {{ Id = {Id}, Oid = {Oid}, Etat = {Etat}, Admin = {Admin}, Simulee = {Simulee} }}";
}

/// <summary>Passkeys known to the connector (public keys), pending its vault.</summary>
public interface IStockPasskeys
{
    Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct);

    /// <summary>
    ///     Writes an already decided value (replaces the one with the same id). To read and then write based on what was read, use
    ///     <see cref="ChangerAsync" />: otherwise a removal made in the meantime would be undone.
    /// </summary>
    Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct);

    Task RetirerAsync(string id, CancellationToken ct);

    /// <summary>
    ///     Removal decided in one piece, under the write lock: <paramref name="refus" /> receives all the passkeys and returns a refusal
    ///     code (nothing is removed) or null (the passkey <paramref name="id" /> is removed). Returns that code.
    /// </summary>
    Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct);

    /// <summary>
    ///     Reads, decides and writes in one piece, under the write lock: <paramref name="choix" /> receives all the passkeys and returns
    ///     the one to write (it replaces the one with the same id, or is added), or null to write nothing. Returns the passkey written, otherwise null.
    ///     Used for any write that depends on the state read (passkey still there, still pending, pending count, anchor).
    /// </summary>
    Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct);
}

/// <summary>Store in a JSON file (data folder, written in one go); a lock serializes the writes.</summary>
public sealed class StockPasskeysFichier(string chemin) : IStockPasskeys, IDisposable
{
    public void Dispose() => _Verrou.Dispose();

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };
    private readonly SemaphoreSlim _Verrou = new(1, 1);

    public async Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            return await LireAsync(ct);
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct) =>
        ModifierAsync(liste => [.. liste.Where(p => p.Id != passkey.Id), passkey], ct);

    public Task RetirerAsync(string id, CancellationToken ct) => ModifierAsync(liste => [.. liste.Where(p => p.Id != id)], ct);

    public async Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct)
    {
        string? code = null;
        await ModifierAsync(liste => (code = refus(liste)) is null ? [.. liste.Where(p => p.Id != id)] : null, ct);
        return code;
    }

    public async Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct)
    {
        PasskeyConnue? ecrite = null;
        await ModifierAsync(liste =>
        {
            ecrite = choix(liste);
            return ecrite is { } passkey ? [.. liste.Where(p => p.Id != passkey.Id), passkey] : null;
        }, ct);
        return ecrite;
    }

    /// <summary>Read, modify and write under the lock; if <paramref name="modifier" /> returns null, nothing is written.</summary>
    private async Task ModifierAsync(Func<List<PasskeyConnue>, List<PasskeyConnue>?> modifier, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            if (modifier([.. await LireAsync(ct)]) is not { } liste)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(chemin))!);
            var provisoire = chemin + ".tmp";
            await File.WriteAllBytesAsync(provisoire, JsonSerializer.SerializeToUtf8Bytes(liste, _Json), ct);
            File.Move(provisoire, chemin, true);
        }
        finally
        {
            _Verrou.Release();
        }
    }

    private async Task<IReadOnlyList<PasskeyConnue>> LireAsync(CancellationToken ct) =>
        FichierDonnees.Existe(chemin) ? JsonSerializer.Deserialize<List<PasskeyConnue>>(await File.ReadAllBytesAsync(chemin, ct), _Json) ?? [] : [];
}

/// <summary>In-memory store (tests, demo).</summary>
public sealed class StockPasskeysMemoire : IStockPasskeys
{
    private readonly ConcurrentDictionaryList _Liste = new();

    public Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<PasskeyConnue>>(_Liste.Copie());

    public Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct)
    {
        _Liste.Remplacer(passkey);
        return Task.CompletedTask;
    }

    public Task RetirerAsync(string id, CancellationToken ct)
    {
        _Liste.Retirer(id);
        return Task.CompletedTask;
    }

    public Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct) =>
        Task.FromResult(_Liste.Changer(choix));

    public Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct) =>
        Task.FromResult(_Liste.RetirerSi(id, refus));

    private sealed class ConcurrentDictionaryList
    {
        private readonly Lock _Verrou = new();
        private readonly List<PasskeyConnue> _Items = [];

        public List<PasskeyConnue> Copie()
        {
            lock (_Verrou)
                return [.. _Items];
        }

        public void Remplacer(PasskeyConnue passkey)
        {
            lock (_Verrou)
            {
                _Items.RemoveAll(p => p.Id == passkey.Id);
                _Items.Add(passkey);
            }
        }

        public void Retirer(string id)
        {
            lock (_Verrou)
                _Items.RemoveAll(p => p.Id == id);
        }

        public string? RetirerSi(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus)
        {
            lock (_Verrou)
            {
                if (refus([.. _Items]) is { } code)
                    return code;
                _Items.RemoveAll(p => p.Id == id);
                return null;
            }
        }

        public PasskeyConnue? Changer(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix)
        {
            lock (_Verrou)
            {
                if (choix([.. _Items]) is not { } passkey)
                    return null;
                _Items.RemoveAll(p => p.Id == passkey.Id);
                _Items.Add(passkey);
                return passkey;
            }
        }
    }
}
