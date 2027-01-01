using System.Security.Cryptography;
using System.Text.Json;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>
///     What the audit chain keeps outside the database: the HMAC key of the hashes, and the head of the two chains at the last
///     intact verification (a deleted log end, even during a shutdown, shows). In the core's vault, never in the database, in a log or
///     a DTO. Without a vault (tests): in memory, without a key (SHA-256 only). Thread-safe.
/// </summary>
public sealed class AuditChainVault
{
    private static readonly CleSecret _Cle = CleSecret.DuCoeur("audit-hmac");
    private static readonly CleSecret _Tetes = CleSecret.DuCoeur("audit-tetes");
    private static readonly CleSecret _Reprise = CleSecret.DuCoeur("audit-reprise-demandee");
    private static readonly CleSecret _Absentes = CleSecret.DuCoeur("audit-fin-absente");
    private readonly ICoffreSecrets? _Coffre;
    private readonly Lock _Verrou = new();
    private Heads? _Heads;
    private bool _ResumeRequested;
    private Heads? _Missing;
    private (long Id, byte[] Hash)? _WrittenEntries;
    private (long Id, byte[] Hash)? _WrittenOutcomes;
    private int _SinceSaved;

    private AuditChainVault(ICoffreSecrets? coffre, byte[]? key, Heads? heads, bool resumeRequested = false)
    {
        _Coffre = coffre;
        _Key = key;
        _Heads = heads;
        _ResumeRequested = resumeRequested;
    }

    /// <summary>Key read again from the vault, or created and stored at the first startup; without a vault, no key.</summary>
    public static AuditChainVault ChargerOuCreer(ICoffreSecrets? coffre)
    {
        if (coffre is null)
            return new AuditChainVault(null, null, null);
        var key = coffre.Lire(_Cle) is { } texte ? Convert.FromBase64String(texte) : null;
        if (key is not { Length: AuditChain.KeyLength })
        {
            key = RandomNumberGenerator.GetBytes(AuditChain.KeyLength);
            coffre.Ecrire(_Cle, Convert.ToBase64String(key));
        }

        var heads = coffre.Lire(_Tetes) is { } json ? JsonSerializer.Deserialize<Heads>(json) : null;
        return new AuditChainVault(coffre, key, heads, coffre.Lire(_Reprise) is "1")
        {
            _Missing = coffre.Lire(_Absentes) is { } missing ? JsonSerializer.Deserialize<Heads>(missing) : null
        };
    }

    /// <summary>
    ///     Resume requested by an admin (audited action, no. 59) after a rollback: the next write of the log covers the rows
    ///     without a hash with a marker, then the request drops. Without it, those rows remain a break (chain alert).
    /// </summary>
    internal bool ResumeRequested
    {
        get
        {
            lock (_Verrou)
                return _ResumeRequested;
        }
    }

    /// <summary>Sets (true) or lifts (false) the resume request, kept in the vault.</summary>
    internal void SetResumeRequested(bool requested)
    {
        lock (_Verrou)
        {
            if (_ResumeRequested == requested)
                return;
            _ResumeRequested = requested;
            if (requested)
                _Coffre?.Ecrire(_Reprise, "1");
            else
                _Coffre?.Effacer(_Reprise);
        }
    }

    /// <summary>HMAC key of the hashes (null: SHA-256 without a key).</summary>
    internal byte[]? Key => _Key;

    private volatile byte[]? _Key;

    /// <summary>Name of the chain key in the vault (backup copy, <see cref="CoffreSecoursService" />).</summary>
    internal static CleSecret CleDeLaChaine => _Cle;

    /// <summary>
    ///     Chain key handed back by the recovery code (vault lost): stored in the vault and taken up right away; the rows signed before
    ///     the loss verify again, those written between the loss and the handover remain "signed by another key".
    /// </summary>
    internal void RestaurerCle(byte[] key)
    {
        if (key is not { Length: AuditChain.KeyLength })
            throw new ArgumentException("Clé de la chaîne de longueur inattendue.", nameof(key));
        lock (_Verrou)
        {
            _Coffre?.Ecrire(_Cle, Convert.ToBase64String(key));
            _Key = key;
        }
    }

    /// <summary>Heads (log, task outcomes) at the last intact verification; null before the first one.</summary>
    internal (byte[]? Entries, byte[]? Outcomes) KnownHeads
    {
        get
        {
            lock (_Verrou)
                return (_Heads?.Entries, _Heads?.Outcomes);
        }
    }

    /// <summary>Hash of the last row known of a chain (written by this process, otherwise kept in the vault): the next write must find it. Null: none.</summary>
    internal byte[]? LastKnown(bool outcome)
    {
        lock (_Verrou)
            return outcome ? _WrittenOutcomes?.Hash ?? _Heads?.Outcomes : _WrittenEntries?.Hash ?? _Heads?.Entries;
    }

    /// <summary>
    ///     Last known rows (log, task outcomes) that a write no longer found: the end of the log was erased. Kept in the vault, whatever is written
    ///     next, until an administrator resumes the chain (audited).
    /// </summary>
    internal (byte[]? Entries, byte[]? Outcomes) MissingHeads
    {
        get
        {
            lock (_Verrou)
                return (_Missing?.Entries, _Missing?.Outcomes);
        }
    }

    /// <summary>Notes a missing row; the first one of each chain is kept.</summary>
    internal void NoteMissing(bool outcome, byte[] hash)
    {
        lock (_Verrou)
        {
            if ((outcome ? _Missing?.Outcomes : _Missing?.Entries) is not null)
                return;
            _Missing = outcome ? new Heads(_Missing?.Entries, hash) : new Heads(hash, _Missing?.Outcomes);
            _Coffre?.Ecrire(_Absentes, JsonSerializer.Serialize(_Missing));
        }
    }

    /// <summary>The missing rows are accepted (resume asked by an administrator, database replaced) or found again.</summary>
    internal void ClearMissing()
    {
        lock (_Verrou)
        {
            if (_Missing is null)
                return;
            _Coffre?.Effacer(_Absentes);
            _Missing = null;
        }
    }

    /// <summary>Another database is in place (replacement asked by an administrator): its last rows are the known ones, those of the previous one are forgotten.</summary>
    internal void Rebase(byte[]? entries, byte[]? outcomes)
    {
        lock (_Verrou)
        {
            (_WrittenEntries, _WrittenOutcomes, _SinceSaved) = (null, null, 0);
            ClearMissing();
            _Heads = new Heads(entries, outcomes);
            _Coffre?.Ecrire(_Tetes, JsonSerializer.Serialize(_Heads));
        }
    }

    /// <summary>Last write of the log that failed: when; null: none since the startup. A line that is lost must show.</summary>
    internal DateTimeOffset? LastFailure
    {
        get
        {
            lock (_Verrou)
                return _LastFailure;
        }
        set
        {
            lock (_Verrou)
                _LastFailure = value;
        }
    }

    private DateTimeOffset? _LastFailure;

    /// <summary>
    ///     Rows kept in the vault between two writes of the head (setting "securite.audit.tete-coffre", carried over by the chain
    ///     verification); at shutdown, the head is written no matter what.
    /// </summary>
    internal int SaveEvery { get; set; } = int.Parse(Entities.Settings.AuditSettings.HeadSaveEvery.Default, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    ///     Last row written by this process in each chain, noted at each append: the verification requires seeing it
    ///     again, so an end deleted while the API is running always shows. Null: nothing written since startup.
    /// </summary>
    internal ((long Id, byte[] Hash)? Entries, (long Id, byte[] Hash)? Outcomes) WrittenHeads
    {
        get
        {
            lock (_Verrou)
                return (_WrittenEntries, _WrittenOutcomes);
        }
    }

    /// <summary>Notes a written row (after the commit); the most recent one (highest number) wins, and the head goes to the vault every N rows.</summary>
    internal void Written(bool outcome, long id, byte[] hash)
    {
        lock (_Verrou)
        {
            ref var head = ref outcome ? ref _WrittenOutcomes : ref _WrittenEntries;
            if (head is { } known && known.Id >= id)
                return;
            head = (id, hash);
            if (++_SinceSaved >= Math.Max(1, SaveEvery))
                SaveWrittenLocked();
        }
    }

    /// <summary>Writes to the vault the last rows written (API shutdown, or every N rows).</summary>
    internal void SaveWritten()
    {
        lock (_Verrou)
            SaveWrittenLocked();
    }

    private void SaveWrittenLocked()
    {
        _SinceSaved = 0;
        if (_WrittenEntries is null && _WrittenOutcomes is null)
            return;
        var heads = new Heads(_WrittenEntries?.Hash ?? _Heads?.Entries, _WrittenOutcomes?.Hash ?? _Heads?.Outcomes);
        if (_Heads is { } old && Same(old.Entries, heads.Entries) && Same(old.Outcomes, heads.Outcomes))
            return;
        _Heads = heads;
        _Coffre?.Ecrire(_Tetes, JsonSerializer.Serialize(_Heads));
    }

    /// <summary>
    ///     Keeps the heads of an intact verification (writes to the vault only if they change); a row written since, more recent,
    ///     takes precedence (never a head older than the last one written).
    /// </summary>
    internal void Remember(byte[]? entries, byte[]? outcomes)
    {
        lock (_Verrou)
        {
            entries = _WrittenEntries?.Hash ?? entries;
            outcomes = _WrittenOutcomes?.Hash ?? outcomes;
            if (_Heads is { } old && Same(old.Entries, entries) && Same(old.Outcomes, outcomes))
                return;
            _Heads = new Heads(entries, outcomes);
            _Coffre?.Ecrire(_Tetes, JsonSerializer.Serialize(_Heads));
        }
    }

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    private sealed record Heads(byte[]? Entries, byte[]? Outcomes);
}

/// <summary>At API shutdown, the last row written of each audit chain goes to the vault: an end deleted during the shutdown shows.</summary>
internal sealed class AuditHeadKeeper(AuditChainVault vault) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        vault.SaveWritten();
        return Task.CompletedTask;
    }
}
