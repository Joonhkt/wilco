using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

/// <summary>Guard: a text of the application addresses the user formally ("Choisissez…"), never informally ("Choisis…").</summary>
[TestFixture]
public sealed partial class ImperativeVouvoiementTests
{
    [GeneratedRegex("""(?:\bT\(|<value>)"?(Choisis|Clique|Coche|Essaie|Vérifie que|Sélectionne|Saisis ton|Entre ton)\b""")]
    private static partial Regex Tutoiement();

    [Test]
    public void UiTexts_ShouldNeverAddressThePersonWithTu()
    {
        var root = RepositoryFiles.RepositoryRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "Wilco.Web"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Append(Path.Combine(root, "Entities", "Resources", "Messages.resx"));

        var found = files.SelectMany(f => File.ReadLines(f).Select((line, i) => (f, line, i)).Where(x => Tutoiement().IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1} {x.line.Trim()}")).ToList();

        Assert.That(found, Is.Empty, string.Join("\n", found));
    }
}
