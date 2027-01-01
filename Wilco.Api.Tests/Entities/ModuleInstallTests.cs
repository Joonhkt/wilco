using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Installation of a module: what is asked of the Docker module, and how its plan is shown.</summary>
[TestFixture]
public sealed class ModuleInstallTests
{
    private const string Plan = """
        {
          "stack": "wilco-proxy", "compose": "services: {}", "digest": "d1",
          "flows": [
            {"key": "core", "from": "module", "to": "192.0.2.10:7424", "protocol": "tcp", "why": "link"},
            {"key": "product", "from": "module", "to": "192.0.2.61:8443", "protocol": "tcp", "why": "manage"},
            {"key": "registry", "from": "module", "to": "registry.example:443", "protocol": "tcp", "why": "image"}
          ],
          "steps": [
            {"key": "flows", "text": "Open"}, {"key": "file", "text": "Write", "command": "cat > compose.yaml"},
            {"key": "enrol", "text": "Link", "command": "docker compose run --rm module enrol"},
            {"key": "secrets", "text": "Secrets", "command": "cd /opt/wilco-proxy\ndocker compose run --rm module secret set proxy-1 NAME"}
          ]
        }
        """;

    [TestCase("Proxy Lyon 01", "proxy-lyon-01")]
    [TestCase("  Pare-feu d'été ", "pare-feu-d-ete")]
    [TestCase("***", "")]
    public void Slug_WhenAnyName_ShouldBeAPlainIdentifier(string name, string expected) => Assert.That(ModuleInstall.Slug(name), Is.EqualTo(expected));

    [Test]
    public void Slug_WhenTooLong_ShouldStayWithinTheLimit() => Assert.That(ModuleInstall.Slug(new string('a', 39) + " bcd"), Is.EqualTo(new string('a', 39)));

    [Test]
    public void Faults_WhenFormIsEmpty_ShouldNameEachField()
    {
        var form = new ModuleInstallForm { Mode = ModuleMode.Remote };

        Assert.Multiple(() =>
        {
            Assert.That(ModuleInstall.Faults(form, needsImage: true).Keys, Is.EquivalentTo(new[] { "name", "image", "server", "server-address", "place-0-name", "place-0-address" }));
            form.Mode = ModuleMode.Automatic;
            Assert.That(ModuleInstall.Faults(form, needsImage: false).Keys, Is.EquivalentTo(new[] { "name", "docker", "place-0-name", "place-0-address" }));
        });
    }

    [TestCase("")]
    [TestCase("""{"tokenId": "a"}""")]
    public void Faults_WhenFormIsComplete_ShouldBeEmpty(string more)
    {
        var form = Form(ModuleMode.Remote);
        form.Places[0].More = more;
        form.Image = "registry.example/module@sha256:" + new string('a', 64);

        Assert.That(ModuleInstall.Faults(form, needsImage: true), Is.Empty);
    }

    [TestCase("[]")]
    [TestCase("{")]
    [TestCase("""{"address": "https://192.0.2.99"}""")]
    [TestCase("""{"a": 1, "a": 2}""")]
    public void Faults_WhenProductSettingsAreNotAnObjectOfTheirOwn_ShouldRefuseThem(string more)
    {
        var form = Form(ModuleMode.ByHand);
        form.Places[0].More = more;

        Assert.That(ModuleInstall.Faults(form, needsImage: false).Keys, Is.EqualTo(new[] { "place-0-more" }));
    }

    [Test]
    public void Faults_WhenTwoPlacesHaveTheSameIdentifier_ShouldRefuseTheSecond()
    {
        var form = Form(ModuleMode.ByHand);
        form.Places.Add(new ModulePlaceEntry { Name = "proxy 1", Address = "https://192.0.2.62" });

        Assert.That(ModuleInstall.Faults(form, needsImage: false).Keys, Is.EqualTo(new[] { "place-1-name" }));
    }

    [Test]
    public void FileCall_WhenAProduct_ShouldGiveTheArgumentsOfTheContract()
    {
        var form = Form(ModuleMode.Remote);
        form.Places[0].More = """{"tokenId": "reader"}""";

        var call = ModuleInstall.FileCall(form, "docker-1", "192.0.2.10:7424", "AA:BB");

        Assert.Multiple(() =>
        {
            Assert.That((call.Place, call.Function), Is.EqualTo(("docker-1", "module.file")));
            Assert.That(call.Arguments.ToDictionary(a => a.Key, a => a.Value.GetString()), Is.EquivalentTo(new Dictionary<string, string?>
            {
                ["name"] = "proxy", ["core"] = "192.0.2.10:7424", ["authority"] = "aabb", ["product"] = "haproxy", ["mode"] = "remote",
                ["places"] = """[{"id":"proxy-1","label":"Proxy 1","protection":"test","address":"https://192.0.2.61:8443","tokenId":"reader"}]"""
            }));
        });
    }

    [Test]
    public void InstallCall_WhenAnotherModule_ShouldGiveItsImageTheDigestShownAndTheToken()
    {
        var form = Form(ModuleMode.Automatic);
        (form.Picked, form.Image) = (null, "registry.example/module@sha256:0");

        var arguments = ModuleInstall.InstallCall(form, "docker-1", "core:7424", "aa", ReadPlan(), "token-1").Arguments;

        Assert.Multiple(() =>
        {
            Assert.That(arguments.Keys, Is.EquivalentTo(new[] { "name", "core", "authority", "places", "image", "digest", "token" }));
            Assert.That(arguments["digest"].GetString(), Is.EqualTo("d1"));
            Assert.That(arguments["token"].GetString(), Is.EqualTo("token-1"));
        });
    }

    [TestCase("wss://192.0.2.10:7424/tunnel", "192.0.2.10:7424")]
    [TestCase("wss://[2001:db8::1]:7424/tunnel", "[2001:db8::1]:7424")]
    [TestCase(null, null)]
    [TestCase("not an address", null)]
    public void Tunnel_WhenAddressGiven_ShouldKeepHostAndPort(string? core, string? expected) => Assert.That(ModuleInstall.Tunnel(core), Is.EqualTo(expected));

    [Test]
    public void DockerPlaces_WhenInstalling_ShouldAskForBothFunctionsAccepted()
    {
        var writes = Docker("writes", ModuleInstall.FileFunction);
        var installs = Docker("installs", ModuleInstall.FileFunction, ModuleInstall.InstallFunction);
        ModuleDto[] modules = [writes, installs, installs with { Id = "off", State = ModuleState.Unreachable }];

        Assert.Multiple(() =>
        {
            Assert.That(ModuleInstall.DockerPlaces(modules, install: false).Select(d => d.Module.Id), Is.EqualTo(new[] { "writes", "installs" }));
            Assert.That(ModuleInstall.DockerPlaces(modules, install: true).Select(d => d.Module.Id), Is.EqualTo(new[] { "installs" }));
        });
    }

    [Test]
    public void ReadPlan_WhenAnotherShape_ShouldBeNull() =>
        Assert.Multiple(() =>
        {
            Assert.That(ReadPlan().Stack, Is.EqualTo("wilco-proxy"));
            Assert.That(ModuleInstall.ReadPlan(JsonSerializer.Deserialize<JsonElement>("{}")), Is.Null);
            Assert.That(ModuleInstall.ReadPlan(JsonSerializer.Deserialize<JsonElement>("[1]")), Is.Null);
        });

    [Test]
    public void Flows_WhenPlanRead_ShouldAddTheWebAndNameThePlaces()
    {
        var form = Form(ModuleMode.Remote);

        var flows = ModuleInstall.Flows(ReadPlan(), form, new Uri("https://wilco.example/"));

        Assert.Multiple(() =>
        {
            Assert.That(flows.Select(f => (f.Key, f.Address, f.Port)), Is.EqualTo(new[]
            {
                ("web", "wilco.example", "443"), ("core", "192.0.2.10", "7424"), ("product", "192.0.2.61", "8443"), ("registry", "registry.example", "443")
            }));
            Assert.That((flows[2].To, flows[2].Place), Is.EqualTo(("Proxy 1", "proxy-1")));
            Assert.That(ModuleInstall.Rule(flows[2], form), Is.EqualTo("TCP dmz-1 (192.0.2.50) -> Proxy 1 (192.0.2.61):8443"));
        });
    }

    [Test]
    public void State_WhenTheModuleCalled_ShouldOnlyJudgeWhatItTried()
    {
        var flows = ModuleInstall.Flows(ReadPlan(), Form(ModuleMode.Remote), new Uri("https://wilco.example/"));
        ModuleInvitationStateDto Reach(ModuleReach reach) => new() { Reach = new Dictionary<string, ModuleReach> { ["proxy-1"] = reach } };

        Assert.Multiple(() =>
        {
            Assert.That(flows.Select(f => ModuleInstall.State(f, Reach(ModuleReach.Down))),
                Is.EqualTo(new[] { ModuleFlowState.Open, ModuleFlowState.Later, ModuleFlowState.Blocked, ModuleFlowState.Open }));
            Assert.That(ModuleInstall.State(flows[2], Reach(ModuleReach.Up)), Is.EqualTo(ModuleFlowState.Open));
            Assert.That(ModuleInstall.State(flows[2], new ModuleInvitationStateDto()), Is.EqualTo(ModuleFlowState.Untried));
        });
    }

    [Test]
    public void Commands_WhenPlanRead_ShouldLeaveTheSecretsForLater() =>
        Assert.That(ModuleInstall.Commands(ReadPlan()).Select(s => s.Key), Is.EqualTo(new[] { "file", "enrol" }));

    [Test]
    public void SecretCommands_WhenANameIsNotPlain_ShouldGiveNoCommandForIt()
    {
        var place = new ModulePlaceDto { Id = "proxy-1", Health = new ModuleHealthDto.NeedsSecret(["password", "x; reboot"]) };

        Assert.Multiple(() =>
        {
            Assert.That(ModuleInstall.SecretCommands(place, ReadPlan()), Is.EqualTo(new[] { "docker compose run --rm module secret set proxy-1 password" }));
            Assert.That(ModuleInstall.SecretCommands(place, null), Is.EqualTo(new[] { "docker compose -f compose.yaml run --rm module secret set proxy-1 password" }));
            Assert.That(ModuleInstall.SecretCommands(place with { Id = "a b" }, null), Is.Empty);
            Assert.That(ModuleInstall.SecretCommands(place with { Health = new ModuleHealthDto.Up() }, null), Is.Empty);
        });
    }

    [TestCase("PBS", "pbs", null, "com.docker.compose.service=module-pbs")]
    [TestCase("PBS Lyon", "pbs", null, "wilco.module=pbs-lyon")]
    [TestCase("PBS", "pbs", "docker-1", "wilco.module=pbs")]
    [TestCase("Proxy", "haproxy", null, "wilco.module=proxy")]
    public void OnServer_WhenMadeByWilco_ShouldFindTheContainerByItsLabel(string name, string picked, string? dockerPlace, string label) =>
        Assert.That(ModuleInstall.OnServer(new ModuleDto { Name = name, Picked = picked, DockerPlace = dockerPlace }, "health"),
            Is.EqualTo($"docker exec -it $(docker ps -qf label={label}) wilco-module health"));

    [Test]
    public void OnServer_WhenMadeBySomebodyElse_ShouldAskTheContainerForItsProgram() =>
        Assert.That(ModuleInstall.OnServer(new ModuleDto { Name = "a; reboot" }, "health"),
            Is.EqualTo("docker exec -it $(docker ps -qf label=wilco.module=a-reboot) $(docker inspect -f '{{.Path}}' $(docker ps -qf label=wilco.module=a-reboot)) health"));

    [Test]
    public void Steps_WhenRemote_ShouldAddTheNetwork() =>
        Assert.Multiple(() =>
        {
            Assert.That(ModuleInstall.Steps(ModuleMode.Remote), Has.Count.EqualTo(8));
            Assert.That(ModuleInstall.Steps(ModuleMode.Automatic), Has.No.Member(ModuleStep.Flows).And.No.Member(ModuleStep.Command).And.No.Member(ModuleStep.Check));
        });

    private static ModulePlan ReadPlan() => ModuleInstall.ReadPlan(JsonSerializer.Deserialize<JsonElement>(Plan))!;

    private static ModuleInstallForm Form(ModuleMode mode)
    {
        var form = new ModuleInstallForm { Mode = mode, Picked = "haproxy", Name = "Proxy", Server = "dmz-1", ServerAddress = "192.0.2.50", DockerPlace = "docker-1" };
        (form.Places[0].Name, form.Places[0].Address, form.Places[0].Protection) = ("Proxy 1", "https://192.0.2.61:8443", ModuleProtection.Test);
        return form;
    }

    private static ModuleDto Docker(string id, params string[] functions) => new()
    {
        Id = id, State = ModuleState.Reachable, Places = [new ModulePlaceDto { Id = "h" }],
        Functions = [.. functions.Select(f => new ModuleFunctionDto { Name = f, Standing = ModuleStanding.Yes })]
    };
}
