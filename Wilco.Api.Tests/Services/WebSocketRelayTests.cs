using System.Net.WebSockets;
using Entities.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Flux;

namespace Wilco.Api.Tests.Services;

/// <summary>WebSocket relay of the consoles: what the browser receives when one of the two sides goes down.</summary>
[TestFixture]
public sealed class WebSocketRelayTests
{
    [Test]
    public async Task Close_ShouldNotSendFrenchReason()
    {
        using var broken = new ScriptedSocket(throwOnReceive: true);
        using var browser = new ScriptedSocket(throwOnReceive: false);

        await WebSocketRelay.RunAsync(broken, browser, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(browser.ClosedWith, Is.EqualTo(WebSocketCloseStatus.EndpointUnavailable));
            Assert.That(browser.ClosedDescription, Is.EqualTo(WebSocketRelay.InterruptedReason), "un code, pas un texte français");
            Assert.That(WebSocketRelay.ReasonText(browser.ClosedDescription), Is.EqualTo("Connexion interrompue"));
            using var _ = new CultureScope("en");
            Assert.That(WebSocketRelay.ReasonText(browser.ClosedDescription), Is.EqualTo("Connection interrupted"));
            Assert.That(WebSocketRelay.ReasonText("Durée maximale atteinte"), Is.EqualTo("Durée maximale atteinte"), "autre motif : tel quel");
        });
    }

    [Test]
    public async Task Close_WhenTheSignatureEnds_ShouldSayItInTheLanguageOfThePerson()
    {
        using var signed = new SocketSigne(new SilentSocket(), DateTimeOffset.UtcNow, TimeProvider.System);
        using var browser = new ScriptedSocket(throwOnReceive: false);

        await WebSocketRelay.RunAsync(signed, browser, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(browser.ClosedDescription, Is.EqualTo(WebSocketRelay.SignatureEndedReason));
            Assert.That(WebSocketRelay.ReasonText(browser.ClosedDescription), Is.EqualTo("Durée signée écoulée : rouvrez pour signer à nouveau"));
            using var _ = new CultureScope("en");
            Assert.That(WebSocketRelay.ReasonText(browser.ClosedDescription), Is.EqualTo("Signed time is over: open it again to sign again"));
        });
    }

    private sealed class ScriptedSocket(bool throwOnReceive) : WebSocket
    {
        private WebSocketState _State = WebSocketState.Open;

        public WebSocketCloseStatus? ClosedWith { get; private set; }

        public string? ClosedDescription { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => ClosedWith;

        public override string? CloseStatusDescription => ClosedDescription;

        public override WebSocketState State => _State;

        public override string? SubProtocol => null;

        public override void Abort() => _State = WebSocketState.Aborted;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            (ClosedWith, ClosedDescription, _State) = (closeStatus, statusDescription, WebSocketState.CloseSent);
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (throwOnReceive)
                throw new WebSocketException("coupé");
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null!;
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
