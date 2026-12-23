using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     VM page reused from one VM to another: the tabs are recreated for the displayed VM (the console of the
///     previous one closed, its rules, snapshots, tasks never shown under the next one), and a reading issued for the previous one never lands
///     on the next one.
/// </summary>
[TestFixture]
public sealed partial class VmDetailTabsKeyTests
{
    [Test]
    public void Render_WhenTheSheetMovesToAnotherVm_ShouldRecreateEveryTab()
    {
        var markup = Source("VmDetail.razor");
        var tabs = TabSwitch().Match(markup).Value;

        Assert.Multiple(() =>
        {
            Assert.That(tabs, Does.Contain("<div class=\"vm-tab-card\" role=\"tabpanel\" @key=\"SheetKey\">"), "zone des onglets clée par la VM");
            Assert.That(markup, Does.Match(@"<GuestSummaryTab @key=""SheetKey"""), "onglet Résumé clé par la VM");
            Assert.That(markup, Does.Match(@"<GuestGone @key="), "écran « VM supprimée » clé par l'adresse");
        });
    }

    [Test]
    public void SheetKey_WhenTheNextVmIsLoading_ShouldStayTheDisplayedVm()
    {
        var code = Source("VmDetail.razor.cs");

        Assert.That(code, Does.Contain("SheetKey => (_Guest!.Datacenter.Id, _Guest.Summary.VmId);"),
            "clé de la VM affichée, pas de l'adresse : l'onglet n'est jamais recréé avec les données de la précédente");
    }

    [TestCase("RefreshLockAsync", "GetGuestTasksAsync")]
    [TestCase("RefreshLockInfoAsync", "GetGuestLockAsync")]
    [TestCase("LoadBadgesAsync", "await snapshotsTask")]
    [TestCase("LoadBadgesAsync", "await backupsTask")]
    [TestCase("LoadEvacuatedAsync", "GetEvacuatedGuestsAsync")]
    [TestCase("LoadSheetAsync", "LoadClientAsync")]
    public void Read_WhenTheSheetMovedToAnotherVm_ShouldPaintNothing(string method, string read)
    {
        var body = Body(Source("VmDetail.razor.cs"), method);
        var at = body.IndexOf(read, StringComparison.Ordinal);

        Assert.That(at, Is.GreaterThan(0), $"{read} introuvable dans {method}");
        var after = body[at..];
        var guard = after.IndexOf("key != (DatacenterId, VmId)", StringComparison.Ordinal);
        var next = after.IndexOf("await ", read.StartsWith("await", StringComparison.Ordinal) ? 6 : 0, StringComparison.Ordinal);
        Assert.That(guard, Is.GreaterThan(0).And.LessThan(next < 0 ? int.MaxValue : next), $"{method} : contrôle de la VM après {read}");
    }

    [Test]
    public void RefreshProgressAsync_WhenTheBannerFollowsAnotherTask_ShouldDropTheLog()
    {
        var body = Body(Source("VmDetail.razor.cs"), "RefreshProgressAsync");

        Assert.That(body, Does.Match(@"GetTaskLogAsync\(task\.DatacenterId, task\.Upid\);\s+//[^\n]*\n\s+if \(_LockTask\?\.Upid != task\.Upid \|\| _Disposed\)\s+return;"));
    }

    [Test]
    public void OnSoftwareRefreshedAsync_WhenTheReadIsOfAnotherVm_ShouldIgnoreIt()
    {
        var body = Body(Source("VmDetail.razor.cs"), "OnSoftwareRefreshedAsync");

        Assert.That(body.IndexOf("GuestSheetRules.IsSameGuest(_Guest, read.DatacenterId, read.VmId)", StringComparison.Ordinal),
            Is.GreaterThan(0).And.LessThan(body.IndexOf("_Software = read;", StringComparison.Ordinal)));
    }

    [Test]
    public void DisposeAsync_WhenAReadIsStillInFlight_ShouldStopTimersAndLiveWatch()
    {
        var code = Source("VmDetail.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Match(@"public async ValueTask DisposeAsync\(\)\s+\{\s+_Disposed = true;"));
            Assert.That(Body(code, "WatchLiveStateAsync"), Does.Contain("if (_Disposed && _LiveWatch is { } late)"));
            Assert.That(Body(code, "StartLockTimerAsync"), Does.Contain("if (_Disposed || _LockTimer is not null)"));
            Assert.That(code, Does.Match(@"TaskWatchSeconds\)\)\);\s+if \(_Disposed\)\s+return;\s+_TaskWatch = new Timer"));
        });
    }

    [TestCase("GuestSoftwareTab.razor", "RefreshAsync", "GetGuestSoftwareAsync")]
    [TestCase("GuestServicesTab.razor", "RefreshAsync", "RefreshGuestServicesAsync")]
    public void Refresh_WhenTheTabWasLeft_ShouldNotRaiseTheResult(string tab, string method, string read)
    {
        var source = Source(tab);
        var body = Body(source, method);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.StartWith("@implements IDisposable"));
            Assert.That(source, Does.Contain("public void Dispose() => _Disposed = true;"));
            Assert.That(body.IndexOf("if (_Disposed)", StringComparison.Ordinal),
                Is.GreaterThan(body.IndexOf(read, StringComparison.Ordinal)).And.LessThan(body.IndexOf("OnRefreshed.InvokeAsync", StringComparison.Ordinal)));
        });
    }

    [Test]
    public void ReadCpuAsync_WhenTheCardMovedToAnotherVm_ShouldKeepTheNewVmCpu()
    {
        var body = Body(Source("GuestConfigCard.razor"), "ReadCpuAsync");

        Assert.That(body, Does.Match(@"GetGuestCpuTypeAsync\([^\n]*\);\s+//[^\n]*\n\s+if \(key != _CpuKey\)\s+return;"));
    }

    [Test]
    public void OnTaskUpdated_WhenOnlyTheProgressChanged_ShouldNotReread()
    {
        var source = Source("GuestTasksTab.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("task.IsFinished || _Tasks?.Any(t => t.Upid == task.Upid) != true"));
            Assert.That(Body(source, "LoadAsync"), Does.Contain("if (!_Requests.IsCurrent(request))"));
        });
    }

    [Test]
    public void OnParametersSetAsync_WhenAnAiCommandTargetsTheOpenConsole_ShouldTakeIt()
    {
        var body = Regex.Match(Source("GuestConsoleTab.razor"), @"protected override async Task OnParametersSetAsync\(\).*?\r?\n    }\r?\n", RegexOptions.Singleline).Value;

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("_Terminals.TakeGuest(Datacenter.Id, Guest.Summary.VmId)"));
            Assert.That(body, Does.Contain("!_Rendered"), "le premier rendu garde sa propre prise");
        });
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Vms", file)).ReplaceLineEndings("\n");

    private static string Body(string source, string method) =>
        Regex.Match(source, $@"private (async )?Task {method}\([^\n]*\)\n    {{\n.*?\n    }}\n", RegexOptions.Singleline).Value;

    [GeneratedRegex(@"<div class=""vm-tab-card""[^\n]*\n\s+@switch \(CurrentTab\)")]
    private static partial Regex TabSwitch();
}
