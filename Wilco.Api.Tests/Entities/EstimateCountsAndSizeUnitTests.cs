using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Follow-ups decided by the PO: smoothed estimate, machine counts, "Go" unit.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class EstimateCountsAndSizeUnitTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    // "~1 → ~2 → ~1 min": a rise of less than one minute in the end time does not show.
    [Test]
    public void Steady_WhenTheEndMovesLaterByLessThanAMinute_ShouldKeepTheShownEnd()
    {
        var (remaining, end) = JobEta.Steady(_Now.AddMinutes(1), _Now.AddSeconds(10), TimeSpan.FromSeconds(100));
        Assert.Multiple(() =>
        {
            Assert.That(end, Is.EqualTo(_Now.AddMinutes(1)));
            Assert.That(remaining, Is.EqualTo(TimeSpan.FromSeconds(50)));
        });
    }

    [Test]
    public void Steady_WhenTheEndMovesLaterByAMinuteOrMoreOrEarlier_ShouldFollowTheNewEstimate()
    {
        Assert.Multiple(() =>
        {
            Assert.That(JobEta.Steady(_Now.AddMinutes(1), _Now, TimeSpan.FromMinutes(2)).End, Is.EqualTo(_Now.AddMinutes(2)), "hausse d'une minute");
            Assert.That(JobEta.Steady(_Now.AddMinutes(5), _Now, TimeSpan.FromMinutes(2)).End, Is.EqualTo(_Now.AddMinutes(2)), "baisse");
            Assert.That(JobEta.Steady(null, _Now, TimeSpan.FromMinutes(2)).End, Is.EqualTo(_Now.AddMinutes(2)), "première estimation");
            Assert.That(JobEta.Steady(_Now.AddSeconds(-5), _Now, TimeSpan.FromMinutes(1)).End, Is.EqualTo(_Now.AddMinutes(1)), "heure passée");
        });
    }

    // A single way of counting, templates excluded.
    [Test]
    public void GuestsCount_WhenTemplatesAreMixedIn_ShouldCountVmsAndCtsOnly()
    {
        GuestSummary Guest(int id, GuestType type, bool template) => new()
            { DatacenterId = "dc", DatacenterName = "Labo", VmId = id, Name = $"g{id}", Node = "n", Type = type, Status = "running", IsTemplate = template };
        var guests = new[] { Guest(1, GuestType.Qemu, false), Guest(2, GuestType.Lxc, false), Guest(3, GuestType.Qemu, true) };
        Assert.Multiple(() =>
        {
            Assert.That(InventoryFigures.GuestsCount(guests), Is.EqualTo(2));
            Assert.That(InventoryFigures.GuestsText(11), Is.EqualTo("11 VM et CT"));
        });
    }

    // Unit: "Go" everywhere in the French interface (never "Gio"); the texts of MCP tools and AI prompts keep their exact unit.
    [Test]
    public void FrenchUiTexts_WhenTheyShowASize_ShouldSayGoNotGio()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Wilco.slnx")))
            root = Path.GetDirectoryName(root);
        Assert.That(root, Is.Not.Null);
        var offenders = new[] { "Wilco.Web", "Entities/Resources/Messages.resx" }
            .SelectMany(p => Directory.Exists(Path.Combine(root!, p))
                ? Directory.EnumerateFiles(Path.Combine(root!, p), "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                : [Path.Combine(root!, p)])
            .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.l, "\"[^\"]*\\bGio\\b[^\"]*\"|<value>[^<]*\\bGio\\b") )
            .Where(x => !x.l.Contains("name=\"Mcp_", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        Assert.That(offenders, Is.Empty, "« Gio » dans un texte de l'interface : écrire « Go »");
    }
}
