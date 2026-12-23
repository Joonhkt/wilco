using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Help › Health: "Ignore an alert" describes each reason the dialog offers.</summary>
[TestFixture]
public sealed class DocsSanteTests
{
    [TestCase("docs/sante.md", "fr", "## Ignorer une alerte")]
    [TestCase("docs/en/sante.md", "en", "## Ignoring an alert")]
    public void Sante_ShouldListEveryIgnoreReason(string file, string culture, string heading)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), file)).ReplaceLineEndings("\n");
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        var section = text[start..text.IndexOf("\n## ", start + heading.Length, StringComparison.Ordinal)];
        var bullet = section.Split('\n').First(l => l.StartsWith("- **", StringComparison.Ordinal));
        using var _ = new CultureScope(new CultureInfo(culture));

        foreach (var reason in Enum.GetValues<HealthIgnoreReason>())
            Assert.That(bullet, Does.Contain("*" + HealthAlertRules.ReasonLabel(reason).Split(':')[0].Trim() + "*"), $"la raison « {reason} » est décrite dans l'aide");
    }
}
