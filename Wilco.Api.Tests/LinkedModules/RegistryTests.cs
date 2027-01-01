using Entities.Models;
using Wilco.Api.LinkedModules;
using Wilco.Contrats.Modules;
using static Wilco.Api.Tests.LinkedModules.ModuleHouse;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>Rules of the list of the modules (section 6 of the contract of the core).</summary>
[TestFixture]
public sealed class RegistryTests
{
    private static readonly DateTimeOffset _End = Start + TimeSpan.FromHours(1);

    /// <summary>"dns" linked, all accepted, and "new" that takes its place, whose request came.</summary>
    private static Registry Replacing(Declaration declared)
    {
        var old = Declaration("dns-1", Protection.Test);
        var registry = new Registry([Linked("dns", "Our DNS")], "the-host");
        registry.Declare("dns", old);
        registry.Accept("dns", AllOf(old));
        registry.Invite("new", "", new Origin(null, "", null), _End, "dns");
        registry.Propose("new", "request-1", declared);
        return registry;
    }

    [Test]
    public void Link_WhenAnythingIsNotWhatWasShown_ShouldLinkNothing()
    {
        var declared = Declaration("dns-1", Protection.Test);
        var shown = AllOf(declared, "request-1");
        Acceptance[] others =
        [
            shown with { Request = "request-2" }, shown with { Request = null }, With(shown, "record.add", y => y with { Version = 2 }),
            With(shown, "record.add", y => y with { Digest = "0" }), shown with { TestPlaces = ["dns-1", "dns-2"] }
        ];
        foreach (var other in others)
        {
            var registry = Replacing(declared);
            Assert.That(RefusalOf(() => registry.Link("new", "new-1", other)), Is.EqualTo(ModuleErrorCodes.DeclarationChanged));
            Assert.That((registry.Known("new-1"), registry.Known("dns") is null), Is.EqualTo(((Module?)null, false)));
            Assert.That(other.Change(registry.Find("new")), Is.Not.EqualTo(shown.Change(registry.Find("new"))), "another signature");
        }
    }

    [Test]
    public void Link_WhenAccepted_ShouldTakeThePlaceAndTheNameOfTheOther()
    {
        var declared = Declaration("dns-1", Protection.Test);
        var registry = Replacing(declared);
        Assert.That(RefusalOf(() => registry.Propose("new", "request-2", declared)), Is.EqualTo(ModuleErrorCodes.NotWaiting), "the request comes once");

        registry.Link("new", "new-1", AllOf(declared, "request-1"));

        Assert.That(registry.Known("dns"), Is.Null);
        Assert.That(registry.Known("new"), Is.Null);
        Assert.That(registry.Find("new-1").Name, Is.EqualTo("Our DNS"));
        Assert.That(registry.TargetOf("dns-1", "record.delete").Module, Is.EqualTo("new-1"));
    }

    [Test]
    public void Link_WhenAKindOfTheReplacedModuleIsLowered_ShouldBeRefused()
    {
        var understated = Changed(Declaration("dns-1", Protection.Test), 2, f => f with { Kind = Kind.Read });
        var registry = Replacing(understated);
        Assert.That(RefusalOf(() => registry.Link("new", "new-1", AllOf(understated, "request-1"))), Is.EqualTo(ModuleErrorCodes.KindLowered));

        // Raised after the other one was invited.
        var declared = Declaration("dns-1", Protection.Test);
        registry = Replacing(declared);
        registry.Accept("dns", With(AllOf(declared), "record.add", y => y with { Kind = Kind.Danger }));
        Assert.That(RefusalOf(() => registry.Link("new", "new-1", AllOf(declared, "request-1"))), Is.EqualTo(ModuleErrorCodes.KindLowered));
    }

    [TestCase("the-host", "lab", true, Protection.Test)]
    [TestCase("the-host", "lab", false, Protection.Production)]
    [TestCase("the-host", "the-host", true, Protection.Production)]
    [TestCase(null, "lab", true, Protection.Production)]
    [TestCase("", "lab", true, Protection.Production)]
    public void ProtectionOf_WhenDeclaredTest_ShouldBeProductionUntilAcceptedAndForTheHostOfWilco(string? ownHost, string place, bool isAccepted, Protection expected)
    {
        var registry = new Registry([Linked("docker", "Docker")], ownHost);
        var declared = Declaration(place, Protection.Test);
        registry.Declare("docker", declared);
        registry.Accept("docker", isAccepted ? AllOf(declared) : AllOf(declared) with { TestPlaces = [] });
        Assert.That(registry.TargetOf(place, "record.list").Protection, Is.EqualTo(expected));
    }

    [Test]
    public void Invite_WhenTheNameOrAnIdentifierIsWrong_ShouldBeRefused()
    {
        var registry = new Registry([Linked("dns", "Our DNS")], null);
        var origin = new Origin(null, "", null);
        string? Invite(string id, string name, Origin from) => RefusalOf(() => registry.Copy().Invite(id, name, from, _End, null));
        Assert.Multiple(() =>
        {
            Assert.That(Invite("new", "our dns", origin), Is.EqualTo(ModuleErrorCodes.BadName), "taken");
            Assert.That(Invite("new", "", origin), Is.EqualTo(ModuleErrorCodes.BadName));
            Assert.That(Invite("new", "a\u202Eb", origin), Is.EqualTo(ModuleErrorCodes.BadName));
            Assert.That(Invite("new", new string('a', 81), origin), Is.EqualTo(ModuleErrorCodes.BadName));
            Assert.That(Invite("dns", "New", origin), Is.EqualTo(ModuleErrorCodes.BadIdentifier));
            Assert.That(Invite("new", "New", origin with { Picked = "../x" }), Is.EqualTo(ModuleErrorCodes.BadIdentifier));
            Assert.That(Invite("new", "New", origin with { DockerPlace = "A" }), Is.EqualTo(ModuleErrorCodes.BadIdentifier));
            Assert.That(Invite("new", "New", origin with { Picked = "dns-example", DockerPlace = "docker-02" }), Is.Null);
        });
    }

    [Test]
    public void Change_WhenTheVectorOfTheDocument_ShouldBeWhatThePasskeySigns()
    {
        var yes = new Yes(2, Kind.Danger, true, "4203b726ac955713d941ca9668c807afa39dbf073d2741a960dbb94327454540");
        var acceptance = new Acceptance("ab12", new Dictionary<string, Yes> { ["record.delete"] = yes }, ["dns-1"]);
        var module = Linked("dns-0011", "DNS") with { Invitation = new Invitation(Start, "dns-0001", "ab12") };
        Assert.That(acceptance.Change(module), Is.EqualTo("module-accept dns-0011 176121132dc362149c082dfd8bc49c365d31fc7ca04b68a58459514f1feb73bf"));
    }

    [TestCase("a\nb\u200Bc", 10, "abc")]
    [TestCase("abcdef", 6, "abcdef")]
    [TestCase("abcdefg", 6, "abcde…")]
    [TestCase("ééééééé", 6, "ééééé…")]
    public void Plain_WhenATextOfAModuleIsShown_ShouldHideNothingAndBeCut(string text, int most, string expected) =>
        Assert.That(Registry.Plain(text, most), Is.EqualTo(expected));
}
