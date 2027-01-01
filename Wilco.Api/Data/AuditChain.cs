using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;

namespace Wilco.Api.Data;

/// <summary>
///     Audit log chain: each row carries the hash of the previous one and its own,
///     <c>hash</c> = HMAC-SHA-256 with the vault key (<see cref="AuditChainVault" />) of <c>hash_precedent</c> ‖ canonical row (
///     the owner of the database cannot rebuild the chain). Rows written before the key (SHA-256 without a key) remain verifiable
///     as long as no keyed row precedes them. A changed, deleted or inserted row breaks the chain. Rows from before the chain (without
///     a hash) are never rewritten: the chain starts from <see cref="Genesis" /> at the first chained row.
///     Pure core: no database, no clock.
/// </summary>
internal static class AuditChain
{
    /// <summary>Size of a hash (SHA-256).</summary>
    public const int HashLength = 32;

    /// <summary>"Previous" hash of the first chained row.</summary>
    public static IReadOnlyList<byte> Genesis { get; } = new byte[HashLength];

    /// <summary>Size of the chain key (HMAC-SHA-256).</summary>
    public const int KeyLength = 32;

    /// <summary>Hash of a row without a key (format from before the vault key): SHA-256 of the previous hash followed by the row.</summary>
    public static byte[] Link(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> canonical) => Link(previous, canonical, default);

    /// <summary>Hash of a row: HMAC-SHA-256 with <paramref name="key" /> (empty: SHA-256 without a key) of the previous hash and the row.</summary>
    public static byte[] Link(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> canonical, ReadOnlySpan<byte> key)
    {
        if (previous.Length != HashLength)
            throw new ArgumentException("Empreinte précédente de 32 octets attendue.", nameof(previous));
        using var sha = key.IsEmpty
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
            : IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        sha.AppendData(previous);
        sha.AppendData(canonical);
        return sha.GetHashAndReset();
    }

    /// <summary>Time as PostgreSQL keeps it (microsecond, UTC): the hash is computed on the value read back, never on anything finer.</summary>
    public static DateTimeOffset StoredTime(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }

    /// <summary>
    ///     Verifies a chained table, rows in the order of their identifier (see <see cref="AuditChainCheck" />).
    /// </summary>
    public static AuditChainReport Verify(IEnumerable<AuditChainLink> rows, IReadOnlyList<byte>? knownHead = null, byte[]? key = null,
        AuditChainResume? from = null, int maxListed = AuditChainCheck.DefaultMaxListed)
    {
        var check = new AuditChainCheck(knownHead, key, from, maxListed);
        foreach (var row in rows)
            check.Push(row);
        return check.Finish();
    }
}

/// <summary>
///     Verification as the reading goes (log of several million rows read in batches), up to the end: each break is noted
///     (at most <paramref name="maxListed" /> detailed, the others only counted) and the reading continues, realigned on the row read.
///     Rows without a hash before the first chained one are counted "from before the chain"; afterwards, a row without a hash is an
///     insertion, unless a resume marker (<see cref="AuditChainLink.Resumes" />, written and audited by the log after a rollback)
///     covers it exactly. Rows that follow each other properly but whose hash does not verify form a single break: "key changed"
///     if there are several of them and they precede any row verified by the current key (rows signed by a lost or replaced key),
///     "changed" otherwise. Known head: the one kept outside the database (vault), which must be found in the chain (otherwise: end of the chain
///     deleted or chain rebuilt). Resume (<paramref name="from" />): the verification restarts from the last row already verified, which must
///     be the first one read and unchanged (otherwise: end deleted); the earlier rows are not read again (no. 51).
/// </summary>
internal sealed class AuditChainCheck(IReadOnlyList<byte>? knownHead, byte[]? key = null, AuditChainResume? from = null,
    int maxListed = AuditChainCheck.DefaultMaxListed)
{
    /// <summary>Detailed breaks at most, by default (setting <c>securite.audit.ruptures-max</c>).</summary>
    public const int DefaultMaxListed = 200;

    private byte[]? _Previous;
    private long? _PreviousId;
    private long _Before = from?.UnchainedBefore ?? 0;
    private long _Checked;
    private long? _StartId = from?.StartId;
    private bool _Keyed = from?.Keyed ?? false;
    private AuditChainResume? _From = from;
    private long? _GapFirst;
    private DateTimeOffset? _GapAt;
    private long _GapLast;
    private long _GapCount;
    private long? _RunFirst;
    private DateTimeOffset? _RunAt;
    private long _RunCount;
    private bool _RunBeforeKey;
    private readonly List<AuditChainBreakItem> _Breaks = [];
    private long _BreakCount;
    private long _KeyChanged;
    private bool _HeadSeen = knownHead is null;

    /// <summary>Adds the next row; a break is noted, the reading continues.</summary>
    public void Push(AuditChainLink row)
    {
        if (_From is { } from)
        {
            // Resume: the last verified row must be there, unchanged; it is not verified again (its previous one is not read again).
            _From = null;
            if (row.Id != from.Id || row.Hash is null || !row.Hash.AsSpan().SequenceEqual(from.Hash))
                Add(AuditChainBreak.KnownHeadMissing, row.Id, row.At);
            if (row.Hash is { Length: AuditChain.HashLength })
                Accept(row);
            else
                (_Previous, _PreviousId) = (from.Hash, from.Id);
            return;
        }

        if (row.Hash is null)
        {
            if (_Previous is null)
            {
                // The numbers of PostgreSQL start at 1: a row below was never written by wilco.
                if (row.Id <= 0)
                    Add(AuditChainBreak.Unchained, row.Id, row.At);
                else
                    _Before++;
                return;
            }

            // Rows without a hash after the chain: accepted only if a resume marker covers them later.
            _GapFirst ??= row.Id;
            _GapAt ??= row.At;
            _GapLast = row.Id;
            _GapCount++;
            return;
        }

        if (row.Hash.Length != AuditChain.HashLength)
        {
            // Not a hash: the row was damaged. The next one follows the last true hash (writes do the same).
            CloseRun();
            Add(AuditChainBreak.Modified, row.Id, row.At);
            return;
        }

        if (_GapFirst is { } gapFirst)
        {
            if (row.Resumes != (gapFirst, _GapLast))
                Add(AuditChainBreak.Unchained, gapFirst, _GapAt, _GapCount);
            _GapFirst = null;
            _GapAt = null;
            _GapCount = 0;
        }

        var expectedPrevious = _Previous ?? [.. AuditChain.Genesis];
        _StartId ??= row.Id;
        // Broken link: the row before is not the one this row knew (row deleted or inserted between the two).
        var linked = row.PreviousHash is not null && row.PreviousHash.AsSpan().SequenceEqual(expectedPrevious);
        var signed = false;
        if (row.PreviousHash is { Length: AuditChain.HashLength })
        {
            if (key is not null && row.Hash.AsSpan().SequenceEqual(AuditChain.Link(row.PreviousHash, row.Canonical, key)))
                signed = _Keyed = true;
            // Without a key (SHA-256): only before the first keyed row, otherwise the owner of the database could rebuild the end of the chain.
            else
                signed = !_Keyed && row.Hash.AsSpan().SequenceEqual(AuditChain.Link(row.PreviousHash, row.Canonical));
        }

        if (!linked)
        {
            CloseRun();
            Add(AuditChainBreak.Link, row.Id, row.At);
        }
        else if (!signed)
        {
            if (_RunFirst is null)
            {
                _RunFirst = row.Id;
                _RunAt = row.At;
                _RunBeforeKey = !_Keyed;
            }

            _RunCount++;
        }
        else
        {
            CloseRun();
            _Checked++;
        }

        Accept(row);
    }

    private void Accept(AuditChainLink row)
    {
        _Previous = row.Hash;
        _PreviousId = row.Id;
        if (!_HeadSeen && row.Hash.AsSpan().SequenceEqual([.. knownHead!]))
            _HeadSeen = true;
    }

    /// <summary>Rows that follow each other but do not verify: one break, "key changed" if several before any row with the current key.</summary>
    private void CloseRun()
    {
        if (_RunFirst is not { } first)
            return;
        Add(_RunBeforeKey && _RunCount > 1 ? AuditChainBreak.KeyChanged : AuditChainBreak.Modified, first, _RunAt, _RunCount);
        _RunFirst = null;
        _RunAt = null;
        _RunCount = 0;
    }

    public AuditChainReport Finish()
    {
        // Reading can be resumed only with nothing pending (unverified rows or rows without a hash at the end of the table).
        var resumable = _RunFirst is null && _GapFirst is null && _From is null;
        if (_From is not null)
            Add(AuditChainBreak.KnownHeadMissing, _From.Id, null);
        CloseRun();
        if (_GapFirst is { } gapFirst)
            Add(AuditChainBreak.Unchained, gapFirst, _GapAt, _GapCount);
        if (!_HeadSeen)
            Add(AuditChainBreak.KnownHeadMissing, null, null);
        var first = _Breaks.FirstOrDefault();
        return new AuditChainReport(_BreakCount == 0, _Before, _Checked, _StartId, _Previous, first?.Kind, first?.Id)
        {
            Resume = resumable && _Previous is not null ? new AuditChainResume(_PreviousId!.Value, _Previous, _Keyed, _StartId, _Before) : null,
            Breaks = [.. _Breaks], BreakCount = _BreakCount, KeyChangedCount = _KeyChanged
        };
    }

    private void Add(AuditChainBreak kind, long? id, DateTimeOffset? at, long count = 1)
    {
        _BreakCount++;
        if (kind == AuditChainBreak.KeyChanged)
            _KeyChanged++;
        if (_Breaks.Count < maxListed)
            _Breaks.Add(new AuditChainBreakItem(kind, id, at, count));
    }
}

/// <summary>
///     A row of a chained table, as read back: identifier, kept hashes, recomputed canonical row; for a resume marker,
///     the identifiers (first, last) of the rows without a hash it covers (carried by the row itself, hence in its hash);
///     date of the row (for the list of breaks).
/// </summary>
internal sealed record AuditChainLink(long Id, byte[]? PreviousHash, byte[]? Hash, byte[] Canonical, (long First, long Last)? Resumes = null,
    DateTimeOffset? At = null);

/// <summary>Identifier of a resume marker: "first-last" of the rows without a hash it covers.</summary>
internal static class AuditChainResumeMark
{
    public static string Format(long first, long last) =>
        first.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + last.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static (long First, long Last)? Parse(string? entityId)
    {
        var parts = entityId?.Split('-');
        return parts is [var a, var b] && long.TryParse(a, System.Globalization.CultureInfo.InvariantCulture, out var first) &&
               long.TryParse(b, System.Globalization.CultureInfo.InvariantCulture, out var last)
            ? (first, last)
            : null;
    }
}

/// <summary>Resume point of a verification: last verified row (identifier, hash), key already seen, start of the chain.</summary>
public sealed record AuditChainResume(long Id, byte[] Hash, bool Keyed, long? StartId, long UnchainedBefore);

/// <summary>
///     Result of a verification: intact or not, rows from before the chain, chained rows verified (up to the break), first
///     chained row, head (last verified hash), nature and row of the first break.
/// </summary>
public sealed record AuditChainReport(
    bool Intact,
    long UnchainedBefore,
    long Checked,
    long? StartId,
    byte[]? Head,
    AuditChainBreak? Break,
    long? BreakId)
{
    /// <summary>Where to resume the next verification (nothing pending at the end of the table).</summary>
    public AuditChainResume? Resume { get; init; }

    /// <summary>Breaks in row order, at most the configured number (the others only counted).</summary>
    public IReadOnlyList<AuditChainBreakItem> Breaks { get; init; } = [];

    /// <summary>All the breaks, listed or not.</summary>
    public long BreakCount { get; init; }

    /// <summary>"key changed" breaks among them.</summary>
    public long KeyChangedCount { get; init; }

    /// <summary>
    ///     Continuation of a resumed verification: breaks already found then the new ones (at most <paramref name="maxListed" /> listed),
    ///     rest of the result taken from <paramref name="next" />.
    /// </summary>
    public AuditChainReport Then(AuditChainReport next, int maxListed)
    {
        ArgumentNullException.ThrowIfNull(next);
        var breaks = Breaks.Concat(next.Breaks).Take(maxListed).ToList();
        return next with
        {
            Intact = Intact && next.Intact, Break = Break ?? next.Break, BreakId = Break is null ? next.BreakId : BreakId, Breaks = breaks,
            BreakCount = BreakCount + next.BreakCount, KeyChangedCount = KeyChangedCount + next.KeyChangedCount
        };
    }
}

/// <summary>A break: nature, first row at fault (null: vault head absent from the chain), its date, rows covered.</summary>
public sealed record AuditChainBreakItem(AuditChainBreak Kind, long? Id, DateTimeOffset? At, long Count = 1);

/// <summary>
///     Canonical row: each field in a fixed order, unambiguous (presence marker, length, bytes), independent of the culture.
///     Version first: a format change never reinterprets an already chained row.
/// </summary>
internal sealed class AuditCanonical
{
    private readonly ArrayBufferWriter<byte> _Bytes = new();

    public AuditCanonical(byte version) => Byte(version);

    private void Byte(byte value) => _Bytes.Write([value]);

    public AuditCanonical Text(string? value)
    {
        if (value is null)
        {
            Byte(0);
            return this;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        Byte(1);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        _Bytes.Write<byte>(length);
        _Bytes.Write<byte>(bytes);
        return this;
    }

    public AuditCanonical Flag(bool value)
    {
        Byte(value ? (byte)1 : (byte)0);
        return this;
    }

    public AuditCanonical Number(long? value)
    {
        if (value is null)
        {
            Byte(0);
            return this;
        }

        Byte(1);
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value.Value);
        _Bytes.Write<byte>(bytes);
        return this;
    }

    /// <summary>Time in microseconds since 1970 (UTC), PostgreSQL precision.</summary>
    public AuditCanonical Time(DateTimeOffset value) => Number((AuditChain.StoredTime(value).UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10);

    public byte[] ToArray() => _Bytes.WrittenSpan.ToArray();
}
