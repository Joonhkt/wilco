using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Lab pages: source guards for the screen defects and the order of the scheduler's arming.</summary>
[TestFixture]
public sealed class LaboPageMarkupTests
{
    private static string Page(string name) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Labo", name));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        return source[start..(end < 0 ? source.Length : end)];
    }

    [Test]
    public void EnvironmentPage_WhenOneVmIsStoppedAndAnotherRuns_ShouldOfferStartInTheConnectBlock()
    {
        var source = Page("LaboEnvironment.razor");
        var connect = source[source.IndexOf("id=\"env-connect-title\"", StringComparison.Ordinal)..source.IndexOf("<div class=\"env-grid\">", StringComparison.Ordinal)];
        Assert.That(Regex.Count(connect, Regex.Escape("@StartButton(env, ready, canStart, vmCount)")), Is.EqualTo(2), "sous la liste des VM en marche, et seul quand aucune ne tourne");
        Assert.That(connect, Does.Match(@"@Connect\(env, vm\)\s*\}[\s\S]*?@if \(canStart\)\s*\{\s*@StartButton"));
        Assert.That(source, Does.Contain("PowerAsync(LaboPowerAction.Start)"));
    }

    [Test]
    public void EnvironmentPage_WhenAnOptionIsBeingSent_ShouldDisableBothCheckboxesAndResyncOnFailure()
    {
        var source = Page("LaboEnvironment.razor");
        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(source, Regex.Escape("disabled=\"@(_Access.IsViewingAs || _SettingOptions)\"")), Is.EqualTo(2));
            var body = Method(source, "private async Task SetOptionsAsync(");
            Assert.That(body, Does.Contain("_SettingOptions = true").And.Contain("_SettingOptions = false").And.Contain("_OptionsKey++"), "case relue quand l'envoi échoue");
            Assert.That(source, Does.Contain("@key=\"_OptionsKey\""));
        });
    }

    [Test]
    public void EnvironmentPage_WhenTheReadFailsOnTheNetwork_ShouldKeepTheSheet()
    {
        var body = Method(Page("LaboEnvironment.razor"), "private async Task LoadAsync()");
        Assert.That(body, Does.Contain("LaboRules.KeepsEnvironmentOnError(response.Error?.Code)"));
    }

    [Test]
    public void NewDialog_WhenSizingByDefault_ShouldUseTheSharedRuleWithTheCapacityVerdict()
    {
        var source = Page("LaboNewDialog.razor");
        Assert.That(source, Does.Contain("LaboHome.DefaultSize(").And.Contain("LaboCapacity.FitsAtMemory(").And.Not.Contain("MemoryMb = memoryMb })]) is null"));
    }

    [Test]
    public void SettingsPage_WhenSavingWhileAQuotaIsEdited_ShouldCloseTheEditBeforeReloadingTheQuotas()
    {
        var body = Method(Page("LaboSettingsPage.razor"), "private async Task SaveSettingsAsync(");
        var close = body.IndexOf("_EditedQuota = null", StringComparison.Ordinal);
        Assert.That(close, Is.GreaterThanOrEqualTo(0));
        Assert.That(close, Is.LessThan(body.IndexOf("await LoadQuotasAsync()", StringComparison.Ordinal)));
        Assert.That(body, Does.Contain("_QuotaError = null"));
    }

    [Test]
    public void TemplatesPage_WhenTheQuotasReadFails_ShouldShowTheError()
    {
        var source = Page("LaboTemplates.razor");
        Assert.That(source, Does.Contain("<ApiErrorAlert Error=\"_QuotasError\"").And.Contain("_QuotasError = quotas.Error"));
    }

    [Test]
    public void Schedule_WhenADeletionIsStillInItsRetryDelay_ShouldNotArmTheDatacenter()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "LaboService.Schedule.cs"));
        var loop = source[source.IndexOf("foreach (var env in envs)", StringComparison.Ordinal)..];
        var firstArm = loop.IndexOf("await OpenPassAsync(", StringComparison.Ordinal);
        Assert.That(firstArm, Is.GreaterThan(loop.IndexOf("LaboRules.DeletionDue(", StringComparison.Ordinal)), "armé après le test « suppression due »");
        Assert.That(loop[..loop.IndexOf("LaboRules.DeletionDue(", StringComparison.Ordinal)], Does.Not.Contain("await OpenPassAsync("));
        Assert.That(Regex.Count(loop, Regex.Escape("await OpenPassAsync(")), Is.EqualTo(2), "suppression, puis les autres gestes");
        Assert.That(source, Does.Not.Contain("arming.Arm("), "le compte technique n'est jamais armé");
    }
}
