using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wilco.Contrats.Modules;

namespace Wilco.Contrats.Tests;

/// <summary>Contract 3, against the vectors shared with the other implementations.</summary>
[TestFixture]
public sealed class ModuleContractTests
{
    private static readonly JsonElement _Vectors = ReadVectors();

    private static JsonElement ReadVectors()
    {
        using var file = typeof(ModuleContractTests).Assembly.GetManifestResourceStream("module-orders.json")!;
        using var json = JsonDocument.Parse(file);
        return json.RootElement.Clone();
    }

    private static string Text(string name) => _Vectors.GetProperty(name).GetString()!;

    private static byte[] OrderOf(string name) =>
        Base64Url.DecodeFromChars(_Vectors.GetProperty("orders").EnumerateArray().Single(o => o.GetProperty("name").GetString() == name)
            .GetProperty("envelope").GetProperty("order").GetString());

    private static Dictionary<string, JsonElement> Arguments(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static Function Delete(Kind kind = Kind.Danger, Shape result = Shape.Values, bool root = false) =>
        new("record.delete", 1, kind, 20, [new Parameter("record", new Accepts.Text(5)), new Parameter("count", new Accepts.Number(1, 3), true)], result, root);

    [Test]
    public void Declaration_WhenReadFromTheVectors_ShouldBeSoundAndWrittenBackAlike()
    {
        var declaration = ModuleJson.Read<Declaration>(Encoding.UTF8.GetBytes(Text("declaration")))!;
        Assert.That(declaration.Fault(), Is.Null);
        Assert.That(JsonNode.DeepEquals(JsonNode.Parse(ModuleJson.Write(declaration)), JsonNode.Parse(Text("declaration"))), Is.True);
    }

    [Test]
    public void OfFunction_WhenTheVectorOfTheDocument_ShouldBeItsDigest()
    {
        var function = new Function("record.delete", 2, Kind.Danger, 20,
        [
            new Parameter("record", new Accepts.Text(253)), new Parameter("count", new Accepts.Number(-1, 3), true), new Parameter("force", new Accepts.YesNo(), true),
            new Parameter("mode", new Accepts.Choice(["été", "b"])), new Parameter("token", new Accepts.Secret(64))
        ], Shape.Values, true, false);
        Assert.That(Digests.OfFunction(function), Is.EqualTo("4203b726ac955713d941ca9668c807afa39dbf073d2741a960dbb94327454540"));
        Assert.That(Digests.OfFunction(function with { Keys = true }), Is.EqualTo(Digests.OfFunction(function with { Keys = null })).And.Not.EqualTo(Digests.OfFunction(function)));
        Assert.That(Digests.OfFunction(function with { Root = false }), Is.Not.EqualTo(Digests.OfFunction(function)));
    }

    [Test]
    public void OfArguments_WhenTheVectors_ShouldBeTheirDigests()
    {
        foreach (var vector in _Vectors.GetProperty("arguments").EnumerateArray())
            Assert.That(Digests.OfArguments(Arguments(vector.GetProperty("arguments").GetRawText())), Is.EqualTo(vector.GetProperty("digest").GetString()));
    }

    [Test]
    public void LinkCode_WhenTheVector_ShouldBeItsCode()
    {
        var code = _Vectors.GetProperty("linkCode");
        byte[] Bytes(string name) => Base64Url.DecodeFromChars(code.GetProperty(name).GetString());
        var declaration = Encoding.UTF8.GetBytes(Text("declaration"));
        Assert.That(Digests.LinkCode(Bytes("publicKey"), Bytes("authority"), declaration), Is.EqualTo(code.GetProperty("code").GetString()));
        declaration[^2] = (byte)' ';
        Assert.That(Digests.LinkCode(Bytes("publicKey"), Bytes("authority"), declaration), Is.Not.EqualTo(code.GetProperty("code").GetString()));
    }

    [Test]
    public void Challenge_WhenTheVectors_ShouldBeWhatThePasskeySigned()
    {
        foreach (var vector in _Vectors.GetProperty("proofs").EnumerateArray())
        {
            var order = ModuleJson.Read<Order>(OrderOf(vector.GetProperty("of").GetString()!))!;
            var challenge = ((Proof.Signed)order.Proof!).Challenge(order.Module);
            Assert.That(challenge is null ? null : Convert.ToHexStringLower(challenge), Is.EqualTo(vector.GetProperty("challenge").GetString()),
                vector.GetProperty("of").GetString());
        }
    }

    [Test]
    public void OfPasskey_WhenTheVector_ShouldBeItsFingerprint()
    {
        var passkey = _Vectors.GetProperty("passkey");
        string Field(string name) => passkey.GetProperty(name).GetString()!;
        var fingerprint = Digests.OfPasskey(Field("id"), Base64Url.DecodeFromChars(Field("public")), Field("person"), passkey.GetProperty("admin").GetBoolean());
        Assert.That(fingerprint, Is.EqualTo(Field("fingerprint")));
        Assert.That(Digests.IsPasskey(fingerprint), Is.True);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("77f8-6492-7a6f-a205-951F")]
    [TestCase("77f8-6492-7a6f-a205-951f ")]
    [TestCase("77f8-6492-7a6f-a205;951f")]
    public void IsPasskey_WhenNotAFingerprint_ShouldBeFalse(string? fingerprint) => Assert.That(Digests.IsPasskey(fingerprint), Is.False);

    [TestCase("a read")]
    [TestCase("a danger signed as it is")]
    [TestCase("a danger of a key, signed by its person")]
    [TestCase("armed")]
    [TestCase("root for a key, approved by another person")]
    public void Order_WhenReadThenWritten_ShouldBeTheVeryBytesOfTheVectors(string name) =>
        Assert.That(Encoding.UTF8.GetString(ModuleJson.Write(ModuleJson.Read<Order>(OrderOf(name))!)), Is.EqualTo(Encoding.UTF8.GetString(OrderOf(name))));

    [TestCase("an unknown field")]
    [TestCase("no proof field")]
    [TestCase("no key field")]
    [TestCase("a repeated argument")]
    [TestCase("a list for an object")]
    public void Order_WhenItsFormIsWrong_ShouldBeRefused(string name) => Assert.That(ModuleJson.Read<Order>(OrderOf(name)), Is.Null);

    [Test]
    public void Proof_WhenOfAnArming_ShouldHaveItsSixFieldsAndNoOther()
    {
        const string Fields = """
            "arming":"0a","person":"ana","job":null,"place":"dns-1","count":100,"end":1766650900
            """;
        var armed = new Proof.Armed("0a", "ana", null, "dns-1", 100, 1766650900);
        var written = Encoding.UTF8.GetString(ModuleJson.Write(ModuleJson.Read<Order>(OrderOf("a read"))! with { Proof = armed }));
        Proof? Read(string fields) => ModuleJson.Read<Order>(Encoding.UTF8.GetBytes(written.Replace(Fields, fields, StringComparison.Ordinal)))?.Proof;

        Assert.That(written, Does.Contain($"\"proof\":{{{Fields}}}"));
        Assert.That(Read(Fields), Is.EqualTo(armed));
        foreach (var other in new[] { Fields + ",\"response\":\"x\"", Fields + ",\"place\":\"dns-1\"", Fields.Replace(",\"job\":null", "", StringComparison.Ordinal) })
            Assert.That(Read(other), Is.Null, other);
    }

    [Test]
    public void Envelope_WhenSigned_ShouldBeVerifiedByThePublicKeyOverTheVeryBytes()
    {
        using var key = Fabrique.NouvelleCle();
        var order = ModuleJson.Read<Order>(OrderOf("a read"))!;

        var envelope = Envelope.Of(order, new SignataireOrdres("coeur-1", key))!;

        var bytes = Base64Url.DecodeFromChars(envelope.Order);
        Assert.Multiple(() =>
        {
            Assert.That((envelope.Contract, envelope.Key), Is.EqualTo((3, "coeur-1")));
            Assert.That(bytes, Is.EqualTo(OrderOf("a read")));
            Assert.That(key.VerifyData(bytes, Base64Url.DecodeFromChars(envelope.Signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation), Is.True);
        });
    }

    [Test]
    public void Envelope_WhenTheOrderIsLongerThanAFrame_ShouldNotExist()
    {
        using var key = Fabrique.NouvelleCle();
        var order = ModuleJson.Read<Order>(OrderOf("a read"))! with { Arguments = Arguments($$"""{"a":"{{new string('é', 360_000)}}"}""") };
        Assert.That(Envelope.Of(order, new SignataireOrdres("coeur-1", key)), Is.Null);
    }

    [TestCase("""{"record":"a"}""", true)]
    [TestCase("""{"record":"a","count":3}""", true)]
    [TestCase("""{"record":"ééé"}""", false)]
    [TestCase("""{}""", false)]
    [TestCase("""{"record":"abcdef"}""", false)]
    [TestCase("""{"record":"a\u0000"}""", false)]
    [TestCase("""{"record":"\ud800"}""", false)]
    [TestCase("""{"record":1}""", false)]
    [TestCase("""{"record":null}""", false)]
    [TestCase("""{"record":"a","count":4}""", false)]
    [TestCase("""{"record":"a","count":1.5}""", false)]
    [TestCase("""{"record":"a","count":1.0}""", false)]
    [TestCase("""{"record":"a","path":"/etc"}""", false)]
    public void FaultOf_WhenArgumentsAreJudged_ShouldHoldTheirLimits(string arguments, bool sound) =>
        Assert.That(Delete().FaultOf(Arguments(arguments)), sound ? Is.Null : Is.Not.Null);

    [TestCase(ModuleContract.ChangePlace, """{"record":"a","count":""}""", true)]
    [TestCase(ModuleContract.ChangePlace, """{"record":"a","count":"3"}""", false)]
    [TestCase("place.add", """{"record":"a","count":""}""", false)]
    public void FaultOf_WhenAnArgumentIsTakenAwayFromAPlace_ShouldOnlyBeToChangeIt(string function, string arguments, bool sound) =>
        Assert.That((Delete() with { Name = function }).FaultOf(Arguments(arguments)), sound ? Is.Null : Is.Not.Null);

    [Test]
    public void Fault_WhenADeclarationHasOne_ShouldRefuseItWhole()
    {
        var place = new Place("dns-1", "Main DNS", Protection.Production);
        var sound = new Declaration("dns-example", "Example", "1.0", [place], [Delete()]);
        Assert.That(sound.Fault(), Is.Null);
        Declaration[] wrong =
        [
            sound with { Product = "Dns" }, sound with { Maker = "a\nb" }, sound with { Version = " " }, sound with { Places = [place, place] },
            sound with { Places = [place with { Label = "a\nb" }] }, sound with { Places = [place with { Label = new string('é', 41) }] },
            sound with { Functions = [Delete(), Delete()] }, sound with { Functions = [Delete() with { Name = "../x" }] },
            sound with { Functions = [Delete() with { Name = ModuleContract.Revoke }] }, sound with { Functions = [Delete() with { Name = ModuleContract.AnnouncePasskeys }] },
            sound with { Functions = [Delete() with { Name = ModuleContract.RemovePasskey }] }, sound with { Functions = [Delete() with { Seconds = 121 }] },
            sound with { Functions = [Delete(Kind.Read, Shape.Terminal)] }, sound with { Functions = [Delete(Kind.Read, root: true)] },
            sound with { Functions = [Delete() with { Parameters = [new Parameter("a", new Accepts.Text(ModuleContract.LongestText + 1))] }] },
            sound with { Functions = [null!] }, sound with { Places = [null!] }
        ];
        Assert.That(wrong.Where(w => w.Fault() is null), Is.Empty);
    }

    [TestCase("""{"places":{"a":{"state":"up","version":"1"},"b":{"state":"up","version":null},"c":{"state":"down","why":"x"},"d":{"state":"needs-secret","missing":["p"]}},"proof":"core"}""", true)]
    [TestCase("""{"places":{},"proof":"passkey"}""", true)]
    [TestCase("""{"places":{},"proof":"core","passkeys":{"fixed":false,"trusted":[],"waiting":[{"id":"a","person":"ann","name":"Key","admin":true,"fingerprint":"77f8-6492-7a6f-a205-951f"}]}}""", true)]
    [TestCase("""{"places":{},"proof":"core","passkeys":{"fixed":false,"trusted":[]}}""", false)]
    [TestCase("""{"places":{},"proof":"core","passkeys":{"fixed":false,"trusted":[],"waiting":[{"id":"a","person":"ann","name":"Key","admin":true}]}}""", false)]
    [TestCase("""{"places":{}}""", false)]
    [TestCase("""{"places":{},"proof":"none"}""", false)]
    [TestCase("""{"places":{},"proof":null}""", false)]
    [TestCase("""{"places":{"a":{"state":"Up"}},"proof":"core"}""", false)]
    [TestCase("""{"places":{"a":{"state":"down"}},"proof":"core"}""", false)]
    [TestCase("""{"places":{"a":{"why":"x"}},"proof":"core"}""", false)]
    [TestCase("""{"places":{},"proof":"core","more":1}""", false)]
    public void Health_WhenRead_ShouldFollowTheContract(string json, bool read) =>
        Assert.That(ModuleJson.Read<AllHealth>(Encoding.UTF8.GetBytes(json)), read ? Is.Not.Null : Is.Null);

    [TestCase("""{"number":"0","answer":null,"milliseconds":0}""", true)]
    [TestCase("""{"number":"0","answer":{"state":"refused","code":"not-armed","text":"x"},"milliseconds":0}""", true)]
    [TestCase("""{"number":"0","answer":{"state":"refused","code":"NotArmed","text":"x"},"milliseconds":0}""", false)]
    [TestCase("""{"number":"0","answer":{"state":"refused","code":7,"text":"x"},"milliseconds":0}""", false)]
    [TestCase("""{"number":"0","answer":{"state":"done"},"milliseconds":0}""", false)]
    [TestCase("""{"number":"0","answer":{"state":"done","data":{"a":"\ud800"}},"milliseconds":0}""", false)]
    [TestCase("""{"number":"0","milliseconds":0}""", false)]
    public void Outcome_WhenRead_ShouldFollowTheContract(string json, bool read) =>
        Assert.That(ModuleJson.Read<Outcome>(Encoding.UTF8.GetBytes(json)), read ? Is.Not.Null : Is.Null);

    [Test]
    public void ToString_WhenAnOrderCarriesASecret_ShouldHideIt()
    {
        var order = ModuleJson.Read<Order>(OrderOf("a danger signed as it is"))! with { Arguments = Arguments("""{"password":"s3cret"}""") };
        Assert.That(order.ToString() + order.Proof + new Answer.Done(order.Arguments["password"]), Does.Not.Contain("s3cret").And.Not.Contain(((Proof.Signed)order.Proof!).Response));
    }
}
