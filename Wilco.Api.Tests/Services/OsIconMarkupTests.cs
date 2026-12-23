using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Small system icon: a single component, without hard-coded color, placed between the type icon and the name.</summary>
[TestFixture]
public sealed class OsIconMarkupTests
{
    [Test]
    public void OsIcon_ShouldBeOneInlineMonochromeSvgNamedAfterTheSystem()
    {
        var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "OsIcon.razor");

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("<svg viewBox=\"0 0 24 24\"").And.Contain("fill=\"currentColor\""), "SVG en ligne, couleur du texte");
            Assert.That(markup, Does.Contain("aria-label=\"@_Title\"").And.Contain("title=\"@_Title\"").And.Contain("OsFamilies.Title"), "le nom de l'OS en infobulle et pour les lecteurs d'écran");
            Assert.That(Regex.IsMatch(markup, "#[0-9a-fA-F]{3,8}\\b|rgb\\(|hsl\\(|(fill|stroke)=\"(?!none|currentColor)"), Is.False, "aucune couleur en dur");
            foreach (var family in Enum.GetNames<global::Entities.Services.OsFamily>().Where(f => f != "Unknown"))
                Assert.That(markup, Does.Contain($"case OsFamily.{family}:"), $"un tracé pour {family}");
            Assert.That(markup, Does.Contain("default:"), "un glyphe neutre pour un système inconnu");
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
