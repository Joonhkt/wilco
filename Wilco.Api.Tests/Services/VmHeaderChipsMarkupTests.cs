namespace Wilco.Api.Tests.Services;

/// <summary>VM page, header: a single row of pills under the identity, Docker containers, then Services · N, then updates (MAJ · N).</summary>
[TestFixture]
public sealed class VmHeaderChipsMarkupTests
{
    [Test]
    public void GuestSoftwareTab_ShouldTitleTheSystemAndShowUpdatesInABigPill()
    {
        var markup = Read("Wilco.Web", "Pages", "Vms", "GuestSoftwareTab.razor");
        var css = Read("Wilco.Web", "Pages", "Vms", "GuestSoftwareTab.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("gsw-sum-title").And.Contain("@UpdatesPill()"), "le système en titre, la pastille à côté");
            Assert.That(markup, Does.Contain("gsw-upd gsw-upd-ok").And.Contain("T(\"À jour\")"), "verte");
            Assert.That(markup, Does.Contain("gsw-upd gsw-upd-pending").And.Contain("OnUpdatePackages.InvokeAsync()"), "jaune, cliquable vers la mise à jour");
            Assert.That(markup, Does.Contain("gsw-upd gsw-upd-unread").And.Contain("T(\"non lu\")"), "grise");
            Assert.That(markup, Does.Not.Contain("mises à jour en attente\", count"), "l'état n'est plus noyé dans la ligne des paquets");
            Assert.That(css, Does.Contain(".gsw-upd { display: inline-flex;").And.Contain(".gsw-upd-ok { background: var(--success-bg)")
                .And.Contain(".gsw-upd-pending { background: var(--warning-bg)"));
        });
    }

    private static string Read(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            dir = dir.Parent;
        return ReadSource(Path.Combine([dir!.FullName, .. path]));
    }
}
