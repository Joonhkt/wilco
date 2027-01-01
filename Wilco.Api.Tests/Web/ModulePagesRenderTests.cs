extern alias WilcoWeb;

using System.Text.Json;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Modules;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     The Modules pages rendered for real (HtmlRenderer): the list tells a module that is off from a service that is down, the code is compared
///     before a yes, an order whose end nobody knows is never offered again, a link that failed to install is cancelled.
/// </summary>
[TestFixture]
public sealed class ModulePagesRenderTests
{
    private const string PlanJson = """{"stack":"wilco-proxy","compose":"services: {}","digest":"d1","flows":[],"steps":[{"key":"enrol","text":"Link","command":"docker compose run --rm module enrol"}]}""";

    private const string PasskeyLink = "<a href=\"/account#passkeys\">Enregistrer une passkey</a>";
    private const string ToWrite = "Production sans passkey. À écrire sur son serveur :";

    private IProxmoxApiClient _Api = null!;
    private IJSRuntime _Js = null!;

    [SetUp]
    public void SetUp() => (_Api, _Js) = (Substitute.For<IProxmoxApiClient>(), Substitute.For<IJSRuntime>());

    [Test]
    public async Task List_WhenModuleOffAndServiceDown_ShouldShowTwoStatesAndTwoGestures()
    {
        Known(Linked("off") with { State = ModuleState.Unreachable, DockerPlace = "docker-1" }, Linked("down", new ModuleHealthDto.Down("refused")));
        await using var page = await PageAsync<ModulesPage>();

        await page.InvokeAsync("LoadAsync");

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain("injoignable").And.Contain("service en panne").And.Contain("le module, lui, est relié"));
            Assert.That(page.Html, Does.Contain("aria-label=\"Redémarrer off\"").And.Contain("aria-label=\"Revérifier down\""));
            Assert.That(page.Html, Does.Not.Contain("aria-label=\"Redémarrer down\""));
        });
    }

    [Test]
    public async Task List_WhenAModuleInstalledWithTheApplicationIsNotLinked_ShouldNameItUntilItIs()
    {
        _Api.GetLinkedModulesAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<ModulesDto>.Ok(new ModulesDto { FirstLinksRefused = ["Docker", "PBS"] }),
            ApiResponse<ModulesDto>.Ok(new ModulesDto()));
        await using var page = await PageAsync<ModulesPage>();

        await page.InvokeAsync("LoadAsync");
        Assert.That(page.Html, Does.Contain("À relier à la main : Docker, PBS."));

        await page.InvokeAsync("LoadAsync");
        Assert.That(page.Html, Does.Not.Contain("À relier à la main"));
    }

    [Test]
    public async Task Restart_WhenNobodyKnowsHowItEnded_ShouldNotOfferToTryAgain()
    {
        var module = Linked("off") with { State = ModuleState.Unreachable, DockerPlace = "docker-1" };
        Known(module);
        _Api.CallModuleAsync(Arg.Any<ModuleCallRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ModuleAnswerDto>.Fail(
            new ErrorDetail { Code = ModuleErrorCodes.OutcomeUnknown, Message = "Lien coupé.", Context = "11131.26A-42" }));
        await using var page = await PageAsync<ModulesPage>();
        await page.InvokeAsync("LoadAsync");

        await page.InvokeAsync("RestartAsync", module);

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain("Numéro de l'ordre : 11131.26A-42").And.Contain("Ne recommencez pas"));
            Assert.That(page.Html, Does.Not.Contain("Réessayer"));
        });
        await _Api.Received(1).CallModuleAsync(Arg.Any<ModuleCallRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Restart_WhenTheAnswerIsLost_ShouldBeAnUnknownOutcome()
    {
        var module = Linked("off") with { State = ModuleState.Unreachable, DockerPlace = "docker-1" };
        Known(module);
        _Api.CallModuleAsync(Arg.Any<ModuleCallRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ModuleAnswerDto>.Fail(new ErrorDetail { Code = ApiErrorCodes.TransportError, Message = "timeout" }));
        await using var page = await PageAsync<ModulesPage>();

        await page.InvokeAsync("RestartAsync", module);

        Assert.That(page.Html, Does.Contain("Réponse perdue").And.Not.Contain("puis réessayez"));
    }

    [Test]
    public async Task Acceptance_WhenCodeNotCompared_ShouldBlockTheYes()
    {
        var module = Calling();
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = module });

        Assert.That(block.Html, Does.Contain("Comparez d'abord le code"));
        block.SetField("_SameCode", true);
        await block.RenderAsync();
        Assert.That(block.Html, Does.Contain("1 fonction sur 2").And.Not.Contain("Comparez d'abord le code"));

        // Another module called meanwhile: its code was not compared.
        await block.SetParametersAsync(new Dictionary<string, object> { ["Module"] = module with { Invitation = module.Invitation! with { Code = "ZZ99-YY88" } } });
        Assert.That(block.Html, Does.Contain("Comparez d'abord le code"));
    }

    /// <summary>Left unticked by the person: it is not "new" on the page of the module. One that the module added meanwhile is.</summary>
    [Test]
    public async Task Acceptance_WhenFunctionsAreLeftOut_ShouldRefuseTheseOnly()
    {
        var module = Calling();
        var added = module.Functions[1] with { Name = "added.since", Digest = "since" };
        var accepted = module with
        {
            Id = "certified", State = ModuleState.Reachable, Invitation = null,
            Functions = [.. module.Functions.Select(f => f with { Standing = f.Ticked ? ModuleStanding.Yes : ModuleStanding.New }), added]
        };
        var left = module.Functions.Single(f => !f.Ticked);
        _Api.AcceptModuleAsync(default!, default!).ReturnsForAnyArgs(ApiResponse<ModuleDto>.Ok(accepted));
        _Api.RefuseModuleFunctionsAsync(default!, default!).ReturnsForAnyArgs(ApiResponse<ModuleDto>.Ok(accepted));
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = module });
        block.SetField("_SameCode", true);

        await block.InvokeAsync("AcceptAsync");

        await _Api.Received(1).RefuseModuleFunctionsAsync("certified",
            Arg.Is<ModuleRefuseRequest>(r => r.Functions.Count == 1 && r.Functions[0].Name == left.Name && r.Functions[0].Digest == left.Digest), Arg.Any<CancellationToken>());
    }

    // Without a datacenter, the page has no code to show.
    [Test]
    public async Task Acceptance_WhenTheCodeIsTyped_ShouldSendWhatWasTyped()
    {
        var module = Calling() with { Invitation = new ModuleInvitationStateDto { Request = "r" }, Server = "srv-1" };
        _Api.AcceptModuleAsync(default!, default!).ReturnsForAnyArgs(ApiResponse<ModuleDto>.Fail(ModuleErrorCodes.NotWaiting, "not waiting"));
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = module });
        Assert.That(block.Html, Does.Contain("Quel code montre-t-il sur srv-1 ?").And.Contain("Tapez d'abord le code").And.Not.Contain("C'est le même"));

        block.SetField("_Typed", "ab12 cd34");
        await block.RenderAsync();
        Assert.That(block.Html, Does.Not.Contain("Tapez d'abord le code"));
        await block.InvokeAsync("AcceptAsync");

        await _Api.Received(1).AcceptModuleAsync("m1", Arg.Is<ModuleAcceptanceRequest>(r => r.Request == "r" && r.Code == "ab12 cd34"), Arg.Any<CancellationToken>());
        Assert.That(block.Html, Does.Contain("not waiting"));
    }

    [Test]
    public async Task Acceptance_WhenProductionIsNotArmed_ShouldOfferToArmIt()
    {
        _Api.AcceptModuleAsync(default!, default!).ReturnsForAnyArgs(ApiResponse<ModuleDto>.Fail(ApiErrorCodes.DatacenterLocked, "locked"));
        Production();
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = Calling() });
        block.SetField("_SameCode", true);

        await block.InvokeAsync("AcceptAsync");

        Assert.That(block.Html, Does.Contain("Main site").And.Contain("Armer").And.Contain("Armez d'abord la production").And.Not.Contain("locked"));
    }

    // The test datacenter is armed already: only the backup server opens the way.
    [Test]
    public async Task Acceptance_WhenOnlyABackupServerIsAProduction_ShouldOfferToArmThatOne()
    {
        _Api.AcceptModuleAsync(default!, default!).ReturnsForAnyArgs(ApiResponse<ModuleDto>.Fail(ApiErrorCodes.DatacenterLocked, "locked"));
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Site("lab", "Lab", DatacenterProtection.Test)]));
        var server = Site("pbs", "Main backups", DatacenterProtection.Production) with { Kind = EndpointKind.Pbs };
        _Api.GetPbsServersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([server]));
        _Api.GetPbsServerAsync("pbs", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(server));
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = Calling() });
        block.SetField("_SameCode", true);

        await block.InvokeAsync("AcceptAsync");

        Assert.That(block.Html, Does.Contain("Main backups").And.Contain("Armer").And.Not.Contain("Lab"));
    }

    // --- Link by hand ---

    private static readonly ModuleFreeServerDto _Free = new("pbs1", "PBS", "https://192.0.2.7:8007", 2);

    [Test]
    public async Task Page_WhenAPlaceServesNothing_ShouldOfferToLinkThatOneOnly()
    {
        var module = Linked("a");
        module = module with { Places = [module.Places[0] with { Id = "p1", Label = "Backups" }, module.Places[0] with { Id = "p2", Label = "Attic", Unused = true }] };
        _Api.GetLinkedModuleAsync("a", Arg.Any<CancellationToken>()).Returns(ApiResponse<ModuleDto>.Ok(module));
        await using var page = await PageAsync<ModulePage>(new Dictionary<string, object> { ["Id"] = "a" });

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Html, Does.Contain("À relier à la main").And.Contain("aria-label=\"Relier Attic\"").And.Not.Contain("aria-label=\"Relier Backups\""));
    }

    [Test]
    public async Task Page_WhenTheModuleServesServers_ShouldGiveTheirWayBackToCopy()
    {
        _Api.GetLinkedModuleAsync("a", Arg.Any<CancellationToken>()).Returns(ApiResponse<ModuleDto>.Ok(Linked("a") with { Product = "pbs" }));
        _Api.GetWaysBackAsync("a", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ModuleWayBackDto>>.Ok(
            [new ModuleWayBackDto("Attic", "stop\ntake-back pbs one\nup", null), new ModuleWayBackDto("Cellar", "take-back pbs two", "type the secret again")]));
        await using var page = await PageAsync<ModulePage>(new Dictionary<string, object> { ["Id"] = "a" });
        await page.InvokeAsync("LoadAsync");
        Assert.That(page.Html, Does.Contain("Rendre un serveur à").And.Not.Contain("take-back"));

        await page.InvokeAsync("ReadWaysBackAsync");
        await page.RenderAsync();

        Assert.That(page.Html, Does.Contain("take-back pbs one").And.Contain("Ensuite, rien à retaper.").And.Contain("Cellar").And.Contain(">type the secret again</p>"));
    }

    [Test]
    public async Task Link_WhenOneServerIsPossible_ShouldStillWaitForThePersonToChooseAndCompare()
    {
        await using var window = await LinkWindowAsync("pbs");
        Assert.That(window.Html, Does.Contain("192.0.2.7").And.Contain("Le module ne donne que le nom « Attic »").And.Not.Contain("checked").And.Not.Contain("sont le même serveur"));

        window.SetField("_Same", true);
        await window.InvokeAsync("LinkAsync");
        window.Call("Choose", _Free);
        await window.RenderAsync();
        Assert.That(window.Html, Does.Contain("« Attic » et PBS (https://192.0.2.7:8007) sont le même serveur").And.Contain("Revenir en arrière demandera de le retaper.")
            .And.Not.Contain("programmations"));
        Assert.That((window.Field<bool>("_Same"), window.Field<bool>("_Forget")), Is.EqualTo((false, false)), "nothing is ticked for them");
        await window.InvokeAsync("LinkAsync");
        await _Api.DidNotReceiveWithAnyArgs().LinkPlaceAsync(default!, default);

        Answers(ApiResponse<ModulePlaceLinkedDto>.Ok(new ModulePlaceLinkedDto(false, null)));
        window.SetField("_Same", true);
        await window.InvokeAsync("LinkAsync");
        await _Api.Received(1).LinkPlaceAsync(new ModulePlaceLinkRequest { Kind = "pbs", Record = "pbs1", Place = "p2" }, Arg.Any<CancellationToken>());
    }

    [TestCase("pbs", true)]
    [TestCase("traefik", true)]
    [TestCase("docker", false)]
    [TestCase("haproxy", false)]
    public async Task Link_WhenTheServerHasNoSecretOfItsOwn_ShouldNotOfferToEraseOne(string product, bool offered)
    {
        await using var window = await ReadyAsync(product);
        Assert.That(window.Html.Contains("Effacer le secret gardé par", StringComparison.Ordinal), Is.EqualTo(offered));

        Answers(ApiResponse<ModulePlaceLinkedDto>.Ok(new ModulePlaceLinkedDto(false, "the reason")));
        window.SetField("_Forget", true);
        await window.InvokeAsync("LinkAsync");

        await _Api.Received(1).LinkPlaceAsync(Arg.Is<ModulePlaceLinkRequest>(r => r.ForgetSecret == offered && !r.Confirmed), Arg.Any<CancellationToken>());
        Assert.That(window.Html, Does.Contain("Le lien est fait.").And.Contain("n'est pas effacé : the reason").And.Not.Contain("btn-primary"), "linked, and the secret is still there");
    }

    [TestCase("pbs", true)]
    [TestCase("traefik", false)]
    public async Task Link_WhenTheSecretMayBeErased_ShouldSayWhatStopsWithoutIt(string product, bool stops)
    {
        await using var window = await ReadyAsync(product);

        Assert.That(window.Html, Does.Contain("Revenir en arrière demandera de le retaper."));
        foreach (var said in new[] { "la restauration sans clé s'arrêtent", "les clés d'API et les tâches de fond qui passent par" })
            Assert.That(System.Net.WebUtility.HtmlDecode(window.Html).Contains(said, StringComparison.Ordinal), Is.EqualTo(stops), said);
    }

    [Test]
    public async Task Link_WhenAnotherServerIsChosen_ShouldNotEraseTheSecretOfThatOne()
    {
        await using var window = await ReadyAsync("pbs");
        window.SetField("_Forget", true);
        Answers(ApiResponse<ModulePlaceLinkedDto>.Ok(new ModulePlaceLinkedDto(false, null)));

        window.Call("Choose", _Free with { Record = "pbs2" });
        window.SetField("_Same", true);
        await window.InvokeAsync("LinkAsync");

        await _Api.Received(1).LinkPlaceAsync(Arg.Is<ModulePlaceLinkRequest>(r => r.Record == "pbs2" && !r.ForgetSecret), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Link_WhenNothingProvesThatTheyAreTheSame_ShouldShowBothAndAskAgain()
    {
        await using var window = await ReadyAsync("pbs");
        var known = System.Text.Json.JsonSerializer.Serialize(new ModulePlaceUnprovenDto("PBS", "https://192.0.2.7:8007", "Vault", "Attic", "https://192.0.2.99:8007"));
        Answers(new ApiResponse<ModulePlaceLinkedDto> { Error = new ErrorDetail { Code = ModuleErrorCodes.PlaceUnproven, Message = "unproven", Context = known } });

        await window.InvokeAsync("LinkAsync");
        Assert.That(window.Html, Does.Contain("192.0.2.99").And.Contain("192.0.2.7").And.Contain("Vault").And.Contain("comparez vous-même"));
        await window.InvokeAsync("LinkAsync");
        await _Api.Received(1).LinkPlaceAsync(Arg.Any<ModulePlaceLinkRequest>(), Arg.Any<CancellationToken>());

        window.SetField("_Same", true);
        await window.InvokeAsync("LinkAsync");
        await _Api.Received(1).LinkPlaceAsync(Arg.Is<ModulePlaceLinkRequest>(r => r.Confirmed), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Link_WhenItIsAnotherServer_ShouldNotLetAnybodyConfirmIt()
    {
        await using var window = await ReadyAsync("pbs");
        Answers(ApiResponse<ModulePlaceLinkedDto>.Fail(ModuleErrorCodes.OtherServer, "another server"));

        await window.InvokeAsync("LinkAsync");

        Assert.That(window.Html, Does.Contain("another server").And.Contain("Quel serveur est-ce").And.Not.Contain("sont le même serveur"));
    }

    [Test]
    public async Task Link_WhenTheModuleAsksForAPasskeyItself_ShouldSayWhichSchedulesStop()
    {
        await using var window = await ReadyAsync("pbs", "passkey");

        Assert.That(window.Html, Does.Contain("2 programmations de ce serveur seront refusées"));
    }

    // The API judges the backup server itself, whatever the datacenters are.
    [Test]
    public async Task Link_WhenThisServerIsNotArmed_ShouldOfferToArmThatOne()
    {
        Production();
        var attic = Site("pbs1", "The attic one", DatacenterProtection.Production) with { Kind = EndpointKind.Pbs };
        _Api.GetPbsServersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Site("pbs", "Main backups", DatacenterProtection.Production), attic]));
        _Api.GetPbsServerAsync("pbs1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(attic));
        await using var window = await ReadyAsync("pbs");
        Answers(ApiResponse<ModulePlaceLinkedDto>.Fail(ApiErrorCodes.DatacenterLocked, "locked"));

        await window.InvokeAsync("LinkAsync");

        Assert.That(window.Html, Does.Contain("The attic one").And.Contain("Armer").And.Not.Contain("Main site").And.Not.Contain("Main backups").And.Not.Contain("locked"));
    }

    private void Answers(ApiResponse<ModulePlaceLinkedDto> answer) => _Api.LinkPlaceAsync(default!, default).ReturnsForAnyArgs(answer);

    private async Task<ComponentHarness<ModuleLinkDialog>> LinkWindowAsync(string product, string? proof = null)
    {
        _Api.GetServersToLinkAsync("a", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ModuleFreeServerDto>>.Ok([_Free]));
        var window = await PageAsync<ModuleLinkDialog>(new Dictionary<string, object> { ["Module"] = Linked("a") with { Product = product, Proof = proof } });
        await window.InvokeAsync("OpenAsync", new ModulePlaceDto { Id = "p2", Label = "Attic", Unused = true });
        return window;
    }

    /// <summary>Chosen and compared: only the click is left.</summary>
    private async Task<ComponentHarness<ModuleLinkDialog>> ReadyAsync(string product, string? proof = null)
    {
        var window = await LinkWindowAsync(product, proof);
        window.Call("Choose", _Free);
        window.SetField("_Same", true);
        await window.RenderAsync();
        return window;
    }

    [Test]
    public async Task Remove_WhenProductionIsNotArmed_ShouldOfferToArmIt()
    {
        _Api.RemoveModuleAsync(default!, default).ReturnsForAnyArgs(ApiResponse<bool>.Fail(ApiErrorCodes.DatacenterLocked, "locked"));
        Production();
        await using var window = await PageAsync<ModuleRemoveDialog>(new Dictionary<string, object> { ["Module"] = Linked("a") });

        await window.InvokeAsync("RemoveAsync");

        Assert.That(window.Html, Does.Contain("Main site").And.Contain("Armer").And.Not.Contain("locked"));
    }

    [TestCase(false, null, true)]
    [TestCase(true, "passkey", true)]
    [TestCase(true, "core", false)]
    [TestCase(null, null, false)]
    public async Task Remove_WhenAPasskeyIsReallyAsked_ShouldBeTheOnlyOneToShowAFingerprint(bool? armsByCode, string? proof, bool shown)
    {
        Passkeys(armsByCode is { } byCode ? ApiResponse<PasskeysDto>.Ok(new PasskeysDto { LastRemovable = byCode }) : ApiResponse<PasskeysDto>.Fail(ApiErrorCodes.InternalError, "database"));
        await using var window = await PageAsync<ModuleRemoveDialog>(new Dictionary<string, object> { ["Module"] = Linked("a") with { Proof = proof } });

        await window.InvokeAsync("OpenAsync");

        Assert.That(window.Html, shown ? Does.Contain("bi-fingerprint") : Does.Not.Contain("bi-fingerprint"));
    }

    [Test]
    public async Task Acceptance_WhenCodeDiffers_ShouldCancelTheLink()
    {
        _Api.RemoveModuleAsync("m1", false, Arg.Any<CancellationToken>()).Returns(new ApiResponse<bool> { Success = true });
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = Calling() });

        await block.InvokeAsync("RejectAsync");

        await _Api.Received(1).RemoveModuleAsync("m1", false, Arg.Any<CancellationToken>());
        await _Api.DidNotReceiveWithAnyArgs().AcceptModuleAsync(default!, default!, default);
    }

    [Test]
    public async Task Acceptance_WhenNotMadeHere_ShouldSayWhoMadeIt()
    {
        await using var block = await PageAsync<ModuleAcceptance>(new Dictionary<string, object> { ["Module"] = Calling() with { Picked = null, Product = "haproxy", Maker = "Somebody" } });

        Assert.That(block.Html, Does.Contain("Pas fait par").And.Contain("Auteur annoncé : Somebody").And.Contain("Ce que le module dit savoir faire"));
    }

    [Test]
    public async Task Install_WhenTheDockerModuleRefuses_ShouldCancelTheLinkAndSayWhy()
    {
        await using var page = await ReadyToCreateAsync();
        Calls(ApiResponse<ModuleAnswerDto>.Ok(new ModuleAnswerDto.Refused("exists", "stack exists")));

        await page.InvokeAsync("ContinueAsync");

        Assert.That(page.Html, Does.Contain("Le module refuse : « stack exists »").And.Not.Contain("secret-token"));
        await _Api.Received(1).RemoveModuleAsync("m1", false, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Install_WhenNobodyKnowsHowItEnded_ShouldKeepTheLinkAndNotOfferToTryAgain()
    {
        await using var page = await ReadyToCreateAsync();
        Calls(ApiResponse<ModuleAnswerDto>.Fail(new ErrorDetail { Code = ModuleErrorCodes.OutcomeUnknown, Message = "Lien coupé." }));

        await page.InvokeAsync("ContinueAsync");

        Assert.That(page.Html, Does.Contain("En attente du module").And.Contain("Annuler la liaison").And.Not.Contain("Créer la pile").And.Not.Contain("Réessayer"));
        await _Api.DidNotReceiveWithAnyArgs().RemoveModuleAsync(default!, default, default);
    }

    [Test]
    public async Task Prepare_WhenAFieldIsMissing_ShouldAskNothingOfTheDockerModule()
    {
        Known(Docker());
        await using var page = await PageAsync<ModuleAddPage>();
        await page.InvokeAsync("LoadAsync");
        await page.InvokeAsync("Pick", ModuleProducts.Of("haproxy"));

        await page.InvokeAsync("ContinueAsync");

        Assert.That(page.Html, Does.Contain("Choisissez un hôte Docker.").And.Contain("aria-invalid=\"true\"").And.Contain("À corriger : 3 champs"));
        await _Api.DidNotReceiveWithAnyArgs().CallModuleAsync(default!, default);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task List_WhenModulesTakeTheWordOfTheCore_ShouldCountThemAndLinkOnlyWithoutAnAdminPasskey(bool needsAnchor)
    {
        Known(Linked("a") with { Proof = "core" }, Linked("b") with { Proof = "core" }, Linked("c") with { Proof = "passkey" }, Linked("d"), Calling() with { Proof = "core" });
        Passkeys(ApiResponse<PasskeysDto>.Ok(new PasskeysDto { NeedsAnchor = needsAnchor }));
        await using var page = await PageAsync<ModulesPage>();

        await page.InvokeAsync("LoadAsync");

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain("alert-info").And.Contain("bi-fingerprint").And.Contain("2 modules sans passkey en production."));
            Assert.That(page.Html, needsAnchor ? Does.Contain($"en production. {PasskeyLink}") : Does.Not.Contain("Enregistrer une passkey"));
        });
    }

    [Test]
    public async Task List_WhenPasskeysCannotBeRead_ShouldNotOfferToRegisterOne()
    {
        Known(Linked("a") with { Proof = "core" });
        Passkeys(ApiResponse<PasskeysDto>.Fail(ApiErrorCodes.InternalError, "database"));
        await using var page = await PageAsync<ModulesPage>();

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Html, Does.Contain("1 module sans passkey en production.").And.Not.Contain("Enregistrer une passkey"));
    }

    [TestCase(null)]
    [TestCase("passkey")]
    public async Task List_WhenNoModuleIsKnownToTakeTheWordOfTheCore_ShouldSayNothing(string? proof)
    {
        Known(Linked("a") with { Proof = proof });
        await using var page = await PageAsync<ModulesPage>();

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Html, Does.Contain("relié").And.Not.Contain("sans passkey"));
        await _Api.DidNotReceiveWithAnyArgs().GetMyPasskeysAsync(default);
    }

    [TestCase("core", ModuleState.Reachable, true)]
    [TestCase("core", ModuleState.Unreachable, true)]
    [TestCase("core", ModuleState.AwaitsAcceptance, false)]
    [TestCase("passkey", ModuleState.Reachable, false)]
    [TestCase(null, ModuleState.Reachable, false)]
    public async Task Module_WhenItTakesTheWordOfTheCore_ShouldSayWhatToWriteOnItsServer(string? proof, ModuleState state, bool said)
    {
        _Api.GetLinkedModuleAsync("a", Arg.Any<CancellationToken>()).Returns(ApiResponse<ModuleDto>.Ok(Linked("a") with { Proof = proof, State = state }));
        await using var page = await PageAsync<ModulePage>(new Dictionary<string, object> { ["Id"] = "a" });

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Html, said ? Does.Contain(ToWrite).And.Contain("<code>\"proof\": \"passkey\"</code>").And.Contain(PasskeyLink) : Does.Not.Contain("sans passkey"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Module_WhenAPasskeyWaits_ShouldGiveTheCommandUnlessAFileDecides(bool isFixed)
    {
        var passkeys = new ModulePasskeysDto(isFixed, [], [new ModulePasskeyDto("ann", "Key", true, "77f8-6492-7a6f-a205-951f")]);
        _Api.GetLinkedModuleAsync("a", Arg.Any<CancellationToken>()).Returns(ApiResponse<ModuleDto>.Ok(Linked("a") with { Passkeys = passkeys }));
        await using var page = await PageAsync<ModulePage>(new Dictionary<string, object> { ["Id"] = "a" });

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Html, Does.Contain("1 passkey en attente").And.Contain("ann · Key").And.Contain("77f8-6492-7a6f-a205-951f"));
        Assert.That(page.Html, isFixed ? Does.Contain("Un fichier du serveur du module décide").And.Not.Contain("passkey trust") : Does.Contain("passkey trust 77f8-6492-7a6f-a205-951f"));
    }

    [Test]
    public async Task Add_WhenTheNewModuleTakesTheWordOfTheCore_ShouldSayItAtTheEnd()
    {
        Known(Docker());
        await using var page = await PageAsync<ModuleAddPage>();
        await page.InvokeAsync("LoadAsync");
        page.SetField("_Module", Linked("a") with { Proof = "core" });
        page.SetField("_Step", ModuleStep.Test);

        await page.RenderAsync();

        Assert.That(page.Html, Does.Contain("Premier test, en lecture seule").And.Contain(ToWrite).And.Contain(PasskeyLink));
    }

    /// <summary>Automatic mode, plan shown: the next click creates the stack.</summary>
    private async Task<ComponentHarness<ModuleAddPage>> ReadyToCreateAsync()
    {
        Known(Docker());
        Calls(ApiResponse<ModuleAnswerDto>.Ok(new ModuleAnswerDto.Done(JsonSerializer.Deserialize<JsonElement>(PlanJson))));
        _Api.AddModuleAsync(Arg.Any<ModuleAddRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ModuleInvitationDto>.Ok(new ModuleInvitationDto { Id = "m1", Token = "secret-token", Expires = DateTimeOffset.UnixEpoch }));
        _Api.RemoveModuleAsync("m1", false, Arg.Any<CancellationToken>()).Returns(new ApiResponse<bool> { Success = true });
        var page = await PageAsync<ModuleAddPage>();
        await page.InvokeAsync("LoadAsync");
        await page.InvokeAsync("Pick", ModuleProducts.Of("haproxy"));
        var form = page.Field<ModuleInstallForm>("_Form")!;
        form.DockerPlace = "docker-1";
        (form.Places[0].Name, form.Places[0].Address) = ("Proxy 1", "https://192.0.2.61:8443");
        await page.InvokeAsync("ContinueAsync");
        Assert.That(page.Html, Does.Contain("Ce qui sera créé").And.Contain("Créer la pile"));
        return page;
    }

    private void Known(params ModuleDto[] modules) => _Api.GetLinkedModulesAsync(Arg.Any<CancellationToken>())
        .Returns(ApiResponse<ModulesDto>.Ok(new ModulesDto { Items = modules, Core = "wss://192.0.2.10:7424/tunnel", Authority = "aa" }));

    private void Production()
    {
        var site = Site("prod", "Main site", DatacenterProtection.Production);
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Site("lab", "Lab", DatacenterProtection.Test), site]));
        _Api.GetDatacenterAsync("prod", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(site));
    }

    private void Passkeys(ApiResponse<PasskeysDto> answer) => _Api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(answer);

    private void Calls(ApiResponse<ModuleAnswerDto> answer) => _Api.CallModuleAsync(Arg.Any<ModuleCallRequest>(), Arg.Any<CancellationToken>()).Returns(answer);

    private static ModuleDto Linked(string name, ModuleHealthDto? health = null) => new()
    {
        Id = name, Name = name, Product = "haproxy", Picked = "haproxy", State = ModuleState.Reachable,
        Places = [new ModulePlaceDto { Id = "p", Label = "Proxy 1", Health = health ?? new ModuleHealthDto.Up() }]
    };

    private static ModuleDto Docker() => new()
    {
        Id = "docker", Name = "Docker", Product = "docker", Picked = "docker", State = ModuleState.Reachable, Places = [new ModulePlaceDto { Id = "docker-1", Label = "Host 1" }],
        Functions = [.. new[] { ModuleInstall.FileFunction, ModuleInstall.InstallFunction }.Select(f => new ModuleFunctionDto { Name = f, Standing = ModuleStanding.Yes })]
    };

    private static DatacenterDto Site(string id, string name, DatacenterProtection protection) =>
        new() { Id = id, Name = name, ApiUrl = "https://192.0.2.1:8006", TokenId = "wilco@pve!wilco", Protection = protection };

    private static ModuleDto Calling() => new()
    {
        Id = "m1", Name = "Proxy", Product = "haproxy", Picked = "haproxy", State = ModuleState.AwaitsLink,
        Invitation = new ModuleInvitationStateDto { Request = "r", Code = "AB12-CD34" },
        Functions =
        [
            new ModuleFunctionDto { Name = "site.list", Kind = ModuleKind.Read, Ticked = true, Digest = "1" },
            new ModuleFunctionDto { Name = "site.delete", Kind = ModuleKind.Danger, Digest = "2" }
        ]
    };

    private Task<ComponentHarness<T>> PageAsync<T>(IReadOnlyDictionary<string, object>? parameters = null) where T : class, IComponent =>
        ComponentHarness<T>.CreateAsync(new ServiceCollection()
            .AddSingleton(_Api).AddSingleton(_Js).AddSingleton(new PublicSettingsState(_Api)).AddSingleton<IToastService>(new ToastService())
            .AddSingleton<IDialogService>(new DialogService()).AddSingleton(new ArmingGate())
            .AddSingleton(new HubService(new ConfigurationBuilder().Build(), null!, _Api, new PublicSettingsState(_Api), NullLogger<HubService>.Instance)).AddSingleton(new UiState()).AddSingleton<NavigationManager>(new TestNavigation())
            .BuildServiceProvider(), parameters);

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://wilco.example/", "https://wilco.example/modules");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
