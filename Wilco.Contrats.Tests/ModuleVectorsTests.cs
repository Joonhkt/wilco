using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wilco.Contrats.Modules;

namespace Wilco.Contrats.Tests;

/// <summary>
///     The vectors of contract 3 printed by the other implementation, each played again on the types of this one: read strictly, and written back alike.
///     What only a module judges (its approvals, its counts) is read here, never judged.
/// </summary>
[TestFixture]
public sealed class ModuleVectorsTests
{
    private const string Module = "backup-1a2b3c";
    private static readonly JsonElement _Vectors = ReadVectors();
    private static readonly long _Now = Content("keys").GetProperty("now").GetInt64();

    // A signature in advance has no type here yet: the core neither writes nor reads one.
    private static readonly string[] _InAdvance = ["write-passkey-scope", "root-refused-scope-2", "root-scope", "schedule-run", "refusal-schedule-between-runs"];

    private static readonly Function[] _Functions =
        [.. ModuleJson.Read<Hello>(Utf8(Content("hello"), "payload"))!.Declaration.Functions, .. Declared(Content("place-declaration")).Functions];

    private static JsonElement ReadVectors()
    {
        using var file = typeof(ModuleVectorsTests).Assembly.GetManifestResourceStream("module-vectors.json")!;
        using var json = JsonDocument.Parse(file);
        return json.RootElement.Clone();
    }

    private static JsonElement Content(string name) => _Vectors.EnumerateArray().Single(v => v.GetProperty("name").GetString() == name).GetProperty("content");

    private static IEnumerable<string> With(string field) =>
        _Vectors.EnumerateArray().Where(v => v.GetProperty("content") is { ValueKind: JsonValueKind.Object } content && content.TryGetProperty(field, out _))
            .Select(v => v.GetProperty("name").GetString()!);

    private static IEnumerable<string> Orders() => With("outcome");
    private static IEnumerable<string> Answers() => With("answer");
    private static IEnumerable<string> ShownPasskeys() => With("passkeys");
    private static IEnumerable<string> ArgumentDigests() => With("digest");

    private static string Text(JsonElement content, string field) => content.GetProperty(field).GetString()!;

    private static byte[] Utf8(JsonElement content, string field) => Encoding.UTF8.GetBytes(Text(content, field));

    private static Declaration Declared(JsonElement content) => ModuleJson.Read<Declaration>(Encoding.UTF8.GetBytes(
        $$"""{"product":"small","maker":"Example","version":"1.0","places":[],"functions":{{content.GetProperty("functions").GetRawText()}}}"""))!;

    private static T ReadAndWrittenAlike<T>(byte[] json) where T : class
    {
        var read = ModuleJson.Read<T>(json);
        Assert.That(read, Is.Not.Null, typeof(T).Name);
        Assert.That(JsonNode.DeepEquals(JsonNode.Parse(ModuleJson.Write(read!)), JsonNode.Parse(json)), Is.True, Encoding.UTF8.GetString(ModuleJson.Write(read!)));
        return read!;
    }

    private static bool IsSigned(string key, string signed, string signature)
    {
        var core = Content("keys").GetProperty("coreKey");
        Assert.That(key, Is.EqualTo(Text(core, "id")));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Base64Url.DecodeFromChars(Text(core, "public")), out _);
        return ecdsa.VerifyData(Base64Url.DecodeFromChars(signed), Base64Url.DecodeFromChars(signature), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    [TestCaseSource(nameof(Orders))]
    public void Order_WhenPlayedAgain_ShouldBeTheSameBytesAndHaveItsOutcome(string name)
    {
        var content = Content(name);
        var envelope = ModuleJson.Read<Envelope>(Utf8(content, "envelope"))!;
        var outcome = ReadAndWrittenAlike<Outcome>(Utf8(content, "outcome"));
        var signed = Base64Url.DecodeFromChars(envelope.Order);
        var order = ModuleJson.Read<Order>(signed);

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetString(ModuleJson.Write(envelope)), Is.EqualTo(Text(content, "envelope")));
            Assert.That(Encoding.UTF8.GetString(signed), Is.EqualTo(Text(content, "signedText")));
            Assert.That(IsSigned(envelope.Key, envelope.Order, envelope.Signature), Is.EqualTo(name != "refusal-bad-signature"));
            Assert.That(order, _InAdvance.Contains(name) ? Is.Null : Is.Not.Null);
        });
        if (order is null)
            return;

        Assert.That(Encoding.UTF8.GetString(ModuleJson.Write(order)), Is.EqualTo(Text(content, "signedText")));
        Assert.That(outcome.Number, Is.EqualTo(order.Number));
        if (order.Proof is Proof.Signed proof && content.TryGetProperty("passkey", out var passkey))
            Assert.That(Convert.ToHexStringLower(proof.Challenge(order.Module)!), Is.EqualTo(Text(passkey, "challengeHex")));
        if (name != "refusal-bad-signature")
            Assert.That(RefusalOf(order), Is.EqualTo(outcome.Answer is Answer.Refused { Code: not (Refusal.NotArmed or Refusal.AlreadySeen or Refusal.Busy) and var code } ? code : null));
        // The end of a stream has no data.
        if (outcome.Answer is Answer.Done { Data.ValueKind: not JsonValueKind.Null } && !order.DryRun && Known(order) is { Result: var shape })
            Assert.That(outcome.Answer.Fits(shape), Is.True);
    }

    private static Function? Known(Order order) => _Functions.FirstOrDefault(f => f.Name == order.Function && f.Version == order.Version);

    // Only what the contract alone tells, in the order of a module.
    private static Refusal? RefusalOf(Order order)
    {
        if (order.Module != Module)
            return Refusal.NotForMe;
        if (order.Expires < _Now)
            return Refusal.Expired;
        if (order.Function is ModuleContract.Revoke or ModuleContract.AnnouncePasskeys or ModuleContract.RemovePasskey)
            return null;
        if (Known(order) is not { } function)
            return Refusal.UnknownFunction;
        if (order.Place is not (Module or "pbs-1" or "lab"))
            return Refusal.UnknownPlace;
        return function.FaultOf(order.Arguments) is null ? null : Refusal.BadArgument;
    }

    [TestCaseSource(nameof(Answers))]
    public void Answer_WhenGivenByAModule_ShouldBeReadWhole(string name)
    {
        var content = Content(name);
        var outcome = ReadAndWrittenAlike<Outcome>(Encoding.UTF8.GetBytes($$"""{"number":"0","answer":{{content.GetProperty("answer").GetRawText()}},"milliseconds":0}"""));
        Assert.That(outcome.Answer, name.StartsWith("kit-", StringComparison.Ordinal) ? Is.TypeOf<Answer.Done>() : Is.Not.TypeOf<Answer.Done>());
        Assert.That(outcome.Answer!.Fits(Shape.Values), Is.True);
    }

    [Test]
    public void Hello_WhenPlayedAgain_ShouldBeSoundAndWrittenBackAlike()
    {
        var hello = ReadAndWrittenAlike<Hello>(Utf8(Content("hello"), "payload"));
        Assert.That(hello.Contracts, Does.Contain(ModuleContract.Number));
        Assert.That(hello.Declaration.Fault(), Is.Null);
        Assert.That(Declared(Content("place-declaration")).Fault(), Is.Null);
    }

    [TestCase("health", ProofBy.Core)]
    [TestCase("health-needs-secret", ProofBy.Passkey)]
    public void Health_WhenPlayedAgain_ShouldBeWrittenBackAlike(string name, ProofBy proof) =>
        Assert.That(ReadAndWrittenAlike<AllHealth>(Utf8(Content(name), "payload")).Proof, Is.EqualTo(proof));

    [TestCaseSource(nameof(ShownPasskeys))]
    public void Passkeys_WhenShownByAModule_ShouldBeWrittenBackAlike(string name)
    {
        var health = ReadAndWrittenAlike<AllHealth>(Encoding.UTF8.GetBytes($$"""{"places":{},"proof":"passkey","passkeys":{{Content(name).GetProperty("passkeys").GetRawText()}}}"""));
        Assert.That(health.Passkeys!.Trusted.Concat(health.Passkeys.Waiting).Select(p => p.Fingerprint), Is.Not.Empty.And.All.Matches<string>(Digests.IsPasskey));
    }

    [Test]
    public void OfPasskey_WhenTheVector_ShouldBeItsFingerprint()
    {
        var passkey = Content("passkey-fingerprint");
        Assert.That(Digests.OfPasskey(Text(passkey, "id"), Base64Url.DecodeFromChars(Text(passkey, "publicKey")), Text(passkey, "person"), passkey.GetProperty("admin").GetBoolean()),
            Is.EqualTo(Text(passkey, "fingerprint")));
    }

    [TestCaseSource(nameof(ArgumentDigests))]
    public void OfArguments_WhenTheVectors_ShouldBeTheirDigests(string name) =>
        Assert.That(Digests.OfArguments(Content(name).GetProperty("arguments").EnumerateObject().ToDictionary(a => a.Name, a => a.Value)), Is.EqualTo(Text(Content(name), "digest")));

    [Test]
    public void LinkCode_WhenTheRequestOfAModule_ShouldBeTheCodeOnBothSides()
    {
        using var authority = X509Certificate2.CreateFromPem(Text(Content("link-request-answer").GetProperty("body").GetProperty("data"), "ca"));
        var code = Content("link-code");
        foreach (var asked in (JsonElement[])[Content("link-request").GetProperty("body"), Content("first-link-files").GetProperty("request.json")])
        {
            var declaration = Base64Url.DecodeFromChars(Text(asked, "declaration"));
            var key = CertificateRequest.LoadSigningRequestPem(Text(asked, "request"), HashAlgorithmName.SHA256).PublicKey.ExportSubjectPublicKeyInfo();
            Assert.That(declaration, Is.EqualTo(Utf8(Content("link-request"), "declarationText")));
            Assert.That(ReadAndWrittenAlike<Declaration>(declaration).Fault(), Is.Null);
            Assert.That(Convert.ToHexStringLower(key), Is.EqualTo(Text(code, "publicKeyHex")));
            Assert.That(Convert.ToHexStringLower(authority.RawData), Is.EqualTo(Text(code, "authorityHex")));
            Assert.That(Digests.LinkCode(key, authority.RawData, declaration), Is.EqualTo(Text(code, "code")));
        }

        Assert.That(Convert.ToHexStringLower(SHA256.HashData(authority.RawData)), Is.EqualTo(Text(Content("link-request-answer"), "authorityFingerprintOfTheCommand")));
    }

    [Test]
    public void KeyAnnouncement_WhenPlayedAgain_ShouldBeTheSameBytesAndBeAccepted()
    {
        var content = Content("core-key-announcement");
        var envelope = SerialisationContrat.LireEnveloppe(Utf8(content, "envelope"))!;
        var core = Content("keys").GetProperty("coreKey");
        using var keys = new TrousseauCles();
        keys.Ajouter(Text(core, "id"), Base64Url.DecodeFromChars(Text(core, "public")));

        Assert.That(keys.Accepter(envelope, DateTimeOffset.FromUnixTimeSeconds(_Now), out var announcement), Is.EqualTo(IssueAnnonce.Acceptee));
        Assert.That(Encoding.UTF8.GetString(SerialisationContrat.Ecrire(announcement!)), Is.EqualTo(Text(content, "signedText")));
        Assert.That(Encoding.UTF8.GetString(SerialisationContrat.Ecrire(envelope)), Is.EqualTo(Text(content, "envelope")));
    }

    [Test]
    public void Outcome_WhenAskedAfterACut_ShouldSayThatItWasNeverSeen()
    {
        var content = Content("ask-outcome");
        var asked = Frame(Text(content, "frameHex"), 5);
        var never = ReadAndWrittenAlike<Outcome>(Utf8(content, "answerNeverSeen"));
        Assert.That((never.Number, never.Answer), Is.EqualTo((Encoding.UTF8.GetString(asked), (Answer?)null)));
        Assert.That(Frame(Text(content, "answerFrameHex"), 6), Is.EqualTo(Utf8(content, "answerNeverSeen")));
    }

    [Test]
    public void Frames_WhenOnTheChannelOfTheOrders_ShouldHoldTheirPayload()
    {
        Assert.That(Frame(Text(Content("hello"), "frameHex"), 1), Is.EqualTo(Utf8(Content("hello"), "payload")));
        Assert.That(Frame(Text(Content("health"), "frameHex"), 14), Is.EqualTo(Utf8(Content("health"), "payload")));
        Assert.That(Frame(Text(Content("health-question"), "frameHex"), 13), Is.Empty);
    }

    // Channel 0, then the type.
    private static byte[] Frame(string hex, byte type)
    {
        var bytes = Convert.FromHexString(hex);
        Assert.That(bytes[..5], Is.EqualTo(new byte[] { 0, 0, 0, 0, type }));
        return bytes[5..];
    }

    [TestCase("stream-log")]
    [TestCase("stream-terminal")]
    public void Stream_WhenPlayedAgain_ShouldBeFramesOfTheContract(string name)
    {
        foreach (var hex in Content(name).EnumerateArray().Select(f => Text(f, "frameHex")).Where(f => !f.Contains(' ', StringComparison.Ordinal)))
        {
            var frame = CodecTrames.Lire(Convert.FromHexString(hex))!.Value;
            Assert.That(Convert.ToHexStringLower(CodecTrames.Ecrire(frame)), Is.EqualTo(hex));
            Assert.That(frame.Type, Is.AnyOf(TypeTrame.Resultat, TypeTrame.Donnees, TypeTrame.Credit, TypeTrame.Fermer));
            if (frame.Type == TypeTrame.Resultat)
                Assert.That(ReadAndWrittenAlike<Outcome>(frame.Charge.ToArray()).Answer, Is.TypeOf<Answer.Done>());
        }
    }

    [Test]
    public void Stream_WhenItEnds_ShouldSayWhyOrNothing()
    {
        var ended = CodecTrames.Lire(Convert.FromHexString(Text(Content("stream-terminal-end-of-signature"), "frameHex")))!.Value;
        Assert.That((ended.Type, Encoding.UTF8.GetString(ended.Charge.Span)), Is.EqualTo((TypeTrame.Fermer, "the time that was signed is over")));
        var file = Content("stream-file");
        Assert.That(CodecTrames.Lire(Convert.FromHexString(Text(file, "last")))!.Value.Charge.ToArray(), Is.EqualTo(new[] { (byte)DrapeauxDonnees.Fin, (byte)'A' }));
        Assert.That(CodecTrames.Lire(Convert.FromHexString(Text(file, "end")))!.Value is { Type: TypeTrame.Fermer, Charge.Length: 0 }, Is.True);
    }
}
