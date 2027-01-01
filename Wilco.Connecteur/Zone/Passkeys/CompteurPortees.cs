using System.Security.Cryptography;
using System.Text.Json;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Executions made of a job scope (scheduling, recurrence, API token), counted by the connector itself: the signed number
///     is bounded here, never based on a count provided by the core (remote connector included).
/// </summary>
public interface ICompteurPortees
{
    /// <summary>
    ///     Takes one execution of the scope with key <paramref name="cle" />: true (and counted) if fewer than <paramref name="max" /> have been
    ///     made, false otherwise. The key is kept until <paramref name="fin" />.
    /// </summary>
    Task<bool> PrendreAsync(string cle, int max, DateTimeOffset fin, CancellationToken ct);

    /// <summary>True if the scope with key <paramref name="cle" /> has a count here: seen elsewhere but unknown here, its count was lost.</summary>
    Task<bool> ConnueAsync(string cle, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>Key of a scope in the counter: fingerprint of its canonical bytes (two signatures of the same scope share the number).</summary>
public static class CleCompteur
{
    public static string De(PorteePasskey portee) => Convert.ToHexStringLower(SHA256.HashData(portee.Octets()));
}

/// <summary>
///     Counter in a JSON file in the connector's data folder (written in one go, under a lock). A finished scope is dropped a week after its end, and
///     the latest end dropped is remembered: a clock that went ahead then back never gives a scope its executions again.
/// </summary>
public sealed class CompteurPorteesFichier(string chemin, TimeProvider temps) : ICompteurPortees, IDisposable
{
    private sealed record Entree(int Faites, DateTimeOffset Fin);

    /// <summary>Entry that carries the latest end dropped (no scope has this key: theirs are fingerprints).</summary>
    private const string Oubliees = "oubliees";

    private static readonly TimeSpan _Garde = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };
    private readonly SemaphoreSlim _Verrou = new(1, 1);

    public void Dispose() => _Verrou.Dispose();

    public async Task<bool> PrendreAsync(string cle, int max, DateTimeOffset fin, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            var maintenant = temps.GetUtcNow();
            var entrees = await LireAsync(ct);
            foreach (var (finie, passee) in entrees.Where(e => e.Key != Oubliees && e.Value.Fin + _Garde <= maintenant).ToList())
            {
                entrees.Remove(finie);
                if (!entrees.TryGetValue(Oubliees, out var derniere) || derniere.Fin < passee.Fin)
                    entrees[Oubliees] = new Entree(0, passee.Fin);
            }

            // Unknown, and as old as a dropped one: it may be that one, its count is not known any more.
            var faites = entrees.TryGetValue(cle, out var entree) ? entree.Faites : 0;
            if (faites >= max || (entree is null && entrees.TryGetValue(Oubliees, out var oubliee) && oubliee.Fin >= fin))
                return false;
            entrees[cle] = new Entree(faites + 1, fin);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(chemin))!);
            var provisoire = chemin + ".tmp";
            await File.WriteAllBytesAsync(provisoire, JsonSerializer.SerializeToUtf8Bytes(entrees, _Json), ct);
            File.Move(provisoire, chemin, true);
            return true;
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public async Task<bool> ConnueAsync(string cle, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            return (await LireAsync(ct)).ContainsKey(cle);
        }
        finally
        {
            _Verrou.Release();
        }
    }

    private async Task<Dictionary<string, Entree>> LireAsync(CancellationToken ct) =>
        FichierDonnees.Existe(chemin) ? JsonSerializer.Deserialize<Dictionary<string, Entree>>(await File.ReadAllBytesAsync(chemin, ct), _Json) ?? [] : [];
}

/// <summary>In-memory counter (tests, demo).</summary>
public sealed class CompteurPorteesMemoire : ICompteurPortees
{
    private readonly Dictionary<string, int> _Faites = new(StringComparer.Ordinal);
    private readonly Lock _Verrou = new();

    public Task<bool> PrendreAsync(string cle, int max, DateTimeOffset fin, CancellationToken ct)
    {
        lock (_Verrou)
        {
            var faites = _Faites.GetValueOrDefault(cle);
            if (faites >= max)
                return Task.FromResult(false);
            _Faites[cle] = faites + 1;
            return Task.FromResult(true);
        }
    }
}
