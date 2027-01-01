using System.Buffers.Binary;

namespace Wilco.Contrats;

/// <summary>Kind of a tunnel frame ("Multiplexing").</summary>
public enum TypeTrame : byte
{
    /// <summary>Connector → core, on opening: <see cref="Contrats.Bonjour" /> as JSON.</summary>
    Bonjour = 1,

    /// <summary>Core → connector: signed envelope of an order to execute.</summary>
    Ordre = 2,

    /// <summary>Core → connector: signed envelope of an order to judge only (veto of a modification the core still executes).</summary>
    Autoriser = 3,

    /// <summary>Connector → core: <see cref="Contrats.Resultat" /> as JSON.</summary>
    Resultat = 4,

    /// <summary>Core → connector, after a disconnection: number of an order with an unknown outcome (UTF-8). Never a resend of the order.</summary>
    DemandeIssue = 5,

    /// <summary>Connector → core: outcome of an order asked about again (<see cref="Contrats.Resultat" /> as JSON, code <see cref="CodesTunnel.Inconnu" /> if it never arrived).</summary>
    Issue = 6,

    /// <summary>Data of a stream (console, upload, download): <c>[drapeaux u8][octets]</c> (<see cref="DrapeauxDonnees" />).</summary>
    Donnees = 7,

    /// <summary>Closing of a stream channel, with a message (UTF-8); empty = normal end.</summary>
    Fermer = 8,

    /// <summary>Credit returned to the sender of a channel: number (big-endian u32) of <see cref="Donnees" /> frames consumed.</summary>
    Credit = 9,

    /// <summary>Connector → core: request to renew its certificate (PEM CSR, UTF-8), with the current certificate.</summary>
    Renouveler = 10,

    /// <summary>Core → connector: renewed certificate (PEM, UTF-8); empty if refused.</summary>
    Certificat = 11,

    /// <summary>
    ///     Core → connector: announcement of a new core key (<see cref="EnveloppeSignee" /> of an <see cref="AnnonceCle" />, signed by
    ///     the previous one), at rotation and at each connection during the overlap.
    /// </summary>
    AnnonceCle = 12,
}

/// <summary>Flags of the first byte of the payload of a <see cref="TypeTrame.Donnees" /> frame.</summary>
[Flags]
public enum DrapeauxDonnees : byte
{
    Aucun = 0,

    /// <summary>Text message (otherwise binary): a console WebSocket speaks in both.</summary>
    Texte = 1,

    /// <summary>Last chunk of the message (a message bigger than a frame is split).</summary>
    Fin = 2,
}

/// <summary>Result codes specific to the tunnel (<see cref="Resultat.Code" />).</summary>
public static class CodesTunnel
{
    /// <summary>Disconnection while in flight: the order is never replayed; its outcome is asked again when the connector returns.</summary>
    public const string IssueInconnue = "issue-inconnue";

    /// <summary>The connector never received this order (answer to asking again): it was not executed.</summary>
    public const string Inconnu = "ordre-inconnu";

    /// <summary>No tunnel opened by this connector: the order did not leave.</summary>
    public const string Absent = "connecteur-absent";

    /// <summary>Stream impossible to open on the connector side (Proxmox unreachable, handshake refused): the core returns it as a connection error.</summary>
    public const string FluxImpossible = "flux-impossible";

    /// <summary>No result before the order expired: unknown outcome, never replayed.</summary>
    public const string Delai = "delai-depasse";

    /// <summary>Result bigger than a frame: returned in its place, the outcome stays in the connector log (never replayed).</summary>
    public const string ResultatTropGros = "resultat-trop-gros";

    /// <summary>Order bigger than the frame agreed with the connector: not sent, hence not executed (never a link closed in a loop).</summary>
    public const string OrdreTropGros = "ordre-trop-gros";

    /// <summary>The node shows another host key than the one the connector keeps (seen: <see cref="Resultat.Details" />): nothing was started.</summary>
    public const string AutreCleHote = "other-host-key";

    /// <summary>The connector keeps no host key for this node yet: only a reading may go first.</summary>
    public const string PremierContact = "first-contact";

    /// <summary>The node did not answer, or the maintenance key is refused or not usable: the command never started. Never for a host key.</summary>
    public const string NoeudInjoignable = "node-unreachable";
}

/// <summary>Tunnel frame: <c>[canal u32 gros-boutiste][type u8][charge]</c>; channel 0 = orders and results, one channel per stream.</summary>
public readonly record struct Trame(uint Canal, TypeTrame Type, ReadOnlyMemory<byte> Charge)
{
    /// <summary>Channel of orders and results.</summary>
    public const uint CanalOrdres = 0;

    /// <summary>Header: channel (4 bytes) and type (1 byte).</summary>
    public const int TailleEntete = 5;

    /// <summary>Default maximum size of a whole frame (header included): 1 MB.</summary>
    public const int TailleMaxDefaut = 1024 * 1024;

    public override string ToString() => $"Trame {{ Canal = {Canal}, Type = {Type}, Charge = {Charge.Length} o }}";
}

/// <summary>Encoding of the tunnel frames. Pure core: no frame that is malformed, of an unknown type or too big is accepted.</summary>
public static class CodecTrames
{
    /// <summary>Bytes of the frame; error if it exceeds <paramref name="tailleMax" />.</summary>
    public static byte[] Ecrire(Trame trame, int tailleMax = Trame.TailleMaxDefaut)
    {
        if (!Enum.IsDefined(trame.Type))
            throw new ArgumentOutOfRangeException(nameof(trame), "Type de trame inconnu.");
        int taille = Trame.TailleEntete + trame.Charge.Length;
        if (taille > tailleMax)
            throw new ArgumentOutOfRangeException(nameof(trame), $"Trame de {taille} o au-delà de la taille maximale ({tailleMax} o).");
        var octets = new byte[taille];
        BinaryPrimitives.WriteUInt32BigEndian(octets, trame.Canal);
        octets[4] = (byte)trame.Type;
        trame.Charge.Span.CopyTo(octets.AsSpan(Trame.TailleEntete));
        return octets;
    }

    /// <summary>Frame read, null if too short, too big or of an unknown type. The payload is copied.</summary>
    public static Trame? Lire(ReadOnlySpan<byte> octets, int tailleMax = Trame.TailleMaxDefaut)
    {
        if (octets.Length < Trame.TailleEntete || octets.Length > tailleMax)
            return null;
        var type = (TypeTrame)octets[4];
        if (!Enum.IsDefined(type))
            return null;
        return new Trame(BinaryPrimitives.ReadUInt32BigEndian(octets), type, octets[Trame.TailleEntete..].ToArray());
    }
}

/// <summary>
///     Reading of an envelope WITHOUT verification, for correlation only (number of an order in flight, datacenter of a log line):
///     never a decision, which only <see cref="VerificateurOrdres" /> makes.
/// </summary>
public static class Correlation
{
    /// <summary>Order read without verifying the signature, null if the payload is unreadable.</summary>
    public static Ordre? LireNonVerifie(EnveloppeSignee? enveloppe)
    {
        if (enveloppe?.Charge is not { Length: > 0 } charge || !System.Buffers.Text.Base64Url.IsValid(charge))
            return null;
        try
        {
            return SerialisationContrat.LireOrdre(System.Buffers.Text.Base64Url.DecodeFromChars(charge));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
