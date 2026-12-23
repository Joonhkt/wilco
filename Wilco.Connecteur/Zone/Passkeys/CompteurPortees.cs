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
}

/// <summary>Key of a scope in the counter: fingerprint of its canonical bytes (two signatures of the same scope share the number).</summary>
public static class CleCompteur
{
    public static string De(PorteePasskey portee) => Convert.ToHexStringLower(SHA256.HashData(portee.Octets()));
}

/// <summary>Counter in a JSON file in the connector's data folder (written in one go, under a lock); finished scopes are dropped.</summary>
public sealed class CompteurPorteesFichier(string chemin, TimeProvider temps) : ICompteurPortees, IDisposable
{
    private sealed record Entree(int Faites, DateTimeOffset Fin);

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };
    private readonly SemaphoreSlim _Verrou = new(1, 1);

    public void Dispose() => _Verrou.Dispose();

    public async Task<bool> PrendreAsync(string cle, int max, DateTimeOffset fin, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            var maintenant = temps.GetUtcNow();
            var entrees = File.Exists(chemin)
                ? JsonSerializer.Deserialize<Dictionary<string, Entree>>(await File.ReadAllBytesAsync(chemin, ct), _Json) ?? []
                : [];
            foreach (var finie in entrees.Where(e => e.Value.Fin <= maintenant).Select(e => e.Key).ToList())
                entrees.Remove(finie);
            var faites = entrees.TryGetValue(cle, out var entree) ? entree.Faites : 0;
            if (faites >= max)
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
