using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Page of a VM: markup guards for defects specific to Razor components (no bUnit in this repository): what the source must contain
///     for the screen to behave as expected.
/// </summary>
[TestFixture]
public sealed class FicheVmMarkupTests
{
    private static string Vms(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", file));

    private static string Shared(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", "Shared", "Components", .. parts]));

    /// <summary>Body of a method: from its signature to the next method.</summary>
    private static string Body(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
        var end = Regex.Match(source[(start + signature.Length)..], @"\r?\n    (?:private|public|protected|internal)\b").Index;
        return end <= 0 ? source[start..] : source.Substring(start, end + signature.Length);
    }

    [TestCase("GuestRenameDialog.razor")]
    [TestCase("GuestRebootDialog.razor")]
    [TestCase("GuestHaDialog.razor")]
    [TestCase("GuestMigrationDialog.razor")]
    [TestCase("GuestRestoreDialog.razor")]
    [TestCase("GuestFirewallRuleDialog.razor")]
    [TestCase("GuestFirewallDeleteDialog.razor")]
    public void ReouvertureEffaceLeRefusPrecedent(string dialog) =>
        Assert.That(Body(Vms(dialog), "public async Task ShowAsync("), Does.Contain("_ActionError = null"), dialog);

    [Test]
    public void CloudInitDriveDialog_ShouldFormatTheSizeForTheLanguage()
    {
        var source = Vms("GuestCloudInitDriveDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("<strong>4 Mio</strong>"));
            Assert.That(source, Does.Contain("DisplayFormat.Bytes(4L * 1024 * 1024)"));
        });
    }

    [Test]
    public void DeviceDialog_ShouldLinkToTheHaTab() =>
        Assert.That(Vms("GuestDeviceDialog.razor"), Does.Contain("AppLinks.Guest(Datacenter.Id, Guest.Summary.VmId, \"ha\")"));

    [Test]
    public void ServicesTab_WhenDetected_ShouldReadTheLinksAgain() =>
        Assert.That(Body(Vms("GuestServicesTab.razor"), "private async Task RefreshAsync()"), Does.Contain("ReadLinksAsync(_LinksFor)"));

    [Test]
    public void StaleLockDialog_ShouldSayNoneRunningOnlyWhenTrue_AndNameThePctCommandForAContainer()
    {
        var source = Vms("GuestStaleLockDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("@if (Tasks.All(t => t.IsFinished))"));
            Assert.That(source, Does.Contain("Guest.Summary.Type == GuestType.Lxc ? \"pct\" : \"qm\""));
            Assert.That(source, Does.Not.Contain("qm unlock par la clé"));
        });
    }

    [Test]
    public void StartupDialog_WhenTheOrderCannotBeRead_ShouldShowTheError()
    {
        var source = Vms("GuestStartupDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("<ApiErrorAlert Error=\"_ReadError\"/>"));
            Assert.That(source, Does.Contain("_ReadError = response is { Success: true, Data: not null } ? null : response.Error;"));
        });
    }

    [Test]
    public void SummaryTab_StartupCard_ShouldFollowTheConfigurationRight()
    {
        var source = Vms("GuestSummaryTab.razor");
        var at = source.IndexOf("Ordre de démarrage : ordre, pause", StringComparison.Ordinal);
        var before = source[Math.Max(0, at - 400)..at];
        Assert.That(before, Does.Contain("Guest.Allows(Capabilities.VmConfig) && !g.IsTemplate").And.Not.Contain("Capabilities.VmPower"));
    }

    [Test]
    public void SummaryTab_WhenAnOlderPeriodAnswersLate_ShouldIgnoreIt()
    {
        var body = Body(Vms("GuestSummaryTab.razor"), "private async Task LoadRrdAsync()");
        Assert.That(body, Does.Contain("var asked = _Timeframe;").And.Contain("if (asked != _Timeframe)"));
    }

    [Test]
    public void TagsPoolDialog_WhenTheTagsAreSavedButThePoolRefused_ShouldRefreshTheHeader()
    {
        var body = Body(Vms("GuestTagsPoolDialog.razor"), "private async Task SaveAsync()");
        Assert.That(body, Does.Contain("tagsSaved = true;").And.Contain("if (tagsSaved)"));
    }

    [Test]
    public void GuestPicker_CheckAll_ShouldOnlyTouchTheShownRows()
    {
        var source = Shared("Guests", "GuestPicker.razor");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("CheckAllAsync(shown, e.Value is true)"));
            Assert.That(source, Does.Contain("GuestPickRules.AllChecked(shown, SelectedSet)"));
            Assert.That(source, Does.Not.Contain("CheckAllAsync(visible"));
        });
    }

    [Test]
    public void HardwareMappingDialog_WhenANodeCannotBeRead_ShouldSayItIsUnreadable()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Datacenters", "HardwareMappingDialog.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("_Unreadable.Add(n)"));
            Assert.That(source, Does.Contain("T(\"lecture impossible\")"));
            Assert.That(source, Does.Contain("_Error = existing.Error"));
        });
    }

    [Test]
    public void ConsoleWindow_Production_hint_does_not_promise_a_code() =>
        Assert.That(Vms("ConsoleWindow.razor"), Does.Not.Contain("code à 4 chiffres"));

    [Test]
    public void ConsoleWindow_ViewAs_shows_unavailable_reason() =>
        Assert.That(Vms("ConsoleWindow.razor"), Does.Contain("@if (_Access.IsViewingAs)").And.Contain("Indisponible en « Voir comme »"));

    [Test]
    public void ConsoleWindow_Connect_WhenModuleImportFails_ShouldResetBusyAndShowError()
    {
        var body = Body(Vms("ConsoleWindow.razor"), "private async Task ConnectAsync()");
        Assert.That(body, Does.Contain("catch (JSException)").And.Contain("finally").And.Contain("_Busy = false;"));
    }

    [Test]
    public void ConsoleWindow_Retry_after_load_error_opens_the_console_when_vm_runs()
    {
        var source = Vms("ConsoleWindow.razor");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("OnRetry=\"RetryAsync\""));
            Assert.That(Body(source, "private async Task RetryAsync()"), Does.Contain("await LoadAsync();").And.Contain("await TryConnectAsync();"));
        });
    }

    [Test]
    public void ConsoleTab_WhenAScriptCannotBeLoaded_ShouldFailTheAttemptInsteadOfThrowing() =>
        Assert.That(Body(Vms("GuestConsoleTab.razor"), "private async Task<ConsoleAttempt> TryAsync("), Does.Contain("catch (JSException)"));

    [Test]
    public void AiConsoleBlock_WhenLeftDuringTheModuleImport_ShouldAbandonTheSession()
    {
        var body = Body(Shared("AiConsoleBlock.razor"), "private async Task StartAsync()");
        var import = body.IndexOf("\"import\"", StringComparison.Ordinal);
        Assert.That(body[import..], Does.Contain("if (_Disposed)").And.Contain("AbandonNodeShellAsync").And.Contain("catch (JSException)").And.Contain("_Module.DisposeAsync()"));
    }

    [Test]
    public void GuestPackagesDialog_WhenOneDatacenterIsRefused_ShouldStayOpen()
    {
        var body = Body(Shared("Proxmox", "GuestPackagesDialog.razor"), "private async Task StartAsync()");
        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("launched == groups.Count"));
            Assert.That(body, Does.Not.Contain("if (launched > 0 && _Dialog is not null)"));
            Assert.That(body, Does.Contain("_Excluded.Add((guest.DatacenterId, guest.VmId))"));
        });
    }

    [TestCase("Vms", "GuestRestoreDialog.razor")]
    [TestCase("Pbs", "PbsRestoreDialog.razor")]
    public void RestoreOver_ShouldNameTheSnapshotsItDeletes(string folder, string dialog) =>
        Assert.That(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", folder, dialog)), Does.Contain("<SnapshotsLostNote "), dialog);

    [Test]
    public void ListWindows_WhenAnActionIsClicked_ShouldUnfoldItInsteadOfOpeningAWindow()
    {
        var page = Vms("VmDetail.razor");
        (string List, string[] Forms)[] windows =
        [
            ("GuestDisksDialog.razor", ["GuestAddDiskDialog", "GuestEditDiskDialog", "GuestDetachDiskDialog", "GuestAttachDiskDialog", "GuestBootOrderDialog", "GuestCloudInitDriveDialog", "GuestCdromDialog",
                "GuestVolumeRemoveDialog", "GuestDisksMoveDialog"]),
            ("GuestNetworksDialog.razor", ["GuestAddNetworkDialog", "GuestNicLinkDialog", "GuestDeviceDialog"])
        ];
        Assert.Multiple(() =>
        {
            foreach (var (list, forms) in windows)
            {
                var source = Vms(list);
                Assert.That(source, Does.Contain("@inherits PanelWindow").And.Not.Match(@"@onclick=""\(\) => On[A-Z]"), list);
                foreach (var form in forms)
                {
                    Assert.That(source, Does.Match($@"<{form} [^>]*OnClosed=""Fold"""), form);
                    Assert.That(page, Does.Not.Contain($"<{form} "), $"{form}: in its list window only");
                }
            }
        });
    }
}
