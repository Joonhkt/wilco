using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>What the Modules pages say of a module, and what they send back.</summary>
[TestFixture]
public sealed class ModuleRulesTests
{
    private static readonly DateTimeOffset _Noon = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Status_WhenModuleIsOff_ShouldNotSpeakOfItsService()
    {
        var module = Module(ModuleState.Unreachable, Place("a", new ModuleHealthDto.Down("connection refused"))) with { LastContact = _Noon };

        var status = ModuleRules.Status(module);

        Assert.Multiple(() =>
        {
            Assert.That((status.Tone, status.Label), Is.EqualTo((ModuleTone.Bad, "injoignable")));
            Assert.That(status.Detail, Does.StartWith("depuis "));
            Assert.That(status.Gesture, Is.EqualTo(ModuleGesture.None), "sans module Docker, personne ne peut le redémarrer d'ici");
            Assert.That(ModuleRules.Status(module with { DockerPlace = "docker-1" }).Gesture, Is.EqualTo(ModuleGesture.Restart));
        });
    }

    [Test]
    public void Status_WhenServiceIsDown_ShouldSayThatTheModuleIsLinked()
    {
        var module = Module(ModuleState.Reachable, Place("a", new ModuleHealthDto.Up()), Place("b", new ModuleHealthDto.Down()));

        var status = ModuleRules.Status(module);

        Assert.Multiple(() =>
        {
            Assert.That((status.Tone, status.Label, status.Gesture), Is.EqualTo((ModuleTone.Warning, "service en panne", ModuleGesture.Recheck)));
            Assert.That(status.Detail, Is.EqualTo("Place b · le module, lui, est relié"));
            Assert.That(ModuleRules.Link(module).Tone, Is.EqualTo(ModuleTone.Good));
            Assert.That(ModuleRules.Service(module.Places[1]).Tone, Is.EqualTo(ModuleTone.Warning));
        });
    }

    [Test]
    public void Status_WhenSomethingWaits_ShouldOfferOneGesture()
    {
        var linked = Module(ModuleState.Reachable, Place("a", new ModuleHealthDto.Up()));
        var invited = Module(ModuleState.Invited) with { Invitation = new ModuleInvitationStateDto { Expires = _Noon } };

        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.Status(linked), Is.EqualTo(new ModuleStatus(ModuleTone.Good, "relié")));
            Assert.That(ModuleRules.Status(linked with { Functions = [Function("site.list", standing: ModuleStanding.New)] }),
                Is.EqualTo(new ModuleStatus(ModuleTone.Good, "relié", "1 nouvelle fonction", ModuleGesture.See)));
            Assert.That(ModuleRules.Status(linked with { Functions = [Function("site.list", standing: ModuleStanding.New), Function("site.set", standing: ModuleStanding.Changed)] }).Detail,
                Is.EqualTo("2 fonctions à accepter"));
            Assert.That(ModuleRules.Status(linked with { Waiting = 1 }).Detail, Is.EqualTo("1 protection à accepter"));
            Assert.That(ModuleRules.Status(Module(ModuleState.Reachable, Place("a", new ModuleHealthDto.NeedsSecret(["password"])))).Label, Is.EqualTo("secret attendu"));
            Assert.That(ModuleRules.Status(Module(ModuleState.AwaitsLink)).Gesture, Is.EqualTo(ModuleGesture.Accept));
            Assert.That(ModuleRules.Status(Module(ModuleState.AwaitsAcceptance)).Gesture, Is.EqualTo(ModuleGesture.Accept));
            Assert.That(ModuleRules.Status(invited).Gesture, Is.EqualTo(ModuleGesture.Cancel));
        });
    }

    [Test]
    public void Acceptance_WhenModuleAwaitsItsLink_ShouldSendTheComparedCodeAndTheTickedFunctions()
    {
        var module = Module(ModuleState.AwaitsLink, Place("a", new ModuleHealthDto.Unknown(), declaredTest: true), Place("b", new ModuleHealthDto.Unknown())) with
        {
            Invitation = new ModuleInvitationStateDto { Request = "fingerprint", Code = "AB12-CD34" },
            Functions = [Function("site.list", ticked: true), Function("site.delete", ModuleKind.Danger)]
        };
        var choices = module.Functions.Select(f => new ModuleChoice(f)).ToList();
        choices[0].Kind = ModuleKind.Change;

        var request = ModuleRules.Acceptance(module, choices, ["a", "b"]);

        Assert.Multiple(() =>
        {
            Assert.That((request.Request, request.Code), Is.EqualTo(("fingerprint", "AB12-CD34")));
            Assert.That(request.Functions.Select(f => (f.Name, f.Kind, f.Digest)), Is.EqualTo(new[] { ("site.list", ModuleKind.Change, "digest-site.list") }));
            Assert.That(request.TestPlaces, Is.EqualTo(new[] { "a" }), "une place que le module ne dit pas de test reste en production");
        });
    }

    [Test]
    public void AcceptOneMore_WhenLinked_ShouldKeepWhatWasAcceptedAndNoCode()
    {
        var module = Module(ModuleState.Reachable, Place("a", new ModuleHealthDto.Up(), ModuleProtection.Test, declaredTest: true)) with
        {
            Functions = [Function("site.list", standing: ModuleStanding.Yes), Function("site.set", ModuleKind.Change), Function("site.delete", ModuleKind.Danger)]
        };

        var request = ModuleRules.AcceptOneMore(module, module.Functions[1]);

        Assert.Multiple(() =>
        {
            Assert.That(request.Functions.Select(f => f.Name), Is.EqualTo(new[] { "site.list", "site.set" }));
            Assert.That(request.TestPlaces, Is.EqualTo(new[] { "a" }));
            Assert.That(request.Code, Is.Null);
        });
    }

    [Test]
    public void KindsFrom_WhenApplied_ShouldNeverOfferALowerKind() =>
        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.KindsFrom(ModuleKind.Read).Select(k => k.Value), Is.EqualTo(new[] { ModuleKind.Read, ModuleKind.Change, ModuleKind.Danger }));
            Assert.That(ModuleRules.KindsFrom(ModuleKind.Danger).Select(k => k.Value), Is.EqualTo(new[] { ModuleKind.Danger }));
        });

    [Test]
    public void Shown_WhenTheCodeOrAFunctionChanges_ShouldDiffer()
    {
        var module = Module(ModuleState.AwaitsLink) with { Invitation = new ModuleInvitationStateDto { Code = "AB12" }, Functions = [Function("site.list")] };

        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.Shown(module with { LastContact = _Noon }), Is.EqualTo(ModuleRules.Shown(module)));
            Assert.That(ModuleRules.Shown(module with { Invitation = new ModuleInvitationStateDto { Code = "ZZ99" } }), Is.Not.EqualTo(ModuleRules.Shown(module)));
            Assert.That(ModuleRules.Shown(module with { Functions = [Function("site.list") with { Digest = "other" }] }), Is.Not.EqualTo(ModuleRules.Shown(module)));
        });
    }

    [Test]
    public void FirstRead_WhenChoosing_ShouldOnlyTakeAnAcceptedReadWithoutArgument()
    {
        var named = Function("site.get", standing: ModuleStanding.Yes) with { Parameters = [Json("""{"name":"site","type":"name"}""")] };
        var free = Function("site.list", standing: ModuleStanding.Yes) with { Parameters = [Json("""{"name":"limit","type":"number","optional":true}""")] };
        ModuleFunctionDto[] others =
        [
            Function("site.new"), Function("site.reload", ModuleKind.Change, ModuleStanding.Yes), Function("host.read", standing: ModuleStanding.Yes) with { Root = true },
            Function("host.follow", standing: ModuleStanding.Yes) with { Result = "stream" }, named
        ];

        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.FirstRead(Module(ModuleState.Reachable) with { Functions = others }), Is.Null);
            Assert.That(ModuleRules.FirstRead(Module(ModuleState.Reachable) with { Functions = [.. others, free] }), Is.EqualTo(free));
        });
    }

    [Test]
    public void Refusal_WhenTheModuleAnswersNo_ShouldQuoteIt() =>
        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Refused("exists", "stack exists")), Is.EqualTo("Le module refuse : « stack exists »"));
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Failed("io", "disk full")), Is.EqualTo("Le module n'y arrive pas : « disk full »"));
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Started("task")), Is.Null);
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Done(Json("[]"))), Is.Null);
        });

    [Test]
    public void ReadLine_WhenATable_ShouldCountItsRows() =>
        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.ReadLine(Json("[{},{}]"), TimeSpan.Zero), Does.StartWith("2 lignes lues en "));
            Assert.That(ModuleRules.ReadLine(Json("{}"), TimeSpan.Zero), Does.StartWith("lu en "));
        });

    [Test]
    public void ErrorAdvice_WhenOutcomeUnknown_ShouldNotOfferToTryAgain() =>
        Assert.That(ErrorAdvice.For(ModuleErrorCodes.OutcomeUnknown), Does.StartWith("Ne recommencez pas").And.Not.Contain("éessayez"));

    [Test]
    public void IsBase_WhenInstalledFromThePage_ShouldBeFalse()
    {
        var module = Module(ModuleState.Reachable) with { Picked = "docker" };

        Assert.Multiple(() =>
        {
            Assert.That(ModuleProducts.IsBase(module), Is.True);
            Assert.That(ModuleProducts.IsBase(module with { DockerPlace = "docker-1" }), Is.False);
            Assert.That(ModuleProducts.IsBase(module with { Picked = null, Product = "docker" }), Is.False, "ce que le module dit de lui ne donne aucune place");
            Assert.That(ModuleProducts.Of((string?)null).Id, Is.Empty);
            Assert.That(ModuleProducts.All.Select(p => p.Id), Is.Unique);
        });
    }

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private static ModuleDto Module(ModuleState state, params ModulePlaceDto[] places) =>
        new() { Id = "m1", Name = "Proxy", Product = "haproxy", Picked = "haproxy", State = state, Places = places };

    private static ModulePlaceDto Place(string id, ModuleHealthDto health, ModuleProtection protection = ModuleProtection.Production, bool declaredTest = false) =>
        new() { Id = id, Label = $"Place {id}", Health = health, Protection = protection, DeclaredTest = declaredTest };

    private static ModuleFunctionDto Function(string name, ModuleKind kind = ModuleKind.Read, ModuleStanding standing = ModuleStanding.New, bool ticked = false) =>
        new() { Name = name, Version = 1, Kind = kind, DeclaredKind = kind, Standing = standing, Ticked = ticked, Result = "table", Digest = $"digest-{name}" };
}
