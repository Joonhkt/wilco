using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Tunnel;
using Wilco.Contrats;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>Modules of contract 3 through the real listener: their enrolment, their tunnel, their end. The far side is written here, by hand.</summary>
[TestFixture]
public sealed class ModuleListenerTests
{
    private static readonly TimeSpan _Limit = TimeSpan.FromSeconds(60);

    private string _Folder = null!;
    private AcInterne _Authority = null!;
    private X509Certificate2 _CoreCertificate = null!;
    private ClesCoeur _Keys = null!;
    private ServiceEnrolement _Connectors = null!;
    private ModuleHub _Hub = null!;
    private ModuleLinks _Links = null!;
    private WebApplication _Core = null!;
    private Uri _Address = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Folder = Directory.CreateTempSubdirectory("wilco-modules-").FullName;
        _Authority = AcInterne.Creer(DateTimeOffset.UtcNow);
        _CoreCertificate = _Authority.EmettreCoeur(["localhost"], DateTimeOffset.UtcNow);
        _Keys = ClesCoeur.ChargerOuCreer(null, TimeProvider.System);
        _Connectors = Enrolments("connecteurs.json");
        _Hub = new ModuleHub(new ModuleHouse.Kept([]), null, TimeProvider.System);
        _Links = new ModuleLinks(Enrolments("modules.json"), _Hub);
        var registry = new RegistreConnecteurs(TimeProvider.System, NullLoggerFactory.Instance);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0,
            l => l.UseHttps(EcouteurTunnel.Https(_CoreCertificate, _Authority.Certificat, TimeProvider.System))));
        _Core = builder.Build();
        _Core.UseWebSockets();
        _Core.Run(c => EcouteurTunnel.TraiterAsync(c, registry, _Authority.Certificat, TimeProvider.System, Trame.TailleMaxDefaut, NullLogger.Instance, _Connectors, _Keys,
            _Links));
        await _Core.StartAsync();
        _Address = new Uri($"wss://localhost:{new Uri(_Core.Urls.First()).Port}/tunnel");
    }

    [TearDown]
    public async Task TearDown()
    {
        await _Core.DisposeAsync();
        _Hub.Dispose();
        _Keys.Dispose();
        _CoreCertificate.Dispose();
        _Authority.Dispose();
        Directory.Delete(_Folder, true);
    }

    [Test]
    public async Task ModuleTunnel_WhenOpen_ShouldCarrySignedOrdersTheirAnswersAndTheHealth()
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);
        var call = CallAsync("record.add");

        var envelope = ModuleJson.Read<Envelope>(await NextAsync(socket, ModuleFrame.Order) ?? [])!;
        var bytes = Base64Url.DecodeFromChars(envelope.Order);
        using var core = ECDsa.Create();
        core.ImportSubjectPublicKeyInfo(_Keys.ClePublique, out int _);
        Assert.That((envelope.Key, envelope.Contract), Is.EqualTo((_Keys.Kid, 3)));
        Assert.That(core.VerifyData(bytes, Base64Url.DecodeFromChars(envelope.Signature), HashAlgorithmName.SHA256), Is.True);
        var order = ModuleJson.Read<Order>(bytes)!;
        Assert.That((order.Module, order.Place, order.Function, order.Version), Is.EqualTo((id, "dns-1", "record.add", 1)));
        Assert.That(order.Arguments["record"].GetString(), Is.EqualTo("www"));
        Assert.That(order.Expires - order.Issued, Is.EqualTo(60));
        await TellAsync(socket, ModuleFrame.Outcome, $$$"""{"number":"{{{order.Number}}}","answer":{"state":"done","data":{"ok":true}},"milliseconds":3}""");
        Assert.That(((Answer.Done)await call.WaitAsync(_Limit)).Data.GetRawText(), Is.EqualTo("""{"ok":true}"""));

        // Asked, not signed: health changes nothing.
        var asked = _Hub.HealthAsync(id, CancellationToken.None);
        Assert.That(await NextAsync(socket, ModuleFrame.AskHealth), Is.Empty);
        await TellAsync(socket, ModuleFrame.Health, """{"places":{"dns-1":{"state":"up","version":"4.1"}},"proof":"passkey"}""");
        Assert.That((await asked.WaitAsync(_Limit)).Health["dns-1"], Is.EqualTo(new Health.Up("4.1")));
    }

    [Test]
    public async Task ModuleTunnel_WhenAStreamIsOpen_ShouldCarryItOnAChannelOfItsOwn()
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);
        await using var stream = await StreamAsync();
        var order = await StreamedAsync(socket, 1);

        await TellAsync(socket, ModuleFrame.Data, "\u0002one", 1);
        Assert.That(Encoding.UTF8.GetString((await stream.ReadAsync(CancellationToken.None))!.Value.Span), Is.EqualTo("one"));
        Assert.That(await NextAsync(socket, ModuleFrame.Credit, 1), Is.EqualTo(new byte[] { 0, 0, 0, 1 }));
        await TellAsync(socket, ModuleFrame.Outcome, $$$"""{"number":"{{{order.Number}}}","answer":{"state":"done","data":null},"milliseconds":3}""");
        await TellAsync(socket, ModuleFrame.Close, "", 1);
        Assert.That(await stream.ReadAsync(CancellationToken.None), Is.Null);
        Assert.That(await stream.OutcomeAsync().WaitAsync(_Limit), Is.TypeOf<Answer.Done>());

        // Another channel each time; the core says that it leaves, and what still comes is not a fault.
        var other = await StreamAsync();
        await StreamedAsync(socket, 2);
        await other.DisposeAsync();
        Assert.That(await NextAsync(socket, ModuleFrame.Close, 2), Is.Empty);
        await TellAsync(socket, ModuleFrame.Data, "\u0002late", 2);

        // Nobody waits for a stream whose tunnel ended.
        await using var last = await StreamAsync();
        await StreamedAsync(socket, 3);
        var read = last.ReadAsync(CancellationToken.None).AsTask();
        socket.Abort();
        Assert.That(await read.WaitAsync(_Limit), Is.Null);
    }

    // The first byte of the data: 1 for a text, 2 for the end of a message.
    [Test]
    public async Task ModuleTunnel_WhenSomethingIsTypedInAStream_ShouldCarryItWithTheSizeOfTheWindow()
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);
        await using var stream = await StreamAsync();
        await StreamedAsync(socket, 1);

        await stream.ResizeAsync(120, 40, CancellationToken.None);
        Assert.That(Encoding.UTF8.GetString((await NextAsync(socket, ModuleFrame.Data, 1))!), Is.EqualTo("\u0003{\"columns\":120,\"rows\":40}"));
        await stream.WriteAsync("ls\r"u8.ToArray(), CancellationToken.None);
        Assert.That(Encoding.UTF8.GetString((await NextAsync(socket, ModuleFrame.Data, 1))!), Is.EqualTo("\u0002ls\r"));

        // A long paste goes in several parts, and only the last one ends the message.
        await stream.WriteAsync(Encoding.UTF8.GetBytes(new string('a', CanalFlux.TailleSegment) + "b"), CancellationToken.None);
        var first = await NextAsync(socket, ModuleFrame.Data, 1);
        Assert.That((first![0], first.Length), Is.EqualTo(((byte)0, CanalFlux.TailleSegment + 1)));
        Assert.That(Encoding.UTF8.GetString((await NextAsync(socket, ModuleFrame.Data, 1))!), Is.EqualTo("\u0002b"));

        await TellAsync(socket, ModuleFrame.Close, "", 1);
        Assert.That(await stream.ReadAsync(CancellationToken.None), Is.Null);
        await Assert.ThatAsync(() => stream.WriteAsync("ls"u8.ToArray(), CancellationToken.None), Throws.InstanceOf<IOException>());
    }

    [TestCase(7, 1u)]
    [TestCase(3, 1u)]
    [TestCase(7, 2u)]
    public async Task ModuleTunnel_WhenDataComesForNoStream_ShouldEnd(int kind, uint channel)
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);
        // One that is open, for a frame that is out of the contract on any channel.
        await using var stream = kind == 3 || channel > 1 ? await StreamAsync() : null;
        if (stream is not null)
            await StreamedAsync(socket, 1);

        await TellAsync(socket, (ModuleFrame)kind, "\u0002x", channel);

        Assert.That(await NextAsync(socket, ModuleFrame.Order), Is.Null);
    }

    // The outcome is asked for on the new tunnel; the order does not leave again.
    [Test]
    public async Task ModuleTunnel_WhenCutInTheMiddleOfAChange_ShouldAskAboutItAndNeverSendItAgain()
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        Task<Answer> call;
        byte[] order;
        using (var first = await OpenAsync(id, certificate))
        {
            call = CallAsync("record.add");
            order = (await NextAsync(first, ModuleFrame.Order))!;
            first.Abort();
        }

        await UntilAsync(async () => await StateAsync(id) == ModuleState.Unreachable);
        using var socket = await OpenAsync(id, certificate);
        var number = Encoding.UTF8.GetString((await NextAsync(socket, ModuleFrame.AskOutcome))!);
        await TellAsync(socket, ModuleFrame.AskedOutcome, $$"""{"number":"{{number}}","answer":{"state":"failed","code":"disk-full","text":""},"milliseconds":3}""");
        Assert.That(await call.WaitAsync(_Limit), Is.TypeOf<Answer.Failed>());

        // The next order is another one.
        var next = CallAsync("record.list");
        Assert.That(await NextAsync(socket, ModuleFrame.Order), Is.Not.EqualTo(order));
        Assert.That(next.IsCompleted, Is.False);
    }

    // Its certificate is not admitted any more, on the open tunnel as on a new one.
    [Test]
    public async Task RemoveAsync_WhenTheModuleIsConnected_ShouldCutItForGood()
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);

        await _Links.RemoveAsync(id);

        Assert.That(await NextAsync(socket, ModuleFrame.Order), Is.Null);
        Assert.That((await Assert.CatchAsync(() => ConnectAsync(certificate)))!.Message, Does.Contain("403"));
        Assert.That(await StateAsync(id), Is.Null);
        Assert.That(_Links.Enrolments.Trouver(id)!.Etat, Is.EqualTo(EtatEnrolement.Revoque));
    }

    // A connector is not a module: what it declares is not read. Nor is a module a connector.
    [Test]
    public async Task TraiterAsync_WhenTheHelloIsOfTheOtherKind_ShouldServeNeither()
    {
        var (enrolment, token) = _Connectors.Creer("Production", ["dc1"], "admin")!.Value;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.That(_Connectors.Demander(token, Request(key)), Is.Not.Null);
        using var connector = WithKey(_Connectors.Lier(enrolment.Id, "admin")!.Certificat!, key);
        using (var socket = await ConnectAsync(connector))
        {
            await TellAsync(socket, ModuleFrame.Hello, HelloText());
            Assert.That(await NextAsync(socket, ModuleFrame.Order), Is.Null);
        }

        Assert.That(await _Hub.AllAsync(CancellationToken.None), Is.Empty);

        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var module = await ConnectAsync(certificate);
        await TellAsync(module, ModuleFrame.Hello, Encoding.UTF8.GetString(SerialisationContrat.Ecrire(new Bonjour(id, [VersionsContrat.Courante], "1", "x", null))));
        Assert.That(await NextAsync(module, ModuleFrame.Order), Is.Null);
        Assert.That(await StateAsync(id), Is.EqualTo(ModuleState.Unreachable));
    }

    /// <summary>Its certificate is good, and nobody looks it up: what a core whose modules are closed does.</summary>
    [Test]
    public async Task TraiterAsync_WhenTheModulesAreClosed_ShouldRefuseALinkedOne()
    {
        var (_, certificate) = await EnrolAsync();
        using var _1 = certificate;
        _Links = null!;
        using var socket = new ClientWebSocket();
        socket.Options.ClientCertificates = [certificate];
        socket.Options.RemoteCertificateValidationCallback = (_, core, _, _) => CertificatsTunnel.Valider((X509Certificate2)core!, _Authority.Certificat, DateTimeOffset.UtcNow);
        socket.Options.CollectHttpResponseDetails = true;

        await Assert.ThrowsAsync<WebSocketException>(async () => await socket.ConnectAsync(_Address, CancellationToken.None));

        Assert.That(socket.HttpStatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    // A module of another contract is not served, however well formed its hello is. It reads why, even when it said more than its hello meanwhile.
    [TestCase(2)]
    [TestCase(4)]
    public async Task HelloAsync_WhenTheContractIsAnotherOne_ShouldNotServeTheModuleAndSayWhy(int contract)
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await ConnectAsync(certificate);
        await TellAsync(socket, ModuleFrame.Hello, HelloText(contract));
        for (var i = 0; i < 20; i++)
        {
            await TellAsync(socket, ModuleFrame.Health, new string(' ', 16 * 1024));
            await Task.Delay(10);
        }

        Assert.That(await NextAsync(socket, ModuleFrame.Order), Is.Null);
        Assert.That((socket.CloseStatus, socket.CloseStatusDescription), Is.EqualTo((WebSocketCloseStatus.PolicyViolation, "hello of contract 3 expected")));
        Assert.That(await StateAsync(id), Is.EqualTo(ModuleState.Unreachable));
    }

    // Refused, it is not listened to for ever.
    [Test]
    public async Task RefuseAsync_WhenTheModuleNeverStopsTalking_ShouldCutIt()
    {
        var (_, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await ConnectAsync(certificate);
        await TellAsync(socket, ModuleFrame.Hello, HelloText(4));
        var frame = new string(' ', 256 * 1024);
        var told = 0;
        Assert.That(async () =>
        {
            for (; told < 1000; told++)
                await TellAsync(socket, ModuleFrame.Health, frame);
        }, Throws.InstanceOf<WebSocketException>());
        // 64 MiB: what is read at most, and all that the two systems hold back.
        Assert.That(told, Is.LessThan(256));
    }

    [TestCase(3, "", TestName = "ModuleTunnel_WhenAFrameIsOutOfTheContract_ShouldEnd(type)")]
    [TestCase(4, """{"number":"1","answer":null,"milliseconds":3,"more":1}""", TestName = "ModuleTunnel_WhenAFrameIsOutOfTheContract_ShouldEnd(field)")]
    [TestCase(2, "{}", TestName = "ModuleTunnel_WhenAFrameIsOutOfTheContract_ShouldEnd(direction)")]
    public async Task ModuleTunnel_WhenAFrameIsOutOfTheContract_ShouldEnd(int kind, string text)
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);
        await TellAsync(socket, (ModuleFrame)kind, text);
        Assert.That(await NextAsync(socket, ModuleFrame.Order), Is.Null);
        await UntilAsync(async () => await StateAsync(id) == ModuleState.Unreachable);
    }

    [Test]
    public async Task SendAsync_WhenTheKeyOfTheCoreChanged_ShouldAnnounceItBeforeTheOrder()
    {
        var (id, certificate) = await EnrolAsync();
        using var _ = certificate;
        using var socket = await OpenAsync(id, certificate);
        var announced = _Keys.Renouveler(TimeSpan.FromDays(1));
        var call = CallAsync("record.list");
        Assert.That(SerialisationContrat.LireEnveloppe((await NextAsync(socket, ModuleFrame.KeyAnnouncement))!), Is.EqualTo(announced));
        Assert.That(ModuleJson.Read<Envelope>((await NextAsync(socket, ModuleFrame.Order))!)!.Key, Is.EqualTo(_Keys.Kid));
        Assert.That(call.IsCompleted, Is.False);
    }

    [Test]
    public async Task LinkAsync_WhenTheCodeIsWrongTooManyTimes_ShouldCancelTheEnrolment()
    {
        var (id, ticket, code, _) = await RequestAsync();
        var acceptance = await AllOfAsync(id);
        for (var i = 0; i < ServiceEnrolement.MostWrongCodes; i++)
            Assert.That(await ModuleHouse.RefusalOf(_Links.LinkAsync(id, i == 0 ? null : "0000-0000-0000", acceptance, "admin", CancellationToken.None)),
                Is.EqualTo(ModuleErrorCodes.NotWaiting));
        Assert.That(await ModuleHouse.RefusalOf(_Links.LinkAsync(id, code, acceptance, "admin", CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.NotWaiting));
        Assert.That((await _Links.PickUpAsync(ticket, new Dictionary<string, bool>(), CancellationToken.None)).Etat, Is.EqualTo(ReponseRetrait.Refuse));
    }

    [Test]
    public async Task RequestAsync_WhenTheDeclarationIsRefused_ShouldLeaveNoTokenBehind()
    {
        var (enrolment, token) = await _Links.InviteAsync("Our DNS", new Origin(null, "", null), null, "admin", CancellationToken.None);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Task<(string, ReponseDemande)?> AskAsync(string declaration) =>
            _Links.RequestAsync(token, Request(key), Base64Url.EncodeToString(Encoding.UTF8.GetBytes(declaration)), CancellationToken.None);
        // Not even read: the token still waits.
        Assert.That(await ModuleHouse.RefusalOf(AskAsync("{}")), Is.EqualTo(ModuleErrorCodes.BadDeclaration));
        Assert.That(_Links.Enrolments.Trouver(enrolment.Id)!.Etat, Is.EqualTo(EtatEnrolement.AttenteDemande));
        Assert.That(await ModuleHouse.RefusalOf(AskAsync(DeclarationText().Replace("record.add", "scope.revoke", StringComparison.Ordinal))),
            Is.EqualTo(ModuleErrorCodes.BadDeclaration));
        Assert.That(_Links.Enrolments.Trouver(enrolment.Id)!.Etat, Is.EqualTo(EtatEnrolement.Annule));
        Assert.That(await AskAsync(DeclarationText()), Is.Null);
    }

    private ServiceEnrolement Enrolments(string file) =>
        new(_Authority, Path.Combine(_Folder, file), TimeProvider.System, NullLogger<ServiceEnrolement>.Instance);

    private static Declaration Declared => ModuleHouse.Declaration("dns-1", Protection.Production) with
    {
        Functions =
        [
            ModuleHouse.Function("record.list", Kind.Read), ModuleHouse.Function("record.add", Kind.Change),
            ModuleHouse.Function("record.follow", Kind.Read) with { Result = Shape.Log }
        ]
    };

    private static string DeclarationText() => Encoding.UTF8.GetString(ModuleJson.Write(Declared));

    private static string HelloText(int contract = 3) => Encoding.UTF8.GetString(ModuleJson.Write(new Hello([contract], Declared)));

    private static string Request(ECDsa key) => new CertificateRequest("CN=module", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();

    private static X509Certificate2 WithKey(string certificate, ECDsa key)
    {
        using var alone = X509Certificate2.CreateFromPem(certificate);
        using var both = alone.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(both.Export(X509ContentType.Pkcs12), null);
    }

    private async Task<Acceptance> AllOfAsync(string id)
    {
        var module = (await _Hub.FindAsync(id, CancellationToken.None)).Module;
        return ModuleHouse.AllOf(module.Declared, module.Invitation?.Request);
    }

    private async Task<(string Id, string Ticket, string Code, ECDsa Key)> RequestAsync()
    {
        var (enrolment, token) = await _Links.InviteAsync("Our DNS", new Origin(null, "", null), null, "admin", CancellationToken.None);
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = Encoding.UTF8.GetBytes(DeclarationText());
        var declared = Base64Url.EncodeToString(bytes);
        var requested = (await _Links.RequestAsync(token, Request(key), declared, CancellationToken.None))!.Value;
        Assert.That(await _Links.RequestAsync(token, Request(key), declared, CancellationToken.None), Is.Null, "the token serves once");
        var code = Digests.LinkCode(key.ExportSubjectPublicKeyInfo(), _Authority.Certificat.RawData, bytes);
        Assert.That(_Links.Enrolments.Trouver(enrolment.Id)!.Code, Is.EqualTo(code));
        return (requested.Id, requested.Answer.Retrait, code, key);
    }

    /// <summary>The whole way of a new module, a person comparing the code.</summary>
    private async Task<(string Id, X509Certificate2 Certificate)> EnrolAsync()
    {
        var (id, ticket, code, key) = await RequestAsync();
        using var _ = key;
        var reach = new Dictionary<string, bool> { ["dns-1"] = true, ["other"] = true };
        Assert.That((await _Links.PickUpAsync(ticket, reach, CancellationToken.None)).Etat, Is.EqualTo(ReponseRetrait.Attente));
        Assert.That((await _Hub.FindAsync(id, CancellationToken.None)).Reach, Is.EqualTo(new Dictionary<string, bool> { ["dns-1"] = true }));
        var linked = await _Links.LinkAsync(id, code, await AllOfAsync(id), "admin", CancellationToken.None);
        var picked = await _Links.PickUpAsync(ticket, reach, CancellationToken.None);
        Assert.That(picked.Etat, Is.EqualTo(ReponseRetrait.Pret));
        return (linked, WithKey(picked.Certificat!, key));
    }

    private Task<Answer> CallAsync(string function) =>
        _Hub.CallAsync(ModuleHouse.Wish(function), _ => Task.FromResult<Proof?>(null), CancellationToken.None);

    private Task<ModuleStream> StreamAsync() =>
        _Hub.OpenAsync(ModuleHouse.Wish("record.follow"), _ => Task.FromResult<Proof?>(null), CancellationToken.None);

    /// <summary>The next order, on the channel of its stream.</summary>
    private static async Task<Order> StreamedAsync(ClientWebSocket socket, uint channel) =>
        ModuleJson.Read<Order>(Base64Url.DecodeFromChars(ModuleJson.Read<Envelope>((await NextAsync(socket, ModuleFrame.Order, channel))!)!.Order))!;

    private async Task<ModuleState?> StateAsync(string id) => (await _Hub.AllAsync(CancellationToken.None)).FirstOrDefault(v => v.Module.Id == id)?.State;

    private async Task<ClientWebSocket> ConnectAsync(X509Certificate2 certificate)
    {
        var socket = new ClientWebSocket();
        socket.Options.ClientCertificates = [certificate];
        socket.Options.RemoteCertificateValidationCallback = (_, core, _, _) => CertificatsTunnel.Valider((X509Certificate2)core!, _Authority.Certificat, DateTimeOffset.UtcNow);
        try
        {
            using var limit = new CancellationTokenSource(_Limit);
            await socket.ConnectAsync(_Address, limit.Token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Opens the tunnel of a linked module, and waits for the core to know it.</summary>
    private async Task<ClientWebSocket> OpenAsync(string id, X509Certificate2 certificate)
    {
        var socket = await ConnectAsync(certificate);
        await TellAsync(socket, ModuleFrame.Hello, HelloText());
        await UntilAsync(async () => await StateAsync(id) == ModuleState.Reachable);
        return socket;
    }

    private static async Task TellAsync(ClientWebSocket socket, ModuleFrame kind, string text, uint channel = 0)
    {
        byte[] frame = [0, 0, 0, (byte)channel, (byte)kind, .. Encoding.UTF8.GetBytes(text)];
        using var limit = new CancellationTokenSource(_Limit);
        await socket.SendAsync(frame, WebSocketMessageType.Binary, true, limit.Token);
    }

    /// <summary>Payload of the next frame, of this kind and channel; null: the tunnel ended.</summary>
    private static async Task<byte[]?> NextAsync(ClientWebSocket socket, ModuleFrame kind, uint channel = 0)
    {
        using var limit = new CancellationTokenSource(_Limit);
        var buffer = new byte[ModuleTunnel.Largest];
        var length = 0;
        try
        {
            while (true)
            {
                var part = await socket.ReceiveAsync(buffer.AsMemory(length), limit.Token);
                if (part.MessageType == WebSocketMessageType.Close)
                    return null;
                length += part.Count;
                if (part.EndOfMessage)
                    break;
            }
        }
        catch (WebSocketException)
        {
            return null;
        }

        Assert.That((BinaryPrimitives.ReadUInt32BigEndian(buffer), (ModuleFrame)buffer[4]), Is.EqualTo((channel, kind)));
        return buffer[5..length];
    }

    private static async Task UntilAsync(Func<Task<bool>> isSo)
    {
        using var limit = new CancellationTokenSource(_Limit);
        while (!await isSo())
            await Task.Delay(20, limit.Token);
    }
}
