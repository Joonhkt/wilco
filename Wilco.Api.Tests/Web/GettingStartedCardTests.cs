using System.Text.RegularExpressions;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>"Getting started" card: each line leads somewhere that exists, and the volume help describes those of the single compose.</summary>
[TestFixture]
public sealed partial class GettingStartedCardTests
{
    private static string Read(params string[] parts) => ReadSource(Path.Combine([DemoCompose.Root, .. parts]));

    [Test]
    public void Card_WhenItLinksToTheVolumeHelp_ShouldPointToAnExistingAnchorOfTheInstallationHelp()
    {
        var card = Read("Wilco.Web", "Pages", "GettingStartedCard.razor");
        var link = HelpLink().Match(card);

        Assert.Multiple(() =>
        {
            Assert.That(link.Success, Is.True, "la ligne « Sauvegarder les volumes » renvoie à l'aide");
            Assert.That(Read("docs", link.Groups["page"].Value + ".md"), Does.Contain("{#" + link.Groups["anchor"].Value + "}"));
            Assert.That(Read("docs", "en", link.Groups["page"].Value + ".md"), Does.Contain("{#" + link.Groups["anchor"].Value + "}"));
        });
    }

    /// <summary>Volumes of the profiles (connector of another site, demo): outside the default installation described in the "Data and backup" section.</summary>
    private static readonly string[] _ProfileVolumes = ["connecteur-coffre", "demo-certs"];

    [Test]
    public void BackupHelp_WhenComparedToTheSingleCompose_ShouldNameEveryVolumeOfIt()
    {
        var compose = Read("docker-compose.yml");
        var volumes = Regex.Matches(compose[compose.IndexOf("\nvolumes:", StringComparison.Ordinal)..], @"^  ([a-z][a-z-]+):\s*$", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).Except(_ProfileVolumes).ToList();
        var section = Read("docs", "installation.md");
        section = section[section.IndexOf("## Données et sauvegarde", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("\n## Mise à jour", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(volumes, Is.Not.Empty);
            Assert.That(volumes.Where(v => !section.Contains($"`{v}`", StringComparison.Ordinal) && !section.Contains($"`{v}.tgz`", StringComparison.Ordinal)), Is.Empty, "un volume du compose manque dans l'aide");
        });
    }

    [GeneratedRegex(@"href=""/help/(?<page>[a-z-]+)#(?<anchor>[a-z-]+)""[^>]*><i class=""bi bi-book""")]
    private static partial Regex HelpLink();
}
