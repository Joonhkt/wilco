using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Entities;

/// <summary>JSON of the modules, as the document of the contract writes it.</summary>
[TestFixture]
public sealed class ModulesDtoTests
{
    private static readonly JsonSerializerOptions _Web = new(JsonSerializerDefaults.Web);

    [Test]
    public void Module_WhenWrittenThenRead_ShouldUseTheNamesOfTheContract()
    {
        var json = JsonSerializer.Serialize(new ModuleDto
        {
            State = ModuleState.AwaitsLink,
            Invitation = new ModuleInvitationStateDto { Reach = new Dictionary<string, ModuleReach> { ["dns-1"] = ModuleReach.Up } },
            Places = [new ModulePlaceDto { Id = "dns-1", Health = new ModuleHealthDto.NeedsSecret(["password"]) }],
            Functions = [new ModuleFunctionDto { Name = "record.add", Kind = ModuleKind.Change, Parameters = [JsonSerializer.SerializeToElement(new { name = "a" })] }]
        }, _Web);

        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Contain("\"state\":\"awaits-link\"").And.Contain("\"dockerPlace\":null").And.Contain("\"reach\":{\"dns-1\":\"up\"}"));
            Assert.That(json, Does.Contain("\"protection\":\"production\"").And.Contain("{\"state\":\"needs-secret\",\"missing\":[\"password\"]}"));
            Assert.That(json, Does.Contain("\"kind\":\"change\",\"declaredKind\":\"danger\"").And.Contain("\"standing\":\"new\"").And.Contain("[{\"name\":\"a\"}]"));
            Assert.That(JsonSerializer.Serialize(JsonSerializer.Deserialize<ModuleDto>(json, _Web), _Web), Is.EqualTo(json));
        });
    }

    [TestCase("""{"state":"up","version":"4.1"}""")]
    [TestCase("""{"state":"up","version":null}""")]
    [TestCase("""{"state":"down","why":"timeout"}""")]
    [TestCase("""{"state":"unknown"}""")]
    public void Health_WhenReadThenWritten_ShouldBeTheSame(string json) =>
        Assert.That(JsonSerializer.Serialize(JsonSerializer.Deserialize<ModuleHealthDto>(json, _Web), _Web), Is.EqualTo(json));

    [TestCase("""{"state":"done","data":[{"Id":1}]}""")]
    [TestCase("""{"state":"started","task":"backup-7"}""")]
    [TestCase("""{"state":"refused","code":"busy","text":"x"}""")]
    [TestCase("""{"state":"failed","code":"disk-full","text":"x"}""")]
    public void Answer_WhenReadThenWritten_ShouldBeTheSame(string json)
    {
        var response = $$"""{"success":true,"data":{{json}},"error":null}""";
        Assert.That(JsonSerializer.Serialize(JsonSerializer.Deserialize<ApiResponse<ModuleAnswerDto>>(response, _Web), _Web), Is.EqualTo(response));
    }

    [Test]
    public void Choice_WhenItsKindIsMissingOrANumber_ShouldNeverBeLighter()
    {
        Assert.That(JsonSerializer.Deserialize<ModuleChoiceDto>("""{"name":"a"}""", _Web)!.Kind, Is.EqualTo(ModuleKind.Danger));
        Assert.That(() => JsonSerializer.Deserialize<ModuleChoiceDto>("""{"kind":0}""", _Web), Throws.TypeOf<JsonException>());
    }

    [Test]
    public void ToString_WhenItCarriesASecret_ShouldHideIt()
    {
        var secret = JsonSerializer.SerializeToElement("s3cret");
        object[] all =
        [
            new ModuleInvitationDto { Token = "s3cret" }, new ModuleProofDto { Response = "s3cret" }, new ModuleEnrolmentRequest { Token = "s3cret" },
            new ModuleEnrolmentDto { Ticket = "s3cret" }, new ModulePickUpRequest { Ticket = "s3cret" },
            new ModuleCallRequest { Arguments = new Dictionary<string, JsonElement> { ["a"] = secret }, Proof = new ModuleProofDto { Response = "s3cret" } }
        ];
        Assert.That(all.Select(x => x.ToString()), Has.None.Contains("s3cret"));
    }
}
