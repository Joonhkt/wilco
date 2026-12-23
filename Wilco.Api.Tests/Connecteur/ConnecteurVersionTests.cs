using System.Text.RegularExpressions;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     Version announced by the connector (hello, heartbeat, "maj decider"): that of the assembly, which must be the published version,
///     otherwise the update thinks it is already up to date or waits for a version other than the running one.
/// </summary>
[TestFixture]
public sealed class ConnecteurVersionTests
{
    [TestCase("Wilco.Connecteur.Host/Dockerfile")]
    [TestCase("deploy/connecteur/lxc/Dockerfile")]
    public void VersionImage_ShouldMatchPublishedVersion(string fichier)
    {
        var texte = File.ReadAllText(Path.Combine([DemoCompose.Root, .. fichier.Split('/')])).Replace("\r", "", StringComparison.Ordinal);
        var construction = Regex.Match(texte, @"FROM [^\n]+ AS build\n(?<etape>.*?)(?=\nFROM |\z)", RegexOptions.Singleline).Groups["etape"].Value;
        var publication = Regex.Match(construction, @"dotnet publish(?:[^\n]*\\\n)*[^\n]*").Value;

        Assert.Multiple(() =>
        {
            Assert.That(construction, Does.Contain("ARG VERSION"), "la version publiée (--build-arg VERSION) est connue de l'étape de construction");
            Assert.That(construction, Does.Contain("version=\"-p:Version=$VERSION\""), "une version numérique devient la version de l'assemblage");
            Assert.That(publication, Does.Contain("$version"), "la version publiée est compilée dans l'assemblage");
        });
    }
}
