using System.Buffers.Binary;
using System.Text;
using System.Threading.Channels;
using Wilco.Contrats;

namespace Wilco.Connecteur.Flux;

/// <summary>Chunk received on a channel: bytes, text or binary, last chunk of the message or not.</summary>
public readonly record struct SegmentFlux(ReadOnlyMemory<byte> Octets, bool Texte, bool Fin);

/// <summary>
///     A tunnel channel ("Multiplexing"): duplex byte stream between the core and the connector. Credit-based flow
///     control: the sender has a window of <see cref="TypeTrame.Donnees" /> frames, which the receiver gives back one by one
///     (<see cref="TypeTrame.Credit" />) as it consumes them; a slow channel therefore never blocks the tunnel (orders and other channels),
///     and a peer that exceeds its window has its channel closed.
/// </summary>
public sealed class CanalFlux : IAsyncDisposable
{
    /// <summary>Maximum size of the bytes of a data frame (well below the maximum size of a frame).</summary>
    public const int TailleSegment = 16 * 1024;

    private readonly Func<Trame, CancellationToken, Task> _Envoyer;
    private readonly int _Fenetre;
    private readonly Action<CanalFlux> _Retirer;
    private readonly Channel<SegmentFlux> _Recus = Channel.CreateUnbounded<SegmentFlux>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _Credits;
    private readonly CancellationTokenSource _Fermeture = new();
    private int _EnAttente;
    private int _Etat; // 0 open, 1 closed

    internal CanalFlux(uint numero, int fenetre, Func<Trame, CancellationToken, Task> envoyer, Action<CanalFlux> retirer)
    {
        Numero = numero;
        _Fenetre = fenetre;
        _Envoyer = envoyer;
        _Retirer = retirer;
        _Credits = new SemaphoreSlim(fenetre, int.MaxValue);
        Fermeture = _Fermeture.Token;
    }

    /// <summary>Channel number (never 0).</summary>
    public uint Numero { get; }

    /// <summary>Closing message (ours or the peer's); empty for a normal end, null as long as the channel is open.</summary>
    public string? MessageFermeture { get; private set; }

    /// <summary>True once the channel is closed (by the peer, by us or by the tunnel cut).</summary>
    public bool Ferme => Volatile.Read(ref _Etat) == 1;

    /// <summary>Canceled when the channel closes: to interrupt a read or write on the other end of a pump.</summary>
    public CancellationToken Fermeture { get; }

    /// <summary>Sends a chunk (at most <see cref="TailleSegment" /> bytes), after obtaining credit.</summary>
    public async Task EnvoyerAsync(ReadOnlyMemory<byte> octets, bool texte, bool fin, CancellationToken ct)
    {
        if (octets.Length > TailleSegment)
            throw new ArgumentOutOfRangeException(nameof(octets), "Morceau plus grand que la taille d'un segment.");
        using var lie = CancellationTokenSource.CreateLinkedTokenSource(ct, Fermeture);
        try
        {
            await _Credits.WaitAsync(lie.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("Canal fermé : " + (MessageFermeture ?? ""));
        }

        if (Ferme)
            throw new IOException("Canal fermé : " + (MessageFermeture ?? ""));
        var charge = new byte[1 + octets.Length];
        charge[0] = (byte)((texte ? DrapeauxDonnees.Texte : 0) | (fin ? DrapeauxDonnees.Fin : 0));
        octets.CopyTo(charge.AsMemory(1));
        await _Envoyer(new Trame(Numero, TypeTrame.Donnees, charge), ct);
    }

    /// <summary>Next chunk; null when the channel is closed and drained (see <see cref="MessageFermeture" />). Gives a credit back to the
    /// peer.</summary>
    public async ValueTask<SegmentFlux?> RecevoirAsync(CancellationToken ct)
    {
        if (!await _Recus.Reader.WaitToReadAsync(ct) || !_Recus.Reader.TryRead(out var segment))
            return null;
        Interlocked.Decrement(ref _EnAttente);
        if (!Ferme)
        {
            var charge = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(charge, 1);
            try
            {
                await _Envoyer(new Trame(Numero, TypeTrame.Credit, charge), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Tunnel cut: the channel is too.
            }
        }

        return segment;
    }

    /// <summary>Closes the channel and tells the peer (<paramref name="message" /> empty for a normal end). No effect if already closed.</summary>
    public async Task FermerAsync(string message, CancellationToken ct = default)
    {
        if (!Terminer(message))
            return;
        try
        {
            await _Envoyer(new Trame(Numero, TypeTrame.Fermer, Encoding.UTF8.GetBytes(message)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Peer gone or tunnel cut: nothing to tell anyone.
        }
    }

    /// <summary>Normal end: closes the channel (a channel closes as a whole, in both directions).</summary>
    public async ValueTask DisposeAsync()
    {
        await FermerAsync("");
        _Fermeture.Dispose();
        _Credits.Dispose();
    }

    internal void RecevoirDonnees(Trame trame)
    {
        if (Ferme || trame.Charge.Length < 1)
            return;
        if (Interlocked.Increment(ref _EnAttente) > _Fenetre)
        {
            // The peer exceeded its window: it is no longer reliable.
            _ = FermerAsync("Fenêtre du canal dépassée");
            return;
        }

        var drapeaux = (DrapeauxDonnees)trame.Charge.Span[0];
        _Recus.Writer.TryWrite(new SegmentFlux(trame.Charge[1..], drapeaux.HasFlag(DrapeauxDonnees.Texte), drapeaux.HasFlag(DrapeauxDonnees.Fin)));
    }

    internal void RecevoirCredit(Trame trame)
    {
        if (trame.Charge.Length == 4 && !Ferme)
        {
            try
            {
                _Credits.Release((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(trame.Charge.Span), (uint)_Fenetre));
            }
            catch (ObjectDisposedException)
            {
                // Channel released in the meantime.
            }
        }
    }

    /// <summary>Closing wanted by the peer, or caused by the tunnel cut.</summary>
    internal void FermerParPair(string message) => Terminer(message);

    private bool Terminer(string message)
    {
        if (Interlocked.Exchange(ref _Etat, 1) == 1)
            return false;
        MessageFermeture = message;
        _Recus.Writer.TryComplete();
        try
        {
            _Fermeture.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already released.
        }

        _Retirer(this);
        return true;
    }
}

/// <summary>
///     Channels of a tunnel link, numbered by the core (a number comes from a signed order: <see cref="OuvrirFlux.Canal" /> or
///     <see cref="ContenuEnvoye.Canal" />). A dropped link closes all its channels with a message.
/// </summary>
public sealed class MultiplexeurFlux(Func<Trame, CancellationToken, Task> envoyer, int fenetre = 32, int maxCanaux = 256)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, CanalFlux> _Canaux = new();

    /// <summary>Nombre de canaux ouverts.</summary>
    public int Nombre => _Canaux.Count;

    /// <summary>Opens channel <paramref name="numero" />; error if 0, already taken or if the maximum number of channels is reached.</summary>
    public CanalFlux Ouvrir(uint numero)
    {
        if (numero == Trame.CanalOrdres)
            throw new InvalidOperationException("Le canal 0 est réservé aux ordres.");
        if (_Canaux.Count >= maxCanaux)
            throw new InvalidOperationException("Trop de canaux ouverts.");
        var canal = new CanalFlux(numero, fenetre, envoyer, c => _Canaux.TryRemove(new KeyValuePair<uint, CanalFlux>(c.Numero, c)));
        return _Canaux.TryAdd(numero, canal) ? canal : throw new InvalidOperationException("Canal déjà ouvert.");
    }

    /// <summary>Dispatches a stream frame to its channel; false if the channel is unknown (already closed: the frame is dropped).</summary>
    public bool Recevoir(Trame trame)
    {
        if (!_Canaux.TryGetValue(trame.Canal, out var canal))
            return false;
        switch (trame.Type)
        {
            case TypeTrame.Donnees:
                canal.RecevoirDonnees(trame);
                break;
            case TypeTrame.Credit:
                canal.RecevoirCredit(trame);
                break;
            case TypeTrame.Fermer:
                canal.FermerParPair(Encoding.UTF8.GetString(trame.Charge.Span));
                break;
            default:
                return false;
        }

        return true;
    }

    /// <summary>Closes all the channels (tunnel cut): their readers and writers see it with this message.</summary>
    public void FermerTous(string message)
    {
        foreach (var canal in _Canaux.Values)
            canal.FermerParPair(message);
    }
}
