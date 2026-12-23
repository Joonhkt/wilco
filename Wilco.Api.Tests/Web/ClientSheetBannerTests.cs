using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class ClientSheetBannerTests
{
    private static string Razor(string name) => File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Clients", name));

    // "Semaphore is not set up" is said once per page (the header banner), neither in the rows of untracked tasks nor in the tabs.
    [Test]
    public void ClientSheet_WhenSemaphoreIsNotSet_ShouldShowOneBannerOnly()
    {
        var detail = Razor("ClientDetail.razor");
        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(detail, "<ConnectorNotConfigured Name=\"Semaphore\""), Is.EqualTo(1));
            Assert.That(detail, Does.Not.Contain("non suivie : Semaphore n'est pas réglé"));
            foreach (var tab in Directory.GetFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Clients"), "Client*Tab.razor"))
                Assert.That(File.ReadAllText(tab), Does.Not.Contain("<ConnectorNotConfigured Name=\"Semaphore\""), Path.GetFileName(tab));
        });
    }
}
