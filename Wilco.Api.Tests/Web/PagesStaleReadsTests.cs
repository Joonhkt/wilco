using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Superseded readings: a response issued for another object (datacenter, backup, person,
///     tool) never lands under the one displayed, especially when an action is then started from what is displayed.
/// </summary>
[TestFixture]
public sealed class PagesStaleReadsTests
{
    [Test]
    public void AnalyseAsync_WhenTheDatacenterChangedDuringTheAnalysis_ShouldDropIt()
    {
        var body = Body(Source("Tools/RamReclaimPanel.razor"), "AnalyseAsync");

        Assert.Multiple(() =>
        {
            Assert.That(body.IndexOf("_Reads.Renew();", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(body.IndexOf("await ", StringComparison.Ordinal)));
            Assert.That(body, Does.Match(@"GetRamReclaimAnalysisAsync\(dc, ct: ct\);\s+//[^\n]*\n\s+if \(ct\.IsCancellationRequested \|\| dc != _DcId\)\s+return;"));
        });
    }

    [Test]
    public void ApplyAsync_WhenTheAnalysisIsOfAnotherDatacenter_ShouldSendNothing()
    {
        var body = Body(Source("Tools/RamReclaimPanel.razor"), "ApplyAsync");

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("_AnalysedDc != dc"));
            Assert.That(body, Does.Contain("new RamReclaimRequest { VmIds = vmIds, DatacenterId = dc }"), "l'API refuse aussi un autre datacenter");
        });
    }

    [Test]
    public void LoadOptionsAsync_WhenTheDialogWasReopenedOnAnotherSnapshot_ShouldDropTheRead()
    {
        var source = Source("Pbs/PbsRestoreDialog.razor");
        var body = Body(source, "LoadOptionsAsync");

        Assert.Multiple(() =>
        {
            Assert.That(body.IndexOf("_Reads.Renew();", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(body.IndexOf("await ", StringComparison.Ordinal)));
            Assert.That(body, Does.Contain("if (ct.IsCancellationRequested || _Writer != writer || !ReferenceEquals(_Snapshot, snapshot) || fileVolId != _FileVolId)"));
            Assert.That(source, Does.Contain("OnClose=\"_Reads.Cancel\""));
        });
    }

    [Test]
    public void RestoreAsync_WhenTheOptionsAreOfAnotherSnapshot_ShouldRestoreNothing()
    {
        var body = Body(Source("Pbs/PbsRestoreDialog.razor"), "RestoreAsync");

        Assert.That(body.IndexOf("PbsRestoreRules.Matches(options, snapshot, _FileVolId)", StringComparison.Ordinal),
            Is.GreaterThan(0).And.LessThan(body.IndexOf("RunInFormAsync", StringComparison.Ordinal)));
    }

    [TestCase("Vms/GuestBackupFilesDialog.razor", "OpenFolderAsync", "await LoadAsync(path, backup.VolId);", "if (load != _Load)")]
    [TestCase("Vms/GuestBackupFilesDialog.razor", "LoadAsync", "GetBackupFilesAsync", "if (_Backup?.VolId != volId)")]
    [TestCase("Vms/GuestBackupFilesDialog.razor", "LoadTreeAsync", "GetBackupFilesAsync", "if (_Backup?.VolId != volId)")]
    [TestCase("Rights/RightsPage.razor.cs", "LoadAccessAsync", "GetAccessAsync", "if (_Selected != (type, id))")]
    [TestCase("Tools/CpuBulkDialog.razor", "LoadContextAsync", "GetCpuBulkContextAsync", "if (dc != _DcId)")]
    [TestCase("Tools/FirewallProfileApplyDialog.razor", "PreviewAsync", "PreviewFirewallProfilesAsync", "if (Fingerprint(request) != Fingerprint(Request()))")]
    [TestCase("Tools/ActionPlannerPage.razor", "LoadAsync", "GetActionSchedulesAsync", "if (!_ListReads.IsCurrent(request))")]
    [TestCase("Tools/ActionPlannerPage.razor", "LoadAgendaAsync", "GetActionAgendaAsync", "if (!_AgendaReads.IsCurrent(request))")]
    [TestCase("Reports/ServicesReport.razor.cs", "LoadAsync", "await software", "if (!_Loads.IsCurrent(request) || _Disposed)")]
    [TestCase("Reports/InstalledReport.razor", "LoadAsync", "SearchInstalledAsync", "if (!_Searches.IsCurrent(request))")]
    [TestCase("Reports/ReportClientFilter.razor", "OnParametersSetAsync", "GetClientAsync", "if (_LoadedCode != wanted)")]
    [TestCase("Isos/IsoPage.razor", "LoadAsync", "GetIsosAsync", "if (dc != Dc)")]
    [TestCase("Pbs/PbsSyncPairDialog.razor", "LoadOtherAsync", "GetPbsOverviewAsync", "if (other != _OtherId)")]
    public void Read_WhenItWasReplacedByANewerOne_ShouldPaintNothing(string file, string method, string read, string guard)
    {
        var body = Body(Source(file), method);
        var at = body.IndexOf(read, StringComparison.Ordinal);

        Assert.That(at, Is.GreaterThan(0), $"{read} introuvable dans {method}");
        Assert.That(body.IndexOf(guard, at, StringComparison.Ordinal), Is.GreaterThan(at), $"{method} : « {guard} » après {read}");
    }

    [Test]
    public void ApplyAsync_WhenTheRequestChangedSinceThePreview_ShouldSendNothing()
    {
        var body = Body(Source("Tools/FirewallProfileApplyDialog.razor"), "ApplyAsync");

        Assert.That(body.IndexOf("if (Fingerprint(request) != _Previewed)", StringComparison.Ordinal),
            Is.GreaterThan(0).And.LessThan(body.IndexOf("RunValueInFormAsync", StringComparison.Ordinal)));
    }

    [Test]
    public void OnParametersSetAsync_WhenTheToolChanges_ShouldDropThePreviewInFlight()
    {
        var code = Source("Tools/ToolsPage.razor.cs");
        var preview = Body(code, "LoadPreviewAsync");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Match(@"_LoadedKey = key;\n\s+//[^\n]*\n\s+_PreviewRequest\+\+;\n\s+_Loading = false;"));
            Assert.That(preview[preview.IndexOf("var tool = _Tool;", StringComparison.Ordinal)..], Does.Not.Contain("_Tool."),
                "après la première lecture, l'outil lu au départ (jamais _Tool, devenu null en quittant l'outil)");
        });
    }

    [Test]
    public void CpuLimit_WhenRendered_ShouldUseTheInvariantDecimalPoint()
    {
        Assert.That(Source("Tools/CpuBulkDialog.razor"), Does.Contain("value=\"@(_Limit?.ToString(CultureInfo.InvariantCulture))\""),
            "1,5 en français est refusé par un champ nombre : le champ se vidait");
    }

    [TestCase("DeleteAsync")]
    [TestCase("RestoreAsync")]
    public void ProfileGesture_WhenRefused_ShouldKeepTheErrorAfterTheReload(string method)
    {
        var body = Body(Source("Tools/FirewallProfilesPage.razor"), method);

        Assert.That(body, Does.Match(@"await LoadAsync\(\);\n(\s+//[^\n]*\n)?\s+if \(!response\.Success\)\n\s+_Error = response\.Error;"));
    }

    [Test]
    public void Settings_WhenARowIsSavedOrTheSearchLeft_ShouldStayTranslatedAndUnfiltered()
    {
        var code = Source("Settings/SettingsPage.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Contain("_Settings[index] = Entities.Localization.SettingText.Translate(updated);"));
            Assert.That(Regex.Match(code, @"private void LeaveSearch\(\).*?\n    }", RegexOptions.Singleline).Value, Does.Contain("_OnlyIgnored = false;"));
        });
    }

    [Test]
    public void Rights_WhenADeleteIsRefused_ShouldKeepTheSelection()
    {
        var code = Source("Rights/RightsPage.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(code, @"if \(response\.Success\)\n\s+_Selected = null;"), Is.EqualTo(2));
            Assert.That(Source("Rights/RightsPage.razor"), Does.Not.Contain("@AccessCard(\"ses membres\")"), "« ses membres » traduit");
        });
    }

    [TestCase("Vms/GuestFileSystems.razor", "OnParametersSetAsync", "GetGuestFileSystemsAsync", "if (_ReadFor != key)")]
    [TestCase("Vms/GuestRestoreDialog.razor", "ToggleContentAsync", "GetBackupContentAsync", "if (!ReferenceEquals(_Backup, backup))")]
    [TestCase("Tasks/TaskList.razor", "LoadClientVmsAsync", "GetClientAsync", "if (client != _Client)")]
    [TestCase("Labo/LaboEnvironment.razor", "LoadAsync", "GetAccueilLaboAsync", "_Error ??= accueil.Error;")]
    [TestCase("Tools/ActionPlannerFormPage.razor.cs", "LoadDatacenterAsync", "GetDiskTargetStoragesAsync", "if (_Form?.DatacenterId != id)")]
    public void Read_WhenTheObjectChangedOrTheReadFailed_ShouldNotBeLost(string file, string method, string read, string guard) =>
        Read_WhenItWasReplacedByANewerOne_ShouldPaintNothing(file, method, read, guard);

    [Test]
    public void LaboSettings_WhenTheDatacenterChangesDuringTheStoragesRead_ShouldIgnoreTheOldAnswerEntirely()
    {
        var body = Body(Source("Labo/LaboSettingsPage.razor"), "LoadDatacenterAsync");
        var read = body.IndexOf("await _Api.GetLaboStoragesAsync(datacenterId)", StringComparison.Ordinal);
        var finish = body.IndexOf("finally", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(body.LastIndexOf("_Storages = [];", read, StringComparison.Ordinal), Is.GreaterThan(body.IndexOf("_StoragesLoading = false;\n            return;", StringComparison.Ordinal)),
                "la liste de l'ancien datacenter vidée avant la lecture du nouveau");
            Assert.That(finish, Is.GreaterThan(read));
            Assert.That(body[finish..], Does.Contain("if (datacenterId == _Settings?.DatacenterId)"), "réponse périmée : le chargement du nouveau reste affiché");
        });
    }

    [Test]
    public void LoadDatacenterAsync_WhenADatacenterIsChosen_ShouldStartItsReadsTogether()
    {
        var body = Body(Source("Tools/ActionPlannerFormPage.razor.cs"), "LoadDatacenterAsync");

        Assert.That(body.IndexOf("var gapsTask = _Api.GetGuestAgentGapsAsync(id);", StringComparison.Ordinal),
            Is.GreaterThan(0).And.LessThan(body.IndexOf("await dashboardTask", StringComparison.Ordinal)), "huit lectures parties avant la première attente");
    }

    [Test]
    public void OnTaskUpdated_WhenSeveralPbsTasksEnd_ShouldReloadOnce()
    {
        var source = Source("Pbs/PbsDetail.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("var token = _Debounce.Renew();").And.Contain("_PublicSettings.DebounceAsync(token)"));
            Assert.That(source, Does.Contain("_Debounce.Dispose();"));
        });
    }

    [TestCase("Vms/CloudInitDialog.razor", "OnClose=\"ForgetSecrets\"", "        (_Dump, _Password, _UserData, _Pasted) = (null, null, null, \"\");\n    }")]
    [TestCase("Isos/ReadyTemplateDialog.razor", "OnClose=\"ForgetSecrets\"", "")]
    [TestCase("Isos/ReadyTemplateDialog.razor.cs", "private void ForgetSecrets() => (_Password, _Key) = (\"\", \"\");", "")]
    [TestCase("Infrastructure/DatacenterFormDialog.razor.cs", "ForgetSecrets();\n        await _Js.InvokeVoidAsync(\"dialogHelper.close\", _DialogRef);", "")]
    [TestCase("Pbs/PbsRemoteDialog.razor", "OnClose=\"() => (_Open, _Password) = (false, string.Empty)\"", "")]
    public void Close_WhenASecretWasTyped_ShouldForgetIt(string file, string close, string forget)
    {
        var source = Source(file);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain(close));
            Assert.That(source, Does.Contain(forget));
        });
    }

    [Test]
    public void SmallFixes_WhenRead_ShouldStayInPlace()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Source("Integrations/NotificationJournal.razor"), Does.Contain("JobRules.SafeOrigin(item.Link) is not null"), "« //hôte » n'est pas un lien interne");
            Assert.That(Source("Isos/ReadyTemplateDialog.razor.cs"), Does.Contain("clipboardHelper.copy").And.Not.Contain("navigator.clipboard.writeText"));
            Assert.That(Source("Vms/GuestStaleLockDialog.razor"), Does.Contain("if (ReferenceEquals(Lock, _LastLock))"), "« Vérifier » garde le verrou relu");
            Assert.That(Source("Vms/GuestStaleLockDialog.razor"), Does.Contain("(_Error, _ActionError) = (null, null);"));
            Assert.That(Source("Vms/GuestStartupDialog.razor"), Does.Contain("(_Data, _Busy, _ActionError) = (null, false, null);"));
            Assert.That(Source("Vms/GuestRestoreLauncher.razor"), Does.Not.Contain("int.Parse(file.BackupId"), "n° trop long : jamais une erreur de la page");
            Assert.That(Source("Vms/GuestMigrationDialog.razor"), Does.Not.Contain("DisabledReason=\"trop petit\""));
            Assert.That(Source("Vms/GuestCloneDialog.razor"), Does.Not.Contain(": \"local\")"));
            Assert.That(Source("Vms/GuestBackupFilesDialog.razor"), Does.Not.Contain("AriaLabel=\"Date de la sauvegarde\""));
            Assert.That(Regex.Match(Source("Vms/VmInventory.razor.cs"), @"private HaLevel\? HaLevelOf\(GuestSummary g\) =>[^;]*;", RegexOptions.Singleline).Value,
                Does.Not.Contain("HaOf("), "niveau HA sans construire de ressource à chaque passe");
        });
    }

    [Test]
    public void CephRestart_WhenTheDatacenterChangesOrALinkOpensIt_ShouldDropTheOldPlanAndOpenTheWindow()
    {
        var catalog = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Services", "ToolCatalog.cs"));
        var windows = Regex.Matches(catalog, @"new\(ToolIds\.(\w+),(?:(?!new\(ToolIds\.).)*?Window: true", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
        var opened = Body(Source("Tools/ToolsPage.razor.cs"), "OnAfterRenderAsync");

        Assert.Multiple(() =>
        {
            Assert.That(windows, Does.Contain("CephRestart"));
            Assert.That(windows.Where(id => !opened.Contains($"ToolIds.{id}", StringComparison.Ordinal)), Is.Empty,
                "lien /tools?tool=… (palette) : sans branche, la page se rend sans fin et la fenêtre ne s'ouvre pas");
            Assert.That(Body(Source("Ceph/CephAlignDialog.razor"), "ChooseDatacenterAsync"), Does.Contain("_Read++"), "plan du nœud d'avant écarté");
        });
    }

    internal static string Source(string file) =>
        File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", file)).ReplaceLineEndings("\n");

    internal static string Body(string source, string method) =>
        Regex.Match(source, $@"(private|public|protected override) (async )?Task(<[^\n]*?>)? {method}\([^\n]*\)\n    {{\n.*?\n    }}\n", RegexOptions.Singleline).Value;
}
