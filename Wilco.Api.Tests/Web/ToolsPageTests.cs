using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>Tools page: the summary of the "Options" step shows what the run will use.</summary>
[TestFixture]
public sealed class ToolsPageTests
{
    [Test]
    public void Summary_WhenOutOfRange_ShouldShowClamped()
    {
        var code = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "ToolsPage.razor.cs"));
        var summary = Regex.Match(code, @"ToolStepKind\.Options => ToolChoiceHints\.Join\(\[.*?\]\),", RegexOptions.Singleline).Value;

        Assert.Multiple(() =>
        {
            Assert.That(summary, Is.Not.Empty, "résumé de l'étape Options");
            Assert.That(summary, Does.Contain("ToolsPageRules.EffectiveParallelism(_Parallelism, _MaxParallelism)"), "le résumé borne comme le lancement");
            Assert.That(summary, Does.Not.Contain("_Parallelism <= 1"), "jamais la valeur brute");
            Assert.That(code, Does.Contain("var parallelism = ToolsPageRules.EffectiveParallelism(_Parallelism, _MaxParallelism);"), "le lancement utilise la même règle");
        });
    }

    [Test]
    public void EffectiveParallelism_WhenOutOfRange_ShouldStayWithinOneAndTheMaximum() =>
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.EffectiveParallelism(0, 10), Is.EqualTo(1));
            Assert.That(ToolsPageRules.EffectiveParallelism(-3, 10), Is.EqualTo(1));
            Assert.That(ToolsPageRules.EffectiveParallelism(50, 10), Is.EqualTo(10));
            Assert.That(ToolsPageRules.EffectiveParallelism(4, 10), Is.EqualTo(4));
        });
}
