using System.Text.Json;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Scopes revoked by the core and scopes seen by the remote connector, kept in the data folder
///     (<c>portees-revoquees.json</c>, written in one go): a revocation survives a restart, until the end of the scope. The last
///     contact with the core is noted there: after a disconnection longer than the offline window, every scope seen before is revoked (a
///     revocation from the core may have been lost). Without a path: in memory (tests, demo).
/// </summary>
public sealed class RevocationsPortees(string? chemin, TimeProvider temps) : IDisposable
{
    /// <summary>Maximum number of scopes in a revocation order.</summary>
    public const int ParOrdreMax = 1000;

    /// <summary>Longest time a revocation is kept, even if the announced end is further away.</summary>
    private static readonly TimeSpan _GardeMax = TimeSpan.FromDays(366);

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };
    private readonly SemaphoreSlim _Verrou = new(1, 1);
    private Etat? _Etat;

    /// <summary>Content of the file.</summary>
    private sealed class Etat
    {
        public Dictionary<string, DateTimeOffset> Revoquees { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTimeOffset> Vues { get; set; } = new(StringComparer.Ordinal);
        public DateTimeOffset? Contact { get; set; }
    }

    public void Dispose() => _Verrou.Dispose();

    /// <summary>True if the scope with identifier <paramref name="id" /> is revoked.</summary>
    public async Task<bool> RevoqueeAsync(string id, CancellationToken ct) => await AvecAsync(e => (e.Revoquees.ContainsKey(id), false), ct);

    /// <summary>True if the scope was already accepted, by this startup or an earlier one.</summary>
    public async Task<bool> DejaVueAsync(string id, CancellationToken ct) => await AvecAsync(e => (e.Vues.ContainsKey(id), false), ct);

    /// <summary>Notes an accepted scope (its first sight counts for the offline window).</summary>
    public Task VueAsync(string id, DateTimeOffset fin, CancellationToken ct) =>
        AvecAsync(e => (true, e.Vues.TryAdd(id, Borne(fin))), ct);

    /// <summary>Revokes scopes (verified order from the core); an already revoked scope does not change.</summary>
    public Task RevoquerAsync(IEnumerable<PorteeRevoquee> portees, CancellationToken ct) =>
        AvecAsync(e =>
        {
            var change = false;
            foreach (var portee in portees.Where(p => p.Id.Length == 64 && p.Id.All(char.IsAsciiHexDigitLower)))
                change |= e.Revoquees.TryAdd(portee.Id, Borne(portee.Fin));
            return (true, change);
        }, ct);

    /// <summary>
    ///     Link opened with the core: if the last contact is older than <paramref name="horsLigneMax" />, every scope seen before is
    ///     revoked; returns their number. The contact is noted now.
    /// </summary>
    public Task<int> LienOuvertAsync(TimeSpan horsLigneMax, CancellationToken ct) =>
        AvecAsync(e =>
        {
            var maintenant = temps.GetUtcNow();
            var revoquees = 0;
            if (e.Contact is { } contact && maintenant - contact > horsLigneMax)
                foreach (var (id, fin) in e.Vues)
                    if (e.Revoquees.TryAdd(id, fin))
                        revoquees++;
            e.Contact = maintenant;
            return (revoquees, true);
        }, ct);

    /// <summary>Contact with the core noted now (end of a link).</summary>
    public Task ContactAsync(CancellationToken ct) => AvecAsync(e =>
    {
        e.Contact = temps.GetUtcNow();
        return (true, true);
    }, ct);

    private DateTimeOffset Borne(DateTimeOffset fin) => fin > temps.GetUtcNow() + _GardeMax ? temps.GetUtcNow() + _GardeMax : fin;

    private async Task<T> AvecAsync<T>(Func<Etat, (T Valeur, bool Ecrire)> faire, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            var etat = _Etat ??= Lire();
            var maintenant = temps.GetUtcNow();
            var purge = Purger(etat.Revoquees, maintenant) | Purger(etat.Vues, maintenant);
            var (valeur, ecrire) = faire(etat);
            if ((ecrire || purge) && chemin is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(chemin))!);
                var provisoire = chemin + ".tmp";
                await File.WriteAllBytesAsync(provisoire, JsonSerializer.SerializeToUtf8Bytes(etat, _Json), ct);
                File.Move(provisoire, chemin, true);
            }

            return valeur;
        }
        finally
        {
            _Verrou.Release();
        }
    }

    private Etat Lire()
    {
        if (chemin is null || !FichierDonnees.Existe(chemin))
            return new Etat();
        // Unreadable file: we do not start again from an empty state (revocations would be lost); the host stops on the error.
        var etat = JsonSerializer.Deserialize<Etat>(File.ReadAllBytes(chemin), _Json) ?? throw new InvalidDataException(chemin);
        etat.Revoquees = new Dictionary<string, DateTimeOffset>(etat.Revoquees, StringComparer.Ordinal);
        etat.Vues = new Dictionary<string, DateTimeOffset>(etat.Vues, StringComparer.Ordinal);
        return etat;
    }

    private static bool Purger(Dictionary<string, DateTimeOffset> entrees, DateTimeOffset maintenant)
    {
        var finies = entrees.Where(e => e.Value <= maintenant).Select(e => e.Key).ToList();
        foreach (var finie in finies)
            entrees.Remove(finie);
        return finies.Count > 0;
    }
}
