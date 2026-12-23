using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Reconnecting to the server: the same spinner as loading pages (logo horizon), never a spinning wheel.</summary>
[TestFixture]
public sealed class ReconnectSpinnerMarkupTests
{
    [Test]
    public void ReconnectModal_ShouldShowThePageLoaderWithoutASpinningRing()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var app = ReadSource(Path.Combine(web, "App.razor"));
        var css = ReadSource(Path.Combine(web, "wwwroot", "css", "proxmox.css")).ReplaceLineEndings("\n");
        var rule = Regex.Match(css, @"\.reconnect-modal-spinner \{(?<b>[^}]*)\}").Groups["b"].Value;

        Assert.Multiple(() =>
        {
            Assert.That(app, Does.Contain("AdditionalClass=\"reconnect-modal-spinner\""));
            Assert.That(app, Does.Not.Contain("<LoadingSpinner Inline=\"true\" AdditionalClass=\"reconnect-modal-spinner\""), "grand format : le petit masque l'échelle et les repères");
            Assert.That(rule, Does.Contain("width: 5rem"), "taille des pages en chargement");
            Assert.That(rule, Is.Not.Empty);
            Assert.That(rule, Does.Not.Contain("animation"), "pas de tour complet ajouté");
            Assert.That(rule, Does.Not.Contain("border"), "pas d'anneau");
        });
    }
}
