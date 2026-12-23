using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Common" area: section titles without underline, shipped firewall templates translated.</summary>
[TestFixture]
public sealed class SectionTitlesAndBuiltinTranslationTests
{
    /// <summary>Rule "never underline nor edging" (CLAUDE.md, point 5): no line under section titles.</summary>
    [TestCase(".section-title")]
    [TestCase(".px-section-title")]
    public void SectionTitles_WhenScanned_ShouldHaveNoBorderBelow(string selector)
    {
        var css = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
        var start = css.IndexOf("\n" + selector + " {", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), selector);
        var body = css[start..css.IndexOf('}', start)];

        Assert.That(body, Does.Not.Contain("border-bottom"));
    }

    /// <summary>A shipped, unmodified firewall template reads in the interface language, a modified template keeps its words.</summary>
    [Test]
    public void Display_WhenSeededBuiltinAndInterfaceIsEnglish_ShouldTranslateItButKeepAnEditedOne()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var french = Languages.FrenchCulture;
            System.Globalization.CultureInfo.CurrentUICulture = french;
            var seeded = FirewallProfileRules.Builtins().First(b => b.BuiltinKey == "site-web");
            System.Globalization.CultureInfo.CurrentUICulture = Languages.EnglishCulture;
            var english = FirewallProfileRules.Builtins().First(b => b.BuiltinKey == "site-web");

            Assert.Multiple(() =>
            {
                Assert.That(seeded.Description, Is.Not.EqualTo(english.Description));
                Assert.That(FirewallProfileRules.Display(seeded), Is.EqualTo((english.Name, english.Description)));
                Assert.That(FirewallProfileRules.Display(seeded with { Description = "Mon texte" }).Description, Is.EqualTo("Mon texte"));
            });
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
