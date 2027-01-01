using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Entities.Models;
using Wilco.Api.LinkedModules;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>The vectors of contract 3 that are bodies of the routes and files of the first link: the others are played by <c>Wilco.Contrats.Tests</c>.</summary>
[TestFixture]
public sealed class LinkVectorsTests
{
    private static readonly JsonSerializerOptions _Strict = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonElement _Vectors = ReadVectors();

    private static JsonElement ReadVectors()
    {
        using var file = typeof(LinkVectorsTests).Assembly.GetManifestResourceStream("module-vectors.json")!;
        using var json = JsonDocument.Parse(file);
        return json.RootElement.Clone();
    }

    private static JsonElement Of(string name, params ReadOnlySpan<string> path)
    {
        var found = _Vectors.EnumerateArray().Single(v => v.GetProperty("name").GetString() == name).GetProperty("content");
        foreach (var field in path)
            found = found.GetProperty(field);
        return found;
    }

    private static T ReadAndWrittenAlike<T>(JsonElement json) where T : class
    {
        var read = json.Deserialize<T>(_Strict)!;
        Assert.That(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(read, _Strict), JsonNode.Parse(json.GetRawText())), Is.True, typeof(T).Name);
        return read;
    }

    [Test]
    public void Enrolment_WhenPlayedAgain_ShouldBeReadAndWrittenAlike()
    {
        var asked = ReadAndWrittenAlike<ModuleEnrolmentRequest>(Of("link-request", "body"));
        ReadAndWrittenAlike<ModuleEnrolmentDto>(Of("link-request-answer", "body", "data"));
        Assert.That(ReadAndWrittenAlike<ModulePickUpRequest>(Of("link-certificate", "request", "body")).Reach.Values, Is.EquivalentTo(new[] { ModuleReach.Up, ModuleReach.Down }));
        Assert.That(ReadAndWrittenAlike<ModulePickUpDto>(Of("link-certificate", "answerWhileWaiting", "data")).State, Is.EqualTo("waiting"));
        Assert.That(ReadAndWrittenAlike<ModulePickUpDto>(Of("link-certificate", "answerRefused", "data")).State, Is.EqualTo("refused"));

        var ready = ReadAndWrittenAlike<ModulePickUpDto>(Of("link-certificate", "answerReady", "data"));
        using var certificate = X509Certificate2.CreateFromPem(ready.Certificate!);
        var key = certificate.PublicKey.ExportSubjectPublicKeyInfo();
        var id = Of("link-certificate", "moduleId").GetString()!;
        Assert.That(key, Is.EqualTo(CertificateRequest.LoadSigningRequestPem(asked.Request, HashAlgorithmName.SHA256).PublicKey.ExportSubjectPublicKeyInfo()));
        Assert.That(Liaison.PorteLaMarque(id, key), Is.True);
        Assert.That((ready.CoreKeyId, ready.CoreKey), Is.EqualTo((Of("keys", "coreKey", "id").GetString(), Of("keys", "coreKey", "public").GetString())));
        Assert.That(Base64Url.IsValid(ready.CoreKey), Is.True);
    }

    [Test]
    public void FirstLinkFiles_WhenPlayedAgain_ShouldBeReadAndWrittenAlike()
    {
        ReadAndWrittenAlike<FirstLinks.Asked>(Of("first-link-files", "request.json"));
        Assert.That(ReadAndWrittenAlike<ModulePickUpDto>(Of("first-link-files", "link.json")).State, Is.EqualTo("ready"));
        Assert.That(ReadAndWrittenAlike<ModulePickUpDto>(Of("first-link-files", "link.json when refused")).State, Is.EqualTo("refused"));
    }
}
