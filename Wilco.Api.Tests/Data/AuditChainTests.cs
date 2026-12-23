using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Data;

/// <summary>Audit chain: a modified, deleted or inserted row is detected.</summary>
[TestFixture]
public sealed class AuditChainTests
{
    private static byte[] Canonical(string text) => new AuditCanonical(1).Text(text).ToArray();

    /// <summary>Rows chained as the log does it, starting at <paramref name="firstId" />.</summary>
    private static List<AuditChainLink> Chain(int count, long firstId = 1)
    {
        var rows = new List<AuditChainLink>();
        byte[] previous = [.. AuditChain.Genesis];
        for (var i = 0; i < count; i++)
        {
            var canonical = Canonical("ligne " + i);
            var hash = AuditChain.Link(previous, canonical);
            rows.Add(new AuditChainLink(firstId + i, previous, hash, canonical));
            previous = hash;
        }

        return rows;
    }

    [Test]
    public void Verify_WhenTheChainIsUntouched_ShouldBeIntactWithItsHead()
    {
        var rows = Chain(5);

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True);
            Assert.That(report.Checked, Is.EqualTo(5));
            Assert.That(report.StartId, Is.EqualTo(1));
            Assert.That(report.Head, Is.EqualTo(rows[^1].Hash));
            Assert.That(report.Break, Is.Null);
        });
    }

    [Test]
    public void Verify_WhenARowIsModified_ShouldBreakAtThatRow()
    {
        var rows = Chain(5);
        rows[2] = rows[2] with { Canonical = Canonical("ligne modifiée") };

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.False);
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Modified));
            Assert.That(report.BreakId, Is.EqualTo(3));
            // Reading continues after the break: rows 1, 2, 4 and 5 verify.
            Assert.That(report.Checked, Is.EqualTo(4));
        });
    }

    [Test]
    public void Verify_WhenARowIsModifiedAndItsHashRecomputed_ShouldBreakAtTheNextRow()
    {
        var rows = Chain(5);
        var forged = Canonical("ligne modifiée");
        rows[2] = rows[2] with { Canonical = forged, Hash = AuditChain.Link(rows[2].PreviousHash!, forged) };

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Link));
            Assert.That(report.BreakId, Is.EqualTo(4));
        });
    }

    [Test]
    public void Verify_WhenARowIsDeleted_ShouldBreakAtTheNextRow()
    {
        var rows = Chain(5);
        rows.RemoveAt(2);

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Link));
            Assert.That(report.BreakId, Is.EqualTo(4));
        });
    }

    [Test]
    public void Verify_WhenAForgedRowIsInsertedWithAValidHash_ShouldBreakAtTheFollowingRow()
    {
        var rows = Chain(5);
        var canonical = Canonical("ligne ajoutée");
        rows.Insert(3, new AuditChainLink(35, rows[2].Hash, AuditChain.Link(rows[2].Hash!, canonical), canonical));

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Link));
            Assert.That(report.BreakId, Is.EqualTo(4));
        });
    }

    [Test]
    public void Verify_WhenARowWithoutHashFollowsTheStartOfTheChain_ShouldReportAnUnchainedRow()
    {
        var rows = Chain(3);
        rows.Add(new AuditChainLink(10, null, null, Canonical("hors journal")));

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Unchained));
            Assert.That(report.BreakId, Is.EqualTo(10));
        });
    }

    [Test]
    public void Verify_WhenRowsPrecedeTheChain_ShouldCountThemAndStartAtGenesis()
    {
        List<AuditChainLink> rows = [new(1, null, null, Canonical("avant 1")), new(2, null, null, Canonical("avant 2")), .. Chain(3, firstId: 3)];

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True);
            Assert.That(report.UnchainedBefore, Is.EqualTo(2));
            Assert.That(report.StartId, Is.EqualTo(3));
            Assert.That(report.Checked, Is.EqualTo(3));
        });
    }

    [Test]
    public void Verify_WhenTheFirstChainedRowDoesNotStartAtGenesis_ShouldBreak()
    {
        var rows = Chain(4);
        rows.RemoveAt(0);

        var report = AuditChain.Verify(rows);

        Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Link));
    }

    [Test]
    public void Verify_WhenTheKnownHeadIsNoLongerInTheChain_ShouldReportIt()
    {
        var rows = Chain(5);
        var head = rows[^1].Hash!;
        rows.RemoveAt(rows.Count - 1);

        var report = AuditChain.Verify(rows, head);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.False);
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.KnownHeadMissing));
        });
    }

    [Test]
    public void Verify_WhenTheKnownHeadIsAnOlderRow_ShouldBeIntact()
    {
        var rows = Chain(5);

        var report = AuditChain.Verify(rows, rows[2].Hash);

        Assert.That(report.Intact, Is.True);
    }

    [Test]
    public void Canonical_WhenTextIsSplitDifferently_ShouldDiffer()
    {
        var first = new AuditCanonical(1).Text("ab").Text("c").ToArray();
        var second = new AuditCanonical(1).Text("a").Text("bc").ToArray();

        Assert.That(first, Is.Not.EqualTo(second));
    }

    [Test]
    public void Canonical_WhenTextIsNullOrEmpty_ShouldDiffer()
    {
        var empty = new AuditCanonical(1).Text("").ToArray();
        var none = new AuditCanonical(1).Text(null).ToArray();

        Assert.That(empty, Is.Not.EqualTo(none));
    }

    [Test]
    public void StoredTime_WhenTicksAreFinerThanAMicrosecond_ShouldTruncateToUtcMicroseconds()
    {
        var value = new DateTimeOffset(2026, 11, 2, 21, 0, 0, TimeSpan.FromHours(1)).AddTicks(1_234_567);

        var stored = AuditChain.StoredTime(value);

        Assert.Multiple(() =>
        {
            Assert.That(stored.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(stored.UtcTicks % 10, Is.Zero);
            Assert.That(value.UtcTicks - stored.UtcTicks, Is.EqualTo(7));
        });
    }

    [Test]
    public void Link_WhenThePreviousHashIsNot32Bytes_ShouldThrow() =>
        Assert.Throws<ArgumentException>(() => AuditChain.Link(new byte[5], Canonical("x")));

    private static readonly byte[] _Key = [.. Enumerable.Range(1, AuditChain.KeyLength).Select(i => (byte)i)];

    /// <summary>Rows chained by the key (HMAC), following <paramref name="previous" />.</summary>
    private static List<AuditChainLink> KeyedChain(int count, long firstId, byte[] previous, byte[] key, string prefix = "clé ")
    {
        var rows = new List<AuditChainLink>();
        for (var i = 0; i < count; i++)
        {
            var canonical = Canonical(prefix + i);
            var hash = AuditChain.Link(previous, canonical, key);
            rows.Add(new AuditChainLink(firstId + i, previous, hash, canonical));
            previous = hash;
        }

        return rows;
    }

    [Test]
    public void Link_WhenKeyChanges_ShouldDiffer()
    {
        var canonical = Canonical("ligne");
        byte[] genesis = [.. AuditChain.Genesis];
        var other = _Key.Select(b => (byte)(b ^ 0xFF)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(AuditChain.Link(genesis, canonical, _Key), Is.Not.EqualTo(AuditChain.Link(genesis, canonical, other)));
            Assert.That(AuditChain.Link(genesis, canonical, _Key), Is.Not.EqualTo(AuditChain.Link(genesis, canonical)));
        });
    }

    [Test]
    public void Verify_WhenSha256RowsPrecedeKeyedRows_ShouldStayIntact()
    {
        var rows = Chain(3);
        rows.AddRange(KeyedChain(3, 4, rows[^1].Hash!, _Key));

        var report = AuditChain.Verify(rows, key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True);
            Assert.That(report.Checked, Is.EqualTo(6));
            Assert.That(report.Resume!.Keyed, Is.True);
        });
    }

    [Test]
    public void Verify_WhenTailRebuiltWithoutKeyAfterKeyedRows_ShouldBreak()
    {
        // The database owner redoes the end in SHA-256 (without the vault key): refused after the first keyed row.
        var rows = KeyedChain(3, 1, [.. AuditChain.Genesis], _Key);
        var forged = Canonical("ligne refaite");
        rows[2] = rows[2] with { Canonical = forged, Hash = AuditChain.Link(rows[2].PreviousHash!, forged) };

        var report = AuditChain.Verify(rows, key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Modified));
            Assert.That(report.BreakId, Is.EqualTo(3));
        });
    }

    [Test]
    public void Verify_WhenChainRebuiltWithAnotherKey_ShouldBreakAtFirstRow()
    {
        var rows = KeyedChain(3, 1, [.. AuditChain.Genesis], _Key.Reverse().ToArray());

        var report = AuditChain.Verify(rows, key: _Key);

        // Dedicated "key changed" break: rows that follow one another, signed by another key.
        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.KeyChanged));
            Assert.That(report.Breaks.Single().Count, Is.EqualTo(3));
        });
    }

    [Test]
    public void Verify_WhenTailDeletedAndHeadKnown_ShouldBreak()
    {
        var rows = KeyedChain(5, 1, [.. AuditChain.Genesis], _Key);
        var first = AuditChain.Verify(rows, key: _Key);

        // Resuming from the last verified row: the last two rows disappeared between the two reads.
        var report = AuditChain.Verify(rows.Take(3), key: _Key, from: first.Resume);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.False);
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.KnownHeadMissing));
        });
    }

    [Test]
    public void Verify_WhenResumedFromLastVerified_ShouldCheckOnlyNewRows()
    {
        var rows = KeyedChain(5, 1, [.. AuditChain.Genesis], _Key);
        var first = AuditChain.Verify(rows.Take(3), key: _Key);

        var report = AuditChain.Verify(rows.Skip(2), key: _Key, from: first.Resume);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True);
            Assert.That(report.Checked, Is.EqualTo(2));
            Assert.That(report.StartId, Is.EqualTo(1));
            Assert.That(report.Head, Is.EqualTo(rows[^1].Hash));
            Assert.That(report.Resume!.Id, Is.EqualTo(5));
        });
    }

    [Test]
    public void Verify_WhenResumedRowWasReplaced_ShouldBreak()
    {
        var rows = KeyedChain(5, 1, [.. AuditChain.Genesis], _Key);
        var first = AuditChain.Verify(rows.Take(3), key: _Key);
        var replaced = rows.Skip(2).ToList();
        replaced[0] = replaced[0] with { Hash = new byte[AuditChain.HashLength] };

        var report = AuditChain.Verify(replaced, key: _Key, from: first.Resume);

        Assert.That(report.Break, Is.EqualTo(AuditChainBreak.KnownHeadMissing));
    }

    /// <summary>Rollback to a version without hashes then upgrade again: rows 4 and 5 without a hash, then the resume mark (6) that covers them, then the rest.</summary>
    private static List<AuditChainLink> RoundTrip((long, long)? covers)
    {
        var rows = KeyedChain(3, 1, [.. AuditChain.Genesis], _Key);
        rows.Add(new AuditChainLink(4, null, null, Canonical("sans empreinte a")));
        rows.Add(new AuditChainLink(5, null, null, Canonical("sans empreinte b")));
        var mark = KeyedChain(1, 6, rows[2].Hash!, _Key, "reprise ")[0] with { Resumes = covers };
        rows.Add(mark);
        rows.AddRange(KeyedChain(2, 7, mark.Hash!, _Key));
        return rows;
    }

    [Test]
    public void Verify_WhenUnchainedRowsAfterResumeMark_ShouldStayIntact()
    {
        var report = AuditChain.Verify(RoundTrip((4, 5)), key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True);
            Assert.That(report.Checked, Is.EqualTo(6));
        });
    }

    [Test]
    public void Verify_WhenMarkDoesNotCoverTheWholeGap_ShouldBreakAtFirstUnchainedRow()
    {
        var report = AuditChain.Verify(RoundTrip((5, 5)), key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Unchained));
            Assert.That(report.BreakId, Is.EqualTo(4));
        });
    }

    [Test]
    public void Verify_WhenUnchainedRowsHaveNoMark_ShouldBreakAtFirstUnchainedRow()
    {
        var report = AuditChain.Verify(RoundTrip(null), key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Break, Is.EqualTo(AuditChainBreak.Unchained));
            Assert.That(report.BreakId, Is.EqualTo(4));
        });
    }

    [Test]
    public void Verify_WhenThreeBreaks_ShouldListThemAllInOrderAndReadToTheEnd()
    {
        var rows = Chain(10);
        rows[2] = rows[2] with { Canonical = Canonical("ligne modifiée") };
        rows.RemoveAt(5);
        rows.Insert(7, new AuditChainLink(85, null, null, Canonical("ajoutée hors du journal"), At: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)));

        var report = AuditChain.Verify(rows);

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.False);
            Assert.That(report.BreakCount, Is.EqualTo(3));
            Assert.That(report.Breaks.Select(b => (b.Kind, b.Id)), Is.EqualTo(new[]
            {
                (AuditChainBreak.Modified, (long?)3), (AuditChainBreak.Link, (long?)7), (AuditChainBreak.Unchained, (long?)85)
            }));
            Assert.That(report.Breaks[2].At, Is.EqualTo(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)));
            Assert.That(report.Head, Is.EqualTo(rows[^1].Hash), "lue jusqu'à la dernière ligne");
        });
    }

    [Test]
    public void Verify_WhenTheChainIsUntouched_ShouldListNoBreak()
    {
        var report = AuditChain.Verify(Chain(50), key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Breaks, Is.Empty);
            Assert.That(report.BreakCount, Is.Zero);
        });
    }

    [Test]
    public void Verify_WhenMoreBreaksThanTheLimit_ShouldListTheLimitAndCountThemAll()
    {
        var rows = Chain(30);
        for (var i = 1; i < 30; i += 3)
            rows[i] = rows[i] with { Canonical = Canonical("modifiée " + i) };

        var report = AuditChain.Verify(rows, maxListed: 3);

        Assert.Multiple(() =>
        {
            Assert.That(report.Breaks.Select(b => b.Id), Is.EqualTo(new long?[] { 2, 5, 8 }));
            Assert.That(report.BreakCount, Is.EqualTo(10));
        });
    }

    [Test]
    public void Verify_WhenRowsWereSignedWithALostKey_ShouldReportOneKeyChangedRunThenVerifyTheNewKey()
    {
        var lost = _Key.Select(b => (byte)(b ^ 0x5A)).ToArray();
        var rows = KeyedChain(4, 1, [.. AuditChain.Genesis], lost);
        rows.AddRange(KeyedChain(3, 5, rows[^1].Hash!, _Key, "nouvelle "));

        var report = AuditChain.Verify(rows, key: _Key);

        Assert.Multiple(() =>
        {
            Assert.That(report.Breaks.Select(b => (b.Kind, b.Id, b.Count)), Is.EqualTo(new[] { (AuditChainBreak.KeyChanged, (long?)1, 4L) }));
            Assert.That(report.KeyChangedCount, Is.EqualTo(1));
            Assert.That(report.Checked, Is.EqualTo(3));
            Assert.That(report.Resume, Is.Not.Null, "rien en suspens : la prochaine lecture reprend");
        });
    }

    [Test]
    public void Then_WhenAResumedPassFindsNewBreaks_ShouldAddThemAfterTheOldOnesWithinTheLimit()
    {
        var rows = Chain(6);
        rows[1] = rows[1] with { Canonical = Canonical("modifiée") };
        var first = AuditChain.Verify(rows);
        var more = Relink(Chain(4, 7), rows[^1].Hash!);
        more[2] = more[2] with { Canonical = Canonical("modifiée aussi") };
        var next = AuditChain.Verify([rows[^1], .. more], from: first.Resume);

        var merged = first.Then(next, 1);

        Assert.Multiple(() =>
        {
            Assert.That(first.Resume, Is.Not.Null);
            Assert.That(merged.BreakCount, Is.EqualTo(2));
            Assert.That(merged.Breaks.Select(b => b.Id), Is.EqualTo(new long?[] { 2 }), "liste bornée, les autres comptées");
            Assert.That(merged.Break, Is.EqualTo(AuditChainBreak.Modified));
            Assert.That(merged.BreakId, Is.EqualTo(2));
        });
    }

    /// <summary>Rows chained again after <paramref name="previous" /> (SHA-256, like <see cref="Chain" />).</summary>
    private static List<AuditChainLink> Relink(List<AuditChainLink> rows, byte[] previous)
    {
        var linked = new List<AuditChainLink>();
        foreach (var row in rows)
        {
            var hash = AuditChain.Link(previous, row.Canonical);
            linked.Add(row with { PreviousHash = previous, Hash = hash });
            previous = hash;
        }

        return linked;
    }

    [Test]
    public void ResumeMark_WhenFormattedThenParsed_ShouldRoundTrip() =>
        Assert.That(AuditChainResumeMark.Parse(AuditChainResumeMark.Format(4, 1_000_000)), Is.EqualTo(((long)4, (long)1_000_000)));
}
