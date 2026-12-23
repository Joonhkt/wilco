using System.Collections.Concurrent;
using System.Security.Cryptography;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Challenges waiting for a passkey: drawn by the connector (32 bytes), kept 2 min at most with their subject (scope, registration,
///     countersignature) and served only once. Beyond the limit, a new challenge is refused rather than forgetting one.
/// </summary>
public sealed class DefisPasskey(TimeProvider temps)
{
    /// <summary>Lifetime of a challenge.</summary>
    public static readonly TimeSpan Duree = TimeSpan.FromMinutes(2);

    private const int Limite = 10_000;
    private readonly ConcurrentDictionary<string, Defi> _Defis = new(StringComparer.Ordinal);

    /// <summary>Draws a challenge for a subject; returns its identifier and its 32 bytes, null if too many challenges are waiting.</summary>
    public (string Id, byte[] D)? Emettre(object sujet, string oid, string options)
    {
        var maintenant = temps.GetUtcNow();
        foreach (var (cle, defi) in _Defis)
            if (defi.Expire <= maintenant)
                _Defis.TryRemove(cle, out _);
        if (_Defis.Count >= Limite)
            return null;

        var id = NumeroOrdre.Nouveau();
        var d = RandomNumberGenerator.GetBytes(32);
        _Defis[id] = new Defi(d, sujet, oid, options, maintenant + Duree);
        return (id, d);
    }

    /// <summary>Replaces the options sent to the browser (they carry the computed challenge); false if the challenge no longer exists.</summary>
    public bool Options(string id, string options)
    {
        if (!_Defis.TryGetValue(id, out var defi))
            return false;
        _Defis[id] = defi with { Options = options };
        return true;
    }

    /// <summary>
    ///     Takes a challenge (only once): its subject if it has the expected type, belongs to this person, and has not expired; null otherwise.
    ///     A taken challenge is removed even if it does not match.
    /// </summary>
    public Defi? Prendre<T>(string? id, string oid)
    {
        if (id is null || !_Defis.TryRemove(id, out var defi))
            return null;
        return defi.Sujet is T && defi.Oid == oid && defi.Expire > temps.GetUtcNow() ? defi : null;
    }

    /// <summary>Drawn challenge: its bytes, its subject, the person, the options sent, its end.</summary>
    public sealed record Defi(byte[] D, object Sujet, string Oid, string Options, DateTimeOffset Expire)
    {
        public override string ToString() => $"Defi {{ Oid = {Oid}, Expire = {Expire:O} }}";
    }
}
