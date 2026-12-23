namespace Wilco.Api.Tests.Services;

/// <summary>Sessions, tokens and tasks: ratchets on the markup they touch.</summary>
[TestFixture]
public sealed class SessionsAndTokensMarkupTests
{
    /// <summary>Emergency session: "Log out" in the red banner, where the instruction is read.</summary>
    [Test]
    public void BreakGlassBanner_WhenShown_ShouldCarryTheSignOutButton()
    {
        var layout = Read("Wilco.Web", "Shared", "MainLayout.razor");
        var banner = layout[layout.IndexOf("BreakGlass: true", StringComparison.Ordinal)..layout.IndexOf("MailToVerify: true", StringComparison.Ordinal)];

        Assert.That(banner, Does.Contain("<form method=\"post\" action=\"/auth/logout\"").And.Contain("<AntiforgeryToken/>")
            .And.Contain("<i class=\"bi bi-box-arrow-right\" aria-hidden=\"true\"></i> @T(\"Se déconnecter\")"));
    }

    /// <summary>Unreadable rights: "access denied" everywhere, My account included, recorded in the log like the other refusals.</summary>
    [Test]
    public void Controllers_WhenTheAccessCannotBeRead_ShouldAnswerForbiddenEverywhere()
    {
        var controllers = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Api", "Controllers"), "*.cs", SearchOption.AllDirectories);
        var notFound = controllers.Where(f => File.ReadAllText(f).Contains("NotFound(Messages.Error_Access_Unavailable)", StringComparison.Ordinal)
                                              || File.ReadAllText(f).Contains("NotFound(Entities.Resources.Messages.Error_Access_Unavailable)", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();

        Assert.That(notFound, Is.Empty, "ApiException.Forbidden(Messages.Error_Access_Unavailable)");
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
