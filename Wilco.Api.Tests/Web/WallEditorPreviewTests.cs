namespace Wilco.Api.Tests.Web;

/// <summary>
///     Setting up a wall (PO feedback: "the Preview button does not work"): the preview opened below the grid, off screen.
///     Now it opens on top of the page, in 16:9 like the TV, and takes focus (Esc closes it); the
///     button shows that it is open.
/// </summary>
[TestFixture]
public sealed class WallEditorPreviewTests
{
    private static readonly string Markup = ReadSource(In("Wilco.Web", "Pages", "Reports", "WallEditor.razor"));

    private static string In(params string[] parts) => Path.Combine([RepositoryRoot(), .. parts]);

    [Test]
    public void TogglePreview_WhenThePreviewOpens_ShouldBringItOnScreen()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Markup, Does.Contain("@onclick=\"TogglePreview\""), "le bouton Aperçu passe par TogglePreview");
            Assert.That(Markup, Does.Contain("_RevealPreview = _Preview;"), "seule l'ouverture donne le focus à l'aperçu");
            Assert.That(Markup, Does.Contain("InvokeVoidAsync(\"sidePanel.open\", _TvRef)"), "l'aperçu prend le focus une fois rendu");
            Assert.That(Markup, Does.Contain("<div id=\"@PreviewId\" class=\"wc-tv-frame\">"), "le cadre de la télé porte l'identifiant");
            Assert.That(Markup, Does.Contain("<WallBoard Wall=\"Draft\" Preview=\"true\" Framed=\"true\""), "le vrai rendu du mur, avec les changements non enregistrés");
        });
    }

    [Test]
    public void Preview_WhenOpen_ShouldShowTheTvInSixteenByNine()
    {
        var script = ReadSource(In("Wilco.Web", "wwwroot", "js", "dialog-helper.js"));
        var css = ReadSource(In("Wilco.Web", "Pages", "Reports", "WallEditor.razor.css"));

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("open: function (panel)"));
            Assert.That(css, Does.Contain("aspect-ratio: 16 / 9;"));
            Assert.That(Markup, Does.Contain("if (e.Key == \"Escape\")\n            _Preview = false;").Or.Contain("if (e.Key == \"Escape\")\r\n            _Preview = false;"));
        });
    }

    [Test]
    public void PreviewButton_WhenPressed_ShouldLookSelected()
    {
        var css = ReadSource(In("Wilco.Web", "Pages", "Reports", "WallEditor.razor.css"));

        Assert.That(css, Does.Contain(".wc-head .btn[aria-pressed=\"true\"] { background: var(--selected-bg); color: var(--selected-text); }"));
    }
}
