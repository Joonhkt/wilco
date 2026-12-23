namespace Wilco.Api.Tests.Services;

/// <summary>Health, greyed-out "Add the link": the reason for the block is stated in the app's tooltip, not in a plain title.</summary>
[TestFixture]
public sealed class HealthBlockedReasonMarkupTests
{
    [Test]
    public void HealthPage_WhenRootTotpLeavesOtherAccounts_ShouldShowTheNoteOnTheRowOutsideTheButtonTitle()
    {
        var page = Read("HealthPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("<span class=\"health-others-note\"><i class=\"bi bi-info-circle\" aria-hidden=\"true\"></i> @note</span>"));
            Assert.That(page, Does.Contain("@OtherAccountsLine(finding)"));
            Assert.That(page, Does.Not.Contain("title=\"@(blocked ? null : $\"{T(settle.Hint)} {HealthSolutionRules.OtherAccountsNote"));
        });
    }

    private static string Read(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", file));
}
