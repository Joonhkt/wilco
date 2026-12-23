using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Reserved help pages typed by hand (/help/numeros): refused to whoever lacks the rights they describe, no longer
///     merely hidden from the table of contents, the menu and search.
/// </summary>
[TestFixture]
public sealed class DocsSectionsReservedTests
{
    private const string Readme = """
        # Documentation

        ## Infrastructure

        - [Santé](sante.md)
        - [Configuration](configuration.md)

        ## Commun

        - [Numéro des opérations](numeros.md)
        - [Navigation](navigation.md)
        """;

    private static readonly IReadOnlyList<DocsSection> _Sections = DocsSections.Parse(Readme);
    private static readonly string[] _Infrastructure = [Spaces.Infrastructure];

    [TestCase("numeros")]
    [TestCase("configuration")]
    public void Resolve_WhenAReservedPageIsTypedWithoutItsRoles_ShouldRefuseIt(string slug)
    {
        var target = DocsSections.Resolve(_Sections, _Infrastructure, slug, null, Spaces.Infrastructure, inAny: _ => false);

        Assert.Multiple(() =>
        {
            Assert.That(target.Reserved, Is.True);
            Assert.That(target.Slug, Is.Null, "le texte de la page n'est pas montré");
            Assert.That(target.Space, Is.EqualTo(Spaces.Infrastructure), "l'aide reste ouverte autour du refus");
        });
    }

    [Test]
    public void Resolve_WhenAReservedPageIsTypedWithItsRoles_ShouldShowIt()
    {
        var target = DocsSections.Resolve(_Sections, _Infrastructure, "numeros", null, Spaces.Infrastructure, inAny: roles => roles == UserRoles.ReadAudit);

        Assert.That(target, Is.EqualTo(new HelpTarget(Spaces.Infrastructure, "numeros")));
    }

    [Test]
    public void Resolve_WhenAnOpenPageIsTyped_ShouldShowIt()
    {
        var target = DocsSections.Resolve(_Sections, _Infrastructure, "navigation", null, Spaces.Infrastructure, inAny: _ => false);

        Assert.That(target, Is.EqualTo(new HelpTarget(Spaces.Infrastructure, "navigation")));
    }

    [Test]
    public void IsMissing_WhenTheSlugHasNoPage_ShouldBeTrueOnlyForAnOpenTarget()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new HelpTarget(Spaces.Infrastructure, "nope").IsMissing(false), Is.True);
            Assert.That(new HelpTarget(Spaces.Infrastructure, "navigation").IsMissing(true), Is.False);
            Assert.That(new HelpTarget(Spaces.Infrastructure, null, Spaces.Labo).IsMissing(false), Is.False, "refusée : autre écran");
            Assert.That(new HelpTarget(Spaces.Infrastructure, null, Reserved: true).IsMissing(false), Is.False, "réservée : autre écran");
        });
    }

    [Test]
    public void Matches_WhenTheQueryIsPastedVeryLong_ShouldCutItAndAnswerAtOnce()
    {
        var pasted = new string('a', 40_000);
        var limit = new string('a', TextRules.MaxSearchLength);

        Assert.Multiple(() =>
        {
            Assert.That(TextRules.Search(pasted), Has.Length.EqualTo(TextRules.MaxSearchLength));
            Assert.That(DocsSections.Matches(pasted, "Santé"), Is.False);
            Assert.That(DocsSections.Matches(limit + "zzz", limit + "b"), Is.True, "coupée à la limite");
            Assert.That(WebLinks.MatchesSearch(pasted, ["Datacenter"]), Is.False);
        });
    }
}
