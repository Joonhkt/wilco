using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Small visible defects fixed in the page code (no bUnit here: the guard reads the
///     source). Each case names the previous defect.
/// </summary>
[TestFixture]
public sealed partial class PagesSmallDefectsGuardTests
{
    [Test]
    public void SetPriority_WhenThePriorityIsUnreadable_ShouldNotBecomeZero()
    {
        var source = Page("Datacenters/HaRuleDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("out var priority) ? priority : 0"), "une priorité illisible devenait 0, une priorité valide");
            Assert.That(source, Does.Contain("_TypedPriorities[node] = text;"));
            Assert.That(source, Does.Contain("TypedPriorityError ?? ProxmoxValidator.HaRule("), "le bouton reste grisé");
        });
    }

    [Test]
    public void ShowAsync_WhenAllInterfaceNamesAreTaken_ShouldNotThrow()
    {
        var source = Page("Datacenters/NodeIfaceDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain(".First(n => !taken.Contains(n))"), "100 noms pris : InvalidOperationException, la fenêtre ne s'ouvrait pas");
            Assert.That(source, Does.Contain("int.TryParse(edit.Name.Split('.').LastOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)"));
        });
    }

    [Test]
    public void ImportAsync_WhenASemaphoreItemHasNoEnvironment_ShouldNotThrow()
    {
        var source = Page("Clients/ClientsRegistry.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("_Chosen.Select(k => int.Parse("), "clé « code » d'une ligne sans n° : FormatException à l'import");
            Assert.That(source, Does.Contain("(!_FromSemaphore || item.SemaphoreEnvironmentId is not null)"), "une ligne sans n° ne se coche pas");
        });
    }

    [Test]
    public void ShowAsync_WhenAClientIsListedByTwoPartners_ShouldNotThrow() =>
        Assert.That(Page("Clients/PartnerAttachDialog.razor"), Does.Contain(".GroupBy(x => x.c)"), "ToDictionary sur un client en double : la fenêtre ne s'ouvrait pas");

    [TestCase("Help/HelpPage.razor", "\"Guides\"", "T(\"Guides\")")]
    [TestCase("Datacenters/NodeNetworkMap.razor", "$\"ports {", "T(\"ports {0}\"")]
    [TestCase("Datacenters/NodeNetworkMap.razor", "DefaultIfEmpty(\"rien\")", "DefaultIfEmpty(T(\"rien\"))")]
    public void Label_WhenShownInEnglish_ShouldBeTranslated(string page, string raw, string translated)
    {
        var source = Page(page).Replace(translated, "", StringComparison.Ordinal);

        Assert.That(source, Does.Not.Contain(raw), "libellé resté en français dans l'interface anglaise");
    }

    [Test]
    public void LoadAsync_WhenAnotherPartnerIsShown_ShouldNotKeepThePreviousOne()
    {
        var source = Page("Clients/PartnerDetail.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("if (_ShownCode != Code)\n            (_Detail, _Error) = (null, null);"), "partenaire A gardé sous l'adresse de B");
            Assert.That(source, Does.Match(@"var response = await _Api\.GetPartnerAsync\(code\);\r?\n\s+if \(code != Code\)\r?\n\s+return;"));
        });
    }

    [Test]
    public void OnParametersSetAsync_WhenAnotherNodeIsShown_ShouldNotKeepThePreviousDisks()
    {
        var source = Page("Datacenters/NodePlan.razor");

        Assert.That(source, Does.Contain("if (_DisksNode != disksNode)\n            _Disks = null;").And.Contain("if (_DisksNode != disksNode)\n            return;"),
            "disques du nœud d'avant gardés (lecture ratée ou arrivée après le changement)");
    }

    [Test]
    public void StartAsync_WhenTheWindowClosedDuringTheOpening_ShouldAbandonTheSession() =>
        Assert.That(Regex.Count(Page("Docker/DockerTerminalView.razor"), @"if \(epoch != _Epoch\)\r?\n\s+return await AbandonAsync\(host, session\.SessionId\);"),
            Is.EqualTo(2), "session Docker obtenue puis laissée jusqu'à son expiration");

    [Test]
    public void StartAsync_WhenATerminalIsAsked_ShouldArmInTheViewThenOpen()
    {
        var source = Page("Docker/DockerTerminalView.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("<OperationTargetCard").And.Contain("PasskeyPlan.ForAudit(AuditActions.DockerTerminal)"), "armement dans la vue, comme les autres actions");
            Assert.That(source, Does.Contain("phase is ArmingPhase.None or ArmingPhase.Armed"), "armé ou en test : la session s'ouvre seule");
        });
    }

    [Test]
    public void ImportWilcoAsync_WhenTheAuditIsRefused_ShouldSaySo() =>
        Assert.That(Page("Certificats/CertificateImportDialog.razor"), Does.Contain("if (!audited.Success)"), "remplacement non audité sans rien dire");

    [TestCase("Docker/DockerTerminalView.razor", 5)]
    [TestCase("Datacenters/NodeShellDialog.razor", 4)]
    [TestCase("Docker/DockerRowMenu.razor", 1)]
    [TestCase("Docker/DockerPage.razor.cs", 2)]
    [TestCase("Health/HealthPage.razor.cs", 3)]
    [TestCase("Help/HelpPage.razor", 2)]
    [TestCase("Docker/DockerStackPage.razor.cs", 1)]
    public void JsCall_WhenTheCircuitIsGone_ShouldBeCaught(string page, int atLeast) =>
        Assert.That(Regex.Count(Page(page), @"catch \(JSDisconnectedException\)"), Is.GreaterThanOrEqualTo(atLeast),
            "appel JS d'un circuit fermé : JSDisconnectedException au journal du circuit");

    [Test]
    public void LoadAsync_WhenTheDatacenterSheetRefreshes_ShouldReadOnlyItsScriptHosts() =>
        Assert.That(Page("Datacenters/DatacenterDetail.razor"), Does.Contain("_Api.GetSshScriptHostsAsync(id)"),
            "les hôtes à script SSH de tous les datacenters relus à chaque rafraîchissement pour n'en garder qu'un");

    [Test]
    public void OnParametersSetAsync_WhenTheSummaryShowsAnotherDatacenter_ShouldForgetTheNodeDetails()
    {
        var source = Page("Datacenters/DatacenterOverview.razor");

        Assert.That(source, Does.Contain("if (_DetailsFor != id)\n            _Details.Clear();").And.Contain("_Details.Remove(gone);"),
            "nœuds pve1… d'un autre datacenter ou passés hors ligne gardés dans les caractéristiques");
    }

    [Test]
    public void CanPower_WhenTheRightsAreNotReadYet_ShouldShowNoButton() =>
        Assert.That(Page("Datacenters/NodeGuestsTab.razor"), Does.Not.Contain("_Access.Current is not { } access ||"),
            "boutons d'alimentation montrés à tous tant que les droits n'étaient pas lus");

    [Test]
    public void SilenceTime_WhenTheEndIsBeyondTomorrow_ShouldGiveTheDate() =>
        Assert.That(Page("Datacenters/DatacenterHeader.razor"), Does.Contain("local.Date == DateTime.Today.AddDays(1)"), "toute fin qui n'est pas aujourd'hui était « demain »");

    [TestCase("Health/HealthPbsMuteDialog.razor", "_Reads.Cancel();\n        _Password = \"\";")]
    [TestCase("Datacenters/NodeHardwareStep.razor", "CancelEdit() => (_Editing, _Error, _Password) = (false, null, \"\")")]
    [TestCase("Clients/ClientOperationDialog.razor", "private void OnClosed() => _Values = [];")]
    public void Close_WhenASecretWasTyped_ShouldForgetIt(string page, string forget) =>
        Assert.That(Page(page), Does.Contain(forget), "mot de passe ou paramètre secret gardé dans la fenêtre fermée");

    [TestCase("Ceph/CephConsistencyBlock.razor")]
    [TestCase("Ceph/CephFailuresPanel.razor")]
    [TestCase("Datacenters/NodePlanLoad.razor")]
    [TestCase("Datacenters/FleecingPicker.razor")]
    [TestCase("Health/NetworkAlignDialog.razor")]
    public void Read_WhenANewerReadStarted_ShouldNotLandLast(string page) =>
        Assert.That(Page(page), Does.Match(@"\.IsCurrent\("), "la réponse la plus ancienne pouvait arriver en dernier");

    [TestCase("Datacenters/DatacenterFirewall.razor", "if (id != DatacenterId)", 2)]
    [TestCase("Docker/DockerHostPage.razor", "if (shown != (DatacenterId, VmId))", 2)]
    [TestCase("Docker/DockerStackPage.razor.cs", "if (page != (DatacenterId, VmId, Stack))", 4)]
    [TestCase("Clients/ClientsRegistry.razor", "datacenter != _ImportDatacenter", 1)]
    public void Load_WhenAnotherObjectIsShownDuringTheRead_ShouldDropTheAnswer(string page, string guard, int count) =>
        Assert.That(Regex.Count(Page(page), Regex.Escape(guard)), Is.GreaterThanOrEqualTo(count), "réponse de l'objet d'avant posée sur le nouveau");

    [Test]
    public void NetworkAlign_WhenANodeIsUnticked_ShouldDropItsArrivalStorage() =>
        Assert.That(Page("Health/NetworkAlignDialog.razor"), Does.Contain("_PinStorages.Remove(gone);"), "stockage d'un nœud décoché encore envoyé");

    [Test]
    public void ChooseAsync_WhenTwoChoicesOverlap_ShouldKeepTheSpinnerUntilTheLast() =>
        Assert.That(Page("Health/HealthMigrationDialog.razor"), Does.Contain("if (choice == _Choosing)\n            _Loading = false;"));

    [Test]
    public void RunJobAsync_WhenTheWizardClosedDuringTheWait_ShouldNotCallBack() =>
        Assert.That(Page("Datacenters/NodeClusterStep.razor"), Does.Contain("if (_Stop.Token.IsCancellationRequested)\n            return false;\n        await ReadAsync();"));

    [Test]
    public void DiagnoseRowsAsync_WhenTheReportIsReplaced_ShouldStopAsking() =>
        Assert.That(Page("Health/HealthPage.razor.cs"), Does.Contain("if (_Disposed || !ReferenceEquals(_Report, report))\n                return;\n            var read = await _Api.GetHealthFixRowsAsync("));

    [Test]
    public void Scope_WhenTheApiSendsAnUnknownScope_ShouldNotSayAll() =>
        Assert.That(Page("Datacenters/DatacenterIdentities.razor"), Does.Not.Contain("_ => T(\"Tout\") };"), "une portée plus étroite inconnue était dite « Tout »");

    [TestCase("Help/HelpPage.razor")]
    [TestCase("Links/WebLinksPage.razor")]
    public void SearchBox_WhenTextIsPasted_ShouldHaveAMaxLength(string page) =>
        Assert.That(Page(page), Does.Contain("maxlength=\"@TextRules.MaxSearchLength\""),
            "champ de recherche sans limite : 40 000 signes collés dépassent le message du circuit Blazor, qui se ferme");

    [Test]
    public void Help_WhenTheAddressNamesNoPage_ShouldShowTheCommonNotFoundScreen()
    {
        var help = Page("Help/HelpPage.razor");
        var breadcrumb = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Shared", "Components", "Layout", "Breadcrumb.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(help, Does.Contain("_Target.IsMissing(_Page is not null)").And.Contain("<NotFoundScreen/>"), "adresse inconnue : sommaire sans écran « introuvable »");
            Assert.That(breadcrumb, Does.Not.Contain("?? segments[1]"), "fil d'Ariane : le nom saisi dans l'adresse, en majuscules, quand la page n'existe pas");
        });
    }

    private static string Page(string file) =>
        File.ReadAllText(Path.Combine([DemoCompose.Root, "Wilco.Web", "Pages", .. file.Split('/')])).Replace("\r\n", "\n", StringComparison.Ordinal);
}
