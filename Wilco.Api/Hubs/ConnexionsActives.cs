using System.Collections.Concurrent;

namespace Wilco.Api.Hubs;

/// <summary>
///     Browsers connected to the real-time hub (one tab = one connection): the "N sessions" of the wilco status diagram. Count only,
///     never any content or rights.
/// </summary>
public sealed class ConnexionsActives
{
    private readonly ConcurrentDictionary<string, byte> _Connexions = new(StringComparer.Ordinal);

    /// <summary>Connections open right now.</summary>
    public int Nombre => _Connexions.Count;

    public void Ajouter(string connectionId) => _Connexions[connectionId] = 0;

    public void Retirer(string connectionId) => _Connexions.TryRemove(connectionId, out _);
}
