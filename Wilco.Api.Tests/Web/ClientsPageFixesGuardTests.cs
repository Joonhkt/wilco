using System.Text.RegularExpressions;
using Npgsql;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Guards of the Clients space: crossed readings, address and status dot, counts, texts per language, and API actions that a race or a
///     stop cannot be replayed in a test (the source must carry the countermeasure). Each guard reads the source of the component or service.
/// </summary>
[TestFixture]
public sealed class ClientsPageFixesGuardTests
{
    private static string Web(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", file));

    private static string Api(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", file));

    private static string Body(string source, string signature)
    {
        var at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThan(-1), signature + " introuvable");
        var next = Regex.Match(source[(at + signature.Length)..], @"\r?\n    (private|protected|public|internal)[^\r\n]*\(");
        return next.Success ? source.Substring(at, signature.Length + next.Index) : source[at..];
    }

    // ------------------------------------------------------------------------------------------- Crossed readings

    [Test]
    public void ReplanAsync_WhenTwoPlansAreAskedInARow_ShouldShowTheLastOne()
    {
        var replan = Body(Web("ClientCompose.razor"), "private async Task ReplanAsync()");

        Assert.Multiple(() =>
        {
            Assert.That(replan, Does.Contain("_Replans.Next()"));
            Assert.That(replan.IndexOf("_Replans.Next()", StringComparison.Ordinal), Is.LessThan(replan.IndexOf("PlanClientNetworkAsync", StringComparison.Ordinal)));
            Assert.That(replan, Does.Match(@"PlanClientNetworkAsync\(request\);\r?\n\s+if \(!_Replans\.IsCurrent\(read\)\)\r?\n\s+return;"));
        });
    }

    [Test]
    public void PlanAsync_WhenTheEntryChangesWhileReading_ShouldDropTheOldPlan()
    {
        var source = Web("ClientDeploy.razor");

        Assert.Multiple(() =>
        {
            Assert.That(Body(source, "private async Task PlanAsync()"), Does.Match(@"PlanClientDeployAsync\(Request\(\)\);\r?\n\s+// [^\r\n]*\r?\n\s+if \(!_Plans\.IsCurrent\(read\)\)"));
            Assert.That(Body(source, "private void ResetPlan()"), Does.Contain("_Plans.Next();"), "une saisie change : la lecture en cours est périmée");
        });
    }

    [Test]
    public void ClientDeploy_WhenARecoveryPanelRunsAgain_ShouldReloadTheFailedList()
    {
        var panels = Regex.Matches(Web("ClientDeploy.razor"), "<ClientDeployRecoveryPanel [^>]*/>");

        Assert.That(panels, Has.Count.EqualTo(2));
        Assert.That(panels.Select(m => m.Value), Has.All.Contain(@"OnChanged=""LoadAsync"""));
    }

    [Test]
    public void ClientDetail_WhenAnotherClientIsShownDuringARead_ShouldIgnoreTheOldAnswer()
    {
        var source = Web("ClientDetail.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(Body(source, "private async Task LoadChecksAsync()"), Does.Match(@"GetClientChecksAsync\(code\);\r?\n\s+// [^\r\n]*\r?\n\s+if \(code != Code\)\r?\n\s+return;"));
            Assert.That(Body(source, "private void StartChecksPolling()"), Does.Match(@"GetClientChecksAsync\(code, polling\);\r?\n\s+if \(code != Code\)\r?\n\s+break;"));
            Assert.That(Body(source, "private async Task RefreshLockAsync()"), Does.Match(@"GetClientLockAsync\(code\);\r?\n\s+// [^\r\n]*\r?\n\s+if \(code != Code\)\r?\n\s+return;"));
        });
    }

    [Test]
    public void LoadAsync_WhenTheLockDisappearedWhileARelaunchIsPending_ShouldAnnounceItsResult()
    {
        var load = Body(Web("ClientDetail.razor.cs"), "private async Task LoadAsync()");

        Assert.That(load, Does.Match(@"hadLock && _Detail is \{ Lock: null \} && _Relaunch is \{ \} finished[\s\S]*FollowRelaunchAsync\(finished\.Action, finished\.Run\)"));
    }

    [Test]
    public void ClientSummaryTab_WhenAnotherDetailArrivesDuringTheHistoryRead_ShouldKeepTheNewerOne()
    {
        var source = Web("ClientSummaryTab.razor");

        Assert.That(source, Does.Match(@"GetClientHistoryAsync\(shown\.Client\.Code\);\r?\n\s+// [^\r\n]*\r?\n\s+if \(!ReferenceEquals\(_LoadedFor, shown\)\)\r?\n\s+return;"));
    }

    [Test]
    public void ClientSummaryTab_WhenTheFaillesSquareOpensTheReport_ShouldFilterOnTheClient()
    {
        var source = Web("ClientSummaryTab.razor");

        Assert.That(source, Does.Not.Contain(@"href=""/reports/vulnerabilities"""));
        Assert.That(source, Does.Contain("/reports/vulnerabilities?client={Uri.EscapeDataString(Detail.Client.Code)}"));
    }

    [Test]
    public void OpenRestartAsync_WhenTheWindowOpensAgain_ShouldDropAReadStillInFlight()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Ceph", "CephAlignDialog.razor"));

        Assert.That(Body(source, "public async Task OpenRestartAsync("), Does.Contain("_Read++;"));
    }

    // ------------------------------------------------------------------------------------------- Registry, detected clients, wizard

    [Test]
    public void ClientsRegistry_WhenAPartnerIsChosen_ShouldCountTheChannelsOfItsClientsOnly()
    {
        var source = Web("ClientsRegistry.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Match(@"var searched = listed\.Where\(c => PassesPartner\(c\) &&"));
            Assert.That(source, Does.Not.Contain("Canal) && PassesPartner(c)"));
        });
    }

    [Test]
    public void ClientsRegistry_WhenADisabledClientHasNoEnvironment_ShouldNotPointToAButtonThatIsNotThere()
    {
        var source = Web("ClientsRegistry.razor");
        var disabled = source[source.IndexOf("case ClientRegistryState.Disabled:", StringComparison.Ordinal)..];
        disabled = disabled[..disabled.IndexOf("break;", StringComparison.Ordinal)];

        Assert.That(disabled, Does.Not.Contain("Créer dans Semaphore"));
    }

    [Test]
    public void ClientsRegistry_WhenTheAddressChangesInsideThePage_ShouldMoveTheTab()
    {
        var source = Web("ClientsRegistry.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("protected override void OnParametersSet() => FollowAddress();"));
            Assert.That(source, Does.Contain("ClientBoard.TabOfAddress("));
        });
    }

    [Test]
    public void DetectedClients_WhenTheDisplayedCodeIsTyped_ShouldFindTheRow()
    {
        Assert.That(Web("DetectedClients.razor"), Does.Contain("(c.RegistryCode ?? c.SuggestedCode)?.Contains(q"));
    }

    [Test]
    public void RegistryAssistant_WhenSemaphoreChecksAreToFix_ShouldNotSayEverythingIsReady()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Integrations", "RegistryAssistant.razor"));

        Assert.That(Body(source, "private List<string> ToFixSteps("), Does.Contain("ConnectorReadiness.ToFix(semaphore.Checks) > 0"));
    }

    [Test]
    public void ClientRunFollower_WhenTheRunWasAlreadyFinishedAtOpen_ShouldNotAnnounceItInTheOperationsTab()
    {
        var follower = Web("ClientRunFollower.cs");

        Assert.Multiple(() =>
        {
            Assert.That(follower, Does.Contain("if (_SeenRunning || AnnounceAlreadyFinished)"));
            Assert.That(Web("ClientOperationsTab.razor"), Does.Contain(@"AnnounceAlreadyFinished=""false"""));
            Assert.That(Web("ClientRunPanel.razor"), Does.Not.Contain("AnnounceAlreadyFinished"), "le déploiement garde l'annonce de la fin");
        });
    }

    // ------------------------------------------------------------------------------------------- Textes en dur

    [TestCase("ClientRunLive.razor", @"n° @run.TaskId")]
    [TestCase("ClientCatalogDialog.razor", @"placeholder=""oui=Oui ; non=Non""")]
    [TestCase("ClientCatalogDialog.razor", @"$""n° {")]
    [TestCase("ClientFormDialog.razor", @"$""n° {")]
    [TestCase("ClientEnvironmentBlock.razor", @">n° @c.Cc")]
    [TestCase("ClientEnvironmentBlock.razor", @"ce-cc"">n°")]
    public void ClientsMarkup_WhenAnEnglishReaderOpensIt_ShouldHaveNoFrenchLiteralOutsideT(string file, string literal) =>
        Assert.That(Web(file), Does.Not.Contain(literal));

    [TestCase("Integrations/ConnectorAssistant.razor", @"@Checks(""Environnements"",")]
    [TestCase("Integrations/ConnectorAssistant.razor", @"$""n° {")]
    [TestCase("Integrations/ConnectorExplorer.razor", @"$""n° {")]
    [TestCase("Integrations/NotificationJournal.razor", @"rel=""noopener"">n° @")]
    [TestCase("Integrations/IntegrationForm.razor", @"AriaLabel=""Hôte Docker""")]
    [TestCase("Infrastructure/DatacenterTokenHelp.razor", "root@@&lt;nœud&gt;")]
    public void OtherMarkup_WhenAnEnglishReaderOpensIt_ShouldHaveNoFrenchLiteralOutsideT(string file, string literal) =>
        Assert.That(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", file)), Does.Not.Contain(literal));

    [Test]
    public void BackupJobAddDialog_WhenSaved_ShouldToastThroughT()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BackupJobAddDialog.razor"));

        Assert.That(source, Does.Not.Contain(@"T(""VM ajoutées""))} à {name}"));
    }

    // ------------------------------------------------------------------------------------------- Services

    [Test]
    public void RunSequenceAsync_WhenTheApplicationIsStopping_ShouldNotReportATimeout()
    {
        var source = Api("ClientsService.Actions.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("catch (OperationCanceledException) when (!stopping.IsCancellationRequested)"));
            Assert.That(source, Does.Contain("catch (OperationCanceledException) when (stopping.IsCancellationRequested)"));
            Assert.That(source, Does.Contain("Messages.ClientActions_AppStopping"));
        });
    }

    [Test]
    public void FinishAsync_WhenTheFollowUpFails_ShouldReopenTheClosedRow()
    {
        var finish = Body(Api("ClientsService.Operations.cs"), "private async Task<ClientRunRow> FinishAsync(");

        Assert.That(finish, Does.Match(@"FinishFollowUpAsync\([^\r\n]*\);[\s\S]*catch \(Exception\)[\s\S]*SetProperty\(r => r\.EndedAt, \(DateTimeOffset\?\)null\)[\s\S]*throw;"));
    }

    [Test]
    public void Deploy_WhenTheCcIsTakenByAnotherLaunch_ShouldAnswerAConflictForTheProviderException()
    {
        var source = Api("ClientNetworkDeployService.cs");

        Assert.That(source, Does.Contain("catch (Exception ex) when (ex is DbUpdateException || UniqueViolation.Is(ex))"));
    }

    [Test]
    public void NetworkSteps_WhenTheJobIsCancelled_ShouldRejectThePlanAndAuditTheFailure()
    {
        var source = Api("ClientNetworkDeployService.cs");
        var plan = Body(source, "private async Task<string?> PlanStepAsync(");
        var apply = Body(source, "private async Task<string?> ApplyStepAsync(");

        Assert.Multiple(() =>
        {
            Assert.That(plan, Does.Match(@"catch \(OperationCanceledException\) when \(ct\.IsCancellationRequested\)\r?\n\s+\{[^}]*FailedAsync\(run, await AbandonPlanAsync\(run, Messages\.ClientNetwork_Run_Cancelled\)\);\s+throw;"));
            Assert.That(Body(source, "private async Task<string> AbandonPlanAsync("), Does.Contain("DecideAsync(run, approve: false, CancellationToken.None)"));
            Assert.That(apply, Does.Match(@"catch \(OperationCanceledException\) when \(ct\.IsCancellationRequested\)[\s\S]*FailedAsync\(run, Messages\.ClientNetwork_Run_Cancelled\)[\s\S]*throw;"));
        });
    }

    [Test]
    public void Environment_WhenTheSameMachineAndPackageAreChosenTwice_ShouldRefuseThePlan()
    {
        Assert.That(Api("ClientNetworkDeployService.Environment.cs"), Does.Match(@"AppPackageRules\.DuplicateChoice\(request\.Applications\) is \{ \} duplicate\)\r?\n\s+throw ApiException\.Validation"));
    }

    [Test]
    public void TakenCcsAsync_WhenTheNameIsOutOfTheCallerScope_ShouldGoThroughTheScopedRule()
    {
        var source = Api("ClientNetworkDeployService.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("ClientNetworkDeployRules.TakenCcs("));
            Assert.That(source, Does.Not.Contain("ccs.TryAdd(client.Name"));
        });
    }

    [Test]
    public void AvailabilityAsync_WhenTwoReadsRaceOnTheFirstPassOfTheDay_ShouldReadTheRowsAgain()
    {
        var source = Api("ClientChecksService.cs");

        Assert.That(Body(source, "private async Task<IReadOnlyList<ClientServiceAvailabilityDto>> AvailabilityAsync("),
            Does.Match(@"catch \(Exception ex\) when \(UniqueViolation\.Is\(ex\)\)[\s\S]*AvailabilityDaysAsync\("));
    }

    [Test]
    public void Describe_WhenOnlyChoicesLabelsOrDescriptionContentChange_ShouldShowInTheAudit()
    {
        var describe = Body(Api("ClientCatalogService.cs"), "private static List<string> Describe(");

        Assert.Multiple(() =>
        {
            Assert.That(describe, Does.Contain("$\"choix="));
            Assert.That(describe, Does.Contain("$\"libellés=#"));
            Assert.That(describe, Does.Contain("Fingerprint(row.Description)"));
        });
    }

    // ------------------------------------------------------------------------------------------- UniqueViolation

    [Test]
    public void Is_WhenTheProviderExceptionIsRawOrWrapped_ShouldRecogniseAUniqueViolation()
    {
        var raw = new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation);
        var other = new PostgresException("syntax", "ERROR", "ERROR", PostgresErrorCodes.SyntaxError);

        Assert.Multiple(() =>
        {
            Assert.That(UniqueViolation.Is(raw), Is.True, "ExecuteUpdate : exception du fournisseur seule");
            Assert.That(UniqueViolation.Is(new Microsoft.EntityFrameworkCore.DbUpdateException("x", raw)), Is.True, "SaveChanges : enveloppée");
            Assert.That(UniqueViolation.Is(other), Is.False);
            Assert.That(UniqueViolation.Is(new InvalidOperationException()), Is.False);
            Assert.That(UniqueViolation.Is(null), Is.False);
        });
    }

    // ------------------------------------------------------------------------------------------- Relecture

    [Test]
    public void ReplanAsync_WhenTheEntryBecomesInvalidDuringARead_ShouldNotLeaveTheScreenBusy()
    {
        var replan = Body(Web("ClientCompose.razor"), "private async Task ReplanAsync()");

        Assert.Multiple(() =>
        {
            Assert.That(replan, Does.Contain("(_Plan, _Busy) = (null, false);"));
            Assert.That(replan, Does.Contain("(_Plan, _FormError, _Busy) = (null, invalid, false);"));
        });
    }

    [Test]
    public void OpenRestartAsync_WhenTheWindowOpensAgain_ShouldNotKeepTheLoadingWheel()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Ceph", "CephAlignDialog.razor"));

        Assert.That(Body(source, "public async Task OpenRestartAsync("), Does.Contain("_Nodes, _Loading) = (false, true, \"\", null, null, [], false);"));
    }

    [Test]
    public void ClientsRegistry_WhenAPillIsClicked_ShouldMoveTheAddressToo()
    {
        var source = Web("ClientsRegistry.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("@onclick=\"() => (_ShowPartners, _ShowDetected) ="));
            foreach (var address in new[] { "/clients/registry", "/clients/detected", "/clients/partners" })
                Assert.That(source, Does.Contain($"_Navigation.NavigateTo(\"{address}\")"));
        });
    }

    [Test]
    public void DecideAsync_WhenTheLauncherIsUnreachableOnARefusal_ShouldOnlyNoteIt()
    {
        var source = Api("ClientNetworkDeployService.cs");

        Assert.Multiple(() =>
        {
            Assert.That(Body(source, "private async Task<bool> DecideAsync("), Does.Contain("catch (Exception ex) when (!approve && ex is ApiException or HttpRequestException)"));
            Assert.That(source, Does.Contain("ClientNetworkDeployRules.HiddenCodes(known, access.Grants)"));
        });
    }

    [Test]
    public void FinishAsync_WhenTheReopeningFailsToo_ShouldRethrowTheOriginalCause()
    {
        var finish = Body(Api("ClientsService.Operations.cs"), "private async Task<ClientRunRow> FinishAsync(");

        Assert.That(finish, Does.Match(@"catch \(Exception reopen\)\r?\n\s+\{[\s\S]*logger\.LogError\(reopen,[\s\S]*\}\r?\n\r?\n\s+throw;"));
    }
}
