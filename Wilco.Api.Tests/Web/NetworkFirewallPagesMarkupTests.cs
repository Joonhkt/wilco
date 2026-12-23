namespace Wilco.Api.Tests.Web;

/// <summary>Network and firewall screens: guards read in the markup (no component rendering in this repository).</summary>
[TestFixture]
public sealed class NetworkFirewallPagesMarkupTests
{
    private static string Page(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", "Pages", .. path])).ReplaceLineEndings("\n");

    [Test]
    public void Render_WhenAccessRulesPresent_ShouldShowOnlyProtectedBanner()
    {
        var source = Page("Datacenters", "NodeFirewallTab.razor");
        var blocked = source.IndexOf("@if (CanManage && fw.WriteBlocked is { } blocked)", StringComparison.Ordinal);
        var warning = source.IndexOf("perdrait l'accès à ce nœud", StringComparison.Ordinal);
        var branch = source[blocked..warning];

        Assert.That(blocked, Is.GreaterThan(0));
        Assert.That(branch, Does.Contain("else if (fw.Access is not { Gui: true, Ssh: true })"));
        Assert.That(branch, Does.Not.Contain("\n    else\n"));
    }

    [Test]
    public void Footer_WhenNothingToAlign_ShouldShowSingleCloseButton()
    {
        var source = Page("Health", "NetworkAlignDialog.razor");
        var footer = source[source.IndexOf("<Footer>", StringComparison.Ordinal)..];

        Assert.That(source, Does.Contain("CloseLabel=\"@(NothingToAlign && !_Loading && _Error is null ? T(\"Fermer\") : T(\"Annuler\"))\""));
        Assert.That(footer[..footer.IndexOf("</Footer>", StringComparison.Ordinal)], Does.Not.Contain("_Dialog.CloseAsync()"));
    }

    [Test]
    public void Request_WhenZoneChangedToNoDhcp_ShouldNotSendRange()
    {
        var source = Page("Sdn", "SdnNewVnetDialog.razor");

        Assert.That(source, Does.Contain("private SdnNewVnetRequest Request => SdnRules.Effective(Page, Typed);"));
    }

    [Test]
    public void Apply_WhenTheAnswersChangeDuringThePreview_ShouldNotKeepThePreview()
    {
        var source = Page("Tools", "FirewallProfileApplyDialog.razor");
        var request = source[source.IndexOf("private FirewallProfileApplyRequest Request() => new()", StringComparison.Ordinal)..];

        // The answers are copied: the fingerprint taken after the wait compares the sent request with today's, not the same dictionary twice.
        Assert.That(request[..request.IndexOf("};", StringComparison.Ordinal)], Does.Contain("Values = new Dictionary<string, string>(_Chosen[p.Key], StringComparer.Ordinal)"));
    }

    [Test]
    public void Fingerprint_WhenTheNicCheckboxIsToggled_ShouldKeepThePreview()
    {
        var source = Page("Tools", "FirewallProfileApplyDialog.razor");

        Assert.That(source, Does.Contain("Serialize(request with { TickNicFirewall = false })"));
    }

    [Test]
    public void Markup_WhenAPortsVariableHasNoDefault_ShouldMarkItRequired()
    {
        var source = Page("Tools", "FirewallProfileApplyDialog.razor");

        Assert.That(source, Does.Contain("@FirewallProfileRules.VariableLabel(profile, v)@(FirewallProfileRules.AnswerRequired(v) ? \" *\" : \"\")"));
        Assert.That(source, Does.Not.Contain("? \"8080,8443\" :"));
    }

    [Test]
    public void Footer_WhenTheProfileTargetsAreNotRead_ShouldNotOfferTheSimpleSave()
    {
        var source = Page("Tools", "FirewallProfileEditorDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("_TargetsPending = profile is { TargetCount: > 0 };"));
            Assert.That(source, Does.Contain("_TargetsPending = !(applications.Success && datacenters.Success);"));
            Assert.That(source, Does.Contain("disabled=\"@(_Busy || _TargetsPending)\""));
        });
    }
}
