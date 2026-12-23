using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Stats pages of a VM and a host: each reading starts again without the error of the previous one (successful "Retry": the alert
///     goes away) and the last one requested wins (two periods clicked quickly: never the curves of the first under the button of the second).
/// </summary>
[TestFixture]
public sealed partial class StatsPagesReadTests
{
    [TestCase("GuestStats.razor")]
    [TestCase("NodeStats.razor")]
    public void LoadAsync_WhenAReadStarts_ShouldDropThePreviousErrorAndThePreviousRead(string page)
    {
        var source = ReadSource(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Stats", page));
        var load = LoadBody().Match(source).Value;

        Assert.Multiple(() =>
        {
            Assert.That(load, Is.Not.Empty, "LoadAsync introuvable");
            Assert.That(load.IndexOf("_Error = null;", StringComparison.Ordinal), Is.InRange(0, load.IndexOf("await ", StringComparison.Ordinal)),
                "l'erreur de la lecture d'avant est effacée avant toute lecture");
            Assert.That(load, Does.Contain("var ct = _Reads.Renew();"), "la lecture d'avant est abandonnée");
            Assert.That(Regex.Count(load, @"if \(ct\.IsCancellationRequested\)\s+return;"), Is.GreaterThanOrEqualTo(2), "rien n'est peint par une lecture remplacée");
            Assert.That(load, Does.Not.Contain(", _Timeframe"), "la période est celle de la lecture, pas celle du moment de la réponse");
            Assert.That(source, Does.Contain("public void Dispose() => _Reads.Dispose();"));
        });
    }

    [GeneratedRegex(@"private async Task LoadAsync\(\).*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex LoadBody();
}
