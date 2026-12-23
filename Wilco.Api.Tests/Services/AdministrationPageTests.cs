namespace Wilco.Api.Tests.Services;

/// <summary>Administration page: the recycle bin tile states the configured duration, not a hard-coded number.</summary>
[TestFixture]
public sealed class AdministrationPageTests
{
    [Test]
    public void TuileCorbeille_AfficheLaDureeReglee()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Administration", "AdministrationPage.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Not.Contain("restaurables 30 jours"), "la durée vient du réglage de la corbeille");
            Assert.That(markup, Does.Contain("TrashSettings.RetentionDays").And.Contain("restaurables {0}"));
        });
    }
}
