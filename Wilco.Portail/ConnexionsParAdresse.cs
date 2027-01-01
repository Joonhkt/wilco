using System.Net;
using Microsoft.AspNetCore.Connections;

namespace Wilco.Portail;

/// <summary>
///     Connections of the screens held open by one visitor at the same time (counted like the sign-ins, <see cref="LimiteConnexion.Comptee" />):
///     beyond the limit, the next ones are closed at once. An address that <paramref name="partagee" /> says shared (reverse proxy) speaks for many
///     people: no bound for it.
/// </summary>
public sealed class ConnexionsParAdresse(int limite, Func<IPAddress, bool> partagee)
{
    private readonly Dictionary<string, int> _Ouvertes = new(StringComparer.Ordinal);
    private readonly Lock _Verrou = new();

    /// <summary>Place of a connection, given back when disposed; null: too many already open.</summary>
    public IDisposable? Entrer(IPAddress adresse)
    {
        if (partagee(adresse))
            return new Place(null);
        var cle = LimiteConnexion.Comptee(adresse);
        lock (_Verrou)
        {
            var ouvertes = _Ouvertes.GetValueOrDefault(cle);
            if (ouvertes >= limite)
                return null;
            _Ouvertes[cle] = ouvertes + 1;
        }

        return new Place(() => Sortir(cle));
    }

    /// <summary>Bound applied to each connection of a listener, before TLS.</summary>
    public async Task AppliquerAsync(ConnectionContext connexion, ConnectionDelegate suite)
    {
        using var place = Entrer((connexion.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None);
        if (place is null)
            connexion.Abort();
        else
            await suite(connexion);
    }

    private void Sortir(string cle)
    {
        lock (_Verrou)
        {
            if (_Ouvertes[cle] == 1)
                _Ouvertes.Remove(cle);
            else
                _Ouvertes[cle]--;
        }
    }

    private sealed class Place(Action? sortir) : IDisposable
    {
        private Action? _Sortir = sortir;

        public void Dispose() => Interlocked.Exchange(ref _Sortir, null)?.Invoke();
    }
}
