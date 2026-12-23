namespace Wilco.Api.Tests.Services;

/// <summary>
///     Links view with firewall and reverse proxy: without a verdict read, the simple view; tiles that filter,
///     small icons, read-only detail (no write call, the Firewall tab of the page to change a rule).
/// </summary>
[TestFixture]
public sealed class LinksFirewallMarkupTests
{
    [Test]
    public void LinksView_WhenFirewallUnread_ShouldHidePillsAndColumnsLikeBefore()
    {
        var view = Read("LinksView.razor");

        Assert.Multiple(() =>
        {
            Assert.That(view, Does.Contain("private bool Judged => Links.Links.Any(l => l.Firewall is { Verdict: not LinkVerdict.Unknown });"));
            Assert.That(view, Does.Contain("@if (Judged && verdict != LinkVerdict.Unknown)"), "pastille seulement si le verdict est lu");
            Assert.That(view, Does.Contain("<th scope=\"col\">@T(\"Pare-feu\")</th>").And.Contain("<th scope=\"col\">@T(\"Publié par\")</th>"));
            Assert.That(view, Does.Contain("T(\"Pare-feu Proxmox · à autoriser\")").And.Contain("T(\"Reverse proxy · aucun déclaré\")"), "barre « Vu par » (A4)");
            Assert.That(view, Does.Contain("T(\"Déclarer un proxy\")"));
        });
    }

    private static string Read(string file) =>
        ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", file)).Replace("\r\n", "\n", StringComparison.Ordinal);
}
