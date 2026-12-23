namespace Wilco.Api.Tests.Services;

/// <summary>Docker per datacenter: markup of the Docker page and of a stack's page, checked in the sources.</summary>
[TestFixture]
public sealed class DockerDatacenterMarkupTests
{
    private static string Page => Source("Wilco.Web", "Pages", "Docker", "DockerPage.razor");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CopyStack_ShouldBeOneWindowInThreeStepsWithTheTargetAndTheJob", CopyStack_ShouldBeOneWindowInThreeStepsWithTheTargetAndTheJob),
            ("StackEditor_ShouldOfferCancelSaveAndSaveAndApplyInOneWindow", StackEditor_ShouldOfferCancelSaveAndSaveAndApplyInOneWindow),
            ("StackSheet_ShouldFollowTheVmSheetModelAndHostPageShouldGoBackToDocker", StackSheet_ShouldFollowTheVmSheetModelAndHostPageShouldGoBackToDocker),
            ("Tabs_WhenADatacenterHasNoDocker_ShouldStillShowItsTab", Tabs_WhenADatacenterHasNoDocker_ShouldStillShowItsTab),
            ("FailedHost_WhenShownByHost_ShouldSayItOnItsLineWithRereadAndConnection", FailedHost_WhenShownByHost_ShouldSayItOnItsLineWithRereadAndConnection),
            ("ReadOnly_WhenNoActingFunction_ShouldHideCheckboxesActionsAndConnect", ReadOnly_WhenNoActingFunction_ShouldHideCheckboxesActionsAndConnect),
            ("ConnectDialog_WhenTheAddressIsFixed_ShouldProbeTheAgentAgain", ConnectDialog_WhenTheAddressIsFixed_ShouldProbeTheAgentAgain),
            ("ConnectDialog_WhenAFieldIsInvalid_ShouldSayWhyConnectIsGrey", ConnectDialog_WhenAFieldIsInvalid_ShouldSayWhyConnectIsGrey));

        void CopyStack_ShouldBeOneWindowInThreeStepsWithTheTargetAndTheJob() =>
            Assert.Multiple(() =>
            {
                var copy = Source("Wilco.Web", "Pages", "Docker", "DockerCopyDialog.razor");
                Assert.That(Source("Wilco.Web", "Pages", "Docker", "DockerRowMenu.razor"), Does.Contain("<i class=\"bi bi-copy\" aria-hidden=\"true\"></i>@T(\"Copier vers un autre hôte\")"));
                Assert.That(Page, Does.Contain("OnCopy=\"() => _Copy!.ShowAsync(first.Host, stack.Name)\""));
                Assert.That(copy, Does.Contain("[_Step > 0 && _Target is { } t ? t.VmName : T(\"Destination\"), T(\"Variables et volumes\"), T(\"Copier\")]"));
                Assert.That(copy, Does.Contain("disabled=\"@(origin || denied)\""), "l'origine, et l'hôte que la personne ne peut pas configurer, grisés");
                Assert.That(copy, Does.Contain("@T(\"Secret : copié tel quel, jamais affiché\")"));
                Assert.That(copy, Does.Contain("<OperationTargetCard"));
                Assert.That(copy, Does.Contain("_Runner.RunClientInFormAsync(() => _Api.CopyDockerStackAsync"));
                Assert.That(copy, Does.Contain("<JobStepLines Job=\"job\""));
                Assert.That(copy, Does.Contain("@T(\"La pile d'origine n'est pas touchée.\")"));
            });

        // Rule: a stack page modeled on the VM page; a host's page keeps the inventory model, with "‹ Docker".
        void StackSheet_ShouldFollowTheVmSheetModelAndHostPageShouldGoBackToDocker() =>
            Assert.Multiple(() =>
            {
                var stack = Source("Wilco.Web", "Pages", "Docker", "DockerStackPage.razor");
                var host = Source("Wilco.Web", "Pages", "Docker", "DockerHostPage.razor");
                Assert.That(stack, Does.Contain("class=\"sheet-back\" @onclick=\"GoBack\" title=\"@T(\"Retour à Docker\")\""), "retour");
                Assert.That(stack, Does.Contain("_Return.RequestRestore();").And.Contain("_Navigation.NavigateTo(\"/docker\");"), "filtres de Docker repris");
                Assert.That(stack, Does.Contain("<aside class=\"dks-side\"").And.Contain("DockerStackSheetRules.Side(").And.Contain("aria-current=\"@(item.Current ? \"page\" : null)\""), "côte à côte");
                Assert.That(stack, Does.Contain("<div class=\"sheet-actions\" data-row-fit=\"actions\">").And.Contain("<PageMoreMenu Commands=\"CliCommands(stack)\""), "en-tête sur une ligne, CLI dans « ⋯ »");
                Assert.That(stack, Does.Contain("class=\"pw pw-row dks-cmds\"").And.Contain("<div class=\"pw-group\" role=\"group\""), "deux groupes de gros boutons");
                Assert.That(stack, Does.Contain("<DetailTabs AriaLabel=\"@T(\"Onglets de la pile\")\"").And.Not.Contain("dk-view dks-tabs"), "onglets de fiche");
                Assert.That(stack, Does.Contain("class=\"sparkline-grid dks-activity-grid\"").And.Contain("@T(\"Tout voir\")"), "Résumé : activité, conteneurs en bref");
                Assert.That(host, Does.Contain("class=\"sheet-back\" data-rf-keep @onclick=\"GoBack\"").And.Contain("_Return.RequestRestore();"), "hôte : retour");
                Assert.That(host, Does.Not.Contain("<DetailTabs"), "hôte : modèle de l'inventaire");
            });

        void StackEditor_ShouldOfferCancelSaveAndSaveAndApplyInOneWindow() =>
            Assert.Multiple(() =>
            {
                var stack = Source("Wilco.Web", "Pages", "Docker", "DockerStackPage.razor");
                Assert.That(stack, Does.Contain("<i class=\"bi bi-x-lg\" aria-hidden=\"true\"></i> @T(\"Annuler\")"));
                Assert.That(stack, Does.Contain("@T(\"Enregistrer\")"));
                Assert.That(stack, Does.Contain("<span class=\"dkc-long\">@T(\"Enregistrer et appliquer\")</span><span class=\"dkc-short\">@T(\"Appliquer\")</span>"));
                Assert.That(stack, Does.Contain("_Runner.RunClientInFormAsync(\n            () => _Api.ApplyDockerFilesAsync").Or.Contain("_Runner.RunClientInFormAsync(\r\n            () => _Api.ApplyDockerFilesAsync"));
                Assert.That(stack, Does.Contain("<JobStepLines Job=\"applyJob\""));
            });

        void Tabs_WhenADatacenterHasNoDocker_ShouldStillShowItsTab() =>
            Assert.Multiple(() =>
            {
                Assert.That(Page, Does.Contain("DockerDatacenterRules.Tabs(_Overview?.Datacenters ?? [], _Overview?.Hosts ?? [])"));
                Assert.That(Page, Does.Contain("T(\"Aucun Docker dans {0}\", emptyName)"));
                Assert.That(Page, Does.Contain("&new=1&docker=1"));
                Assert.That(Source("Wilco.Web", "Pages", "Vms", "VmInventory.razor"), Does.Contain("await _NewVmDialog.ShowAsync(InitialNode, docker, template);"));
            });

        void FailedHost_WhenShownByHost_ShouldSayItOnItsLineWithRereadAndConnection() =>
            Assert.Multiple(() =>
            {
                Assert.That(Page, Does.Contain("@T(\"lecture impossible\")"));
                Assert.That(Page, Does.Contain("<i class=\"bi bi-arrow-clockwise\" aria-hidden=\"true\"></i> @T(\"Relire\")"));
                Assert.That(Page, Does.Contain("<i class=\"bi bi-plug\" aria-hidden=\"true\"></i> @T(\"Connexion\")"));
                Assert.That(Page, Does.Contain("DockerPageRules.RowCss(IsStale(row)"));
            });

        void ReadOnly_WhenNoActingFunction_ShouldHideCheckboxesActionsAndConnect() =>
            Assert.Multiple(() =>
            {
                Assert.That(Page, Does.Contain("private bool CanAct => CanPower || CanConfigure;"));
                Assert.That(Page, Does.Contain("private bool CanActOn(DockerHostDto host) => CanPowerOn(host) || CanConfigureOn(host);").And.Contain("@if (CanActOn(row.Host) && !IsStale(row))"));
                Assert.That(Page, Does.Contain("@T(\"à connecter par un administrateur\")"));
            });

        // The agent read (address included) was only done at opening; once the address was corrected, installation through the agent stayed hidden.
        void ConnectDialog_WhenTheAddressIsFixed_ShouldProbeTheAgentAgain() =>
            Assert.Multiple(() =>
            {
                var dialog = Source("Wilco.Web", "Pages", "Docker", "DockerConnectDialog.razor");
                Assert.That(dialog, Does.Contain("@bind=\"_Address\" @bind:event=\"oninput\" @onblur=\"ProbeAgainAsync\""));
                Assert.That(dialog, Does.Contain("if (address == _ProbedFor)"), "relue seulement si l'adresse a changé");
                Assert.That(dialog, Does.Contain("_ProbedFor != address"), "réponse d'une ancienne adresse ignorée");
            });

        // "Connect" greyed out without saying anything (the reason only appeared after a click, impossible on a greyed-out button).
        void ConnectDialog_WhenAFieldIsInvalid_ShouldSayWhyConnectIsGrey() =>
            Assert.Multiple(() =>
            {
                var dialog = Source("Wilco.Web", "Pages", "Docker", "DockerConnectDialog.razor");
                Assert.That(dialog, Does.Contain("@if (Invalid is { } invalid && _Address.Trim().Length > 0)"), "adresse vide : pas d'erreur avant la saisie");
                Assert.That(dialog, Does.Contain("@if (missing.AgentMissing)"), "conseil d'installer l'agent : agent absent ou muet seulement");
                Assert.That(dialog, Does.Not.Contain("_Touched"));
                Assert.That(dialog, Does.Contain("else if (!AgentReady || Invalid is null)"), "compte invalide : pas de « Pose par l'agent impossible. » en plus");
            });
    }

    private static string Source(params string[] parts)
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                // A page whose code is in ".razor.cs" is read with it (markup then code).
                var file = Path.Combine([dir.FullName, .. parts]);
                return ReadSource(file);
            }
        }

        throw new FileNotFoundException(string.Join('/', parts));
    }
}
