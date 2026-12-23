namespace Wilco.Api.Tests.Services;

/// <summary>Guards of the Operations area: interface defects that can be read in the code.</summary>
[TestFixture]
public sealed class OperationsPagesGuardTests
{
    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Web", .. parts])).ReplaceLineEndings("\n");

    [Test]
    public void HealthWhyText_WhenLong_ShouldHaveItsOwnCappedLineSoItNeverCrushesTheTitle()
    {
        var css = Read("Pages", "Health", "HealthPage.razor.css");
        var rule = css[css.LastIndexOf(".hp-why {", StringComparison.Ordinal)..]; // the base rule: the phone one precedes it in the style sheet
        rule = rule[..rule.IndexOf('}', StringComparison.Ordinal)];
        // No more cap in rem (the reason slipped between two buttons); "width: 0" + "min-width: 100%": it does not count in the "auto" column then
        // takes the row.
        Assert.That(rule, Does.Contain("width: 0;").And.Contain("min-width: 100%;").And.Not.Contain("max-width"));
    }

    [Test]
    public void HealthBottomCards_WhenTheHistoryTableDoesNotFit_ShouldStackInsteadOfScrolling()
    {
        var css = Read("Pages", "Health", "HealthPage.razor.css");
        Assert.That(css, Does.Contain("@media (max-width: 1599.98px) {\n    .health-list-bottom { grid-template-columns: minmax(0, 1fr); }"));
    }

    [Test]
    public void JobHistoryCsv_WhenTheListIsPaged_ShouldExportEveryRow() =>
        Assert.That(Read("Pages", "Tasks", "JobHistoryTab.razor"), Does.Contain("ExportAllAsync=\"LoadAllAsync\""));

    [Test]
    public void StopTaskDialog_ShouldNameTheTaskNotItsRawUpid() =>
        Assert.That(Read("Shared", "Components", "Proxmox", "TaskLogSession.cs"), Does.Not.Contain("task.Upid, kind"));

    [Test]
    public void JobInterruptDialog_ShouldCarryTheOperationTarget()
    {
        // A job's confirmation is written once (JobCancelGesture) and names the targeted datacenter; the operation's page uses it.
        Assert.That(Read("Pages", "Jobs", "JobPage.razor"), Does.Contain("JobCancelGesture.RunAsync"));
        Assert.That(Read("Shared", "Components", "Proxmox", "JobCancelGesture.cs"), Does.Contain("Target: target"));
    }

    [Test]
    public void LogsSearchField_ShouldUseTheSiteFont() =>
        Assert.That(Read("Pages", "Logs", "LogsPage.razor.css").Split('\n').Single(l => l.StartsWith(".lg-search-input", StringComparison.Ordinal)),
            Does.Not.Contain("font-mono"));
}
