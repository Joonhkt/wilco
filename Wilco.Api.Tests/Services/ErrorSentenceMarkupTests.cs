using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Reason of an error slipped into a sentence that ends with a period: the reason (API message) already has its own, it is removed
///     (example: "History unreadable: Proxmox "PBS Paris" unreachable.." with a stopped PBS).
/// </summary>
[TestFixture]
public sealed partial class ErrorSentenceMarkupTests
{
    [Test]
    public void Pages_WhenAnErrorEndsASentence_ShouldNotDoubleItsPeriod()
    {
        var root = RepositoryRoot();
        var doubled = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => SentenceWithError().Matches(File.ReadAllText(f)).Select(m => (File: f, Call: m.Value)))
            .Where(m => !m.Call.Contains("TrimEnd('.')", StringComparison.Ordinal))
            .Select(m => $"{Path.GetRelativePath(root, m.File)} : {m.Call}")
            .ToList();

        Assert.That(doubled, Is.Empty, "raison sans son point final (TrimEnd('.'))");
    }

    /// <summary>T("… {0}.", … .Error …): an error reason at the end of a sentence.</summary>
    [GeneratedRegex("""T\("[^"]*\{0\}\.", *[^;\n]*\.Error\b[^;\n]*""")]
    private static partial Regex SentenceWithError();
}
