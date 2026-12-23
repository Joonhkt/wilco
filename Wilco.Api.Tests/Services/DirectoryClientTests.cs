using System.Net.Sockets;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Services;

/// <summary>Unreachable directory: the reason stated plainly (unknown name, closed port, timeout, no route).</summary>
[TestFixture]
public sealed class DirectoryClientTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UnreachableReason_WhenSilentAddress_ShouldSayHowLongItWaited", UnreachableReason_WhenSilentAddress_ShouldSayHowLongItWaited),
            ("""UnreachableReason_WhenSocketFails_ShouldSayWhy (SocketError.HostNotFound, "nom inconnu du DNS")""", () => UnreachableReason_WhenSocketFails_ShouldSayWhy(SocketError.HostNotFound, "nom inconnu du DNS")),
            ("""UnreachableReason_WhenSocketFails_ShouldSayWhy (SocketError.ConnectionRefused, "port 636 fermé")""", () => UnreachableReason_WhenSocketFails_ShouldSayWhy(SocketError.ConnectionRefused, "port 636 fermé")),
            ("""UnreachableReason_WhenSocketFails_ShouldSayWhy (SocketError.TimedOut, "délai dépassé")""", () => UnreachableReason_WhenSocketFails_ShouldSayWhy(SocketError.TimedOut, "délai dépassé")),
            ("""UnreachableReason_WhenSocketFails_ShouldSayWhy (SocketError.HostUnreachable, "aucune route vers le serveur")""", () => UnreachableReason_WhenSocketFails_ShouldSayWhy(SocketError.HostUnreachable, "aucune route vers le serveur")),
            ("UnreachableReason_WhenCancelledByTheTimer_ShouldSayTimedOut", UnreachableReason_WhenCancelledByTheTimer_ShouldSayTimedOut),
            ("UnreachableReason_WhenUnknownError_ShouldSayNothing", UnreachableReason_WhenUnknownError_ShouldSayNothing));

        void UnreachableReason_WhenSilentAddress_ShouldSayHowLongItWaited() =>
            // Without this: 20 s of waiting, then "Directory unreachable (10.255.255.1)." without a reason.
            Assert.That(DirectoryClient.UnreachableReason(new TimeoutException("Connect Error"), 636, 20), Is.EqualTo("pas de réponse en 20 s (pare-feu ?)"));

        void UnreachableReason_WhenSocketFails_ShouldSayWhy(SocketError code, string expected) =>
            Assert.That(DirectoryClient.UnreachableReason(new IOException("ldap", new SocketException((int)code)), 636), Is.EqualTo(expected));

        void UnreachableReason_WhenCancelledByTheTimer_ShouldSayTimedOut() =>
            Assert.That(DirectoryClient.UnreachableReason(new OperationCanceledException(), 636), Is.EqualTo("délai dépassé"));

        void UnreachableReason_WhenUnknownError_ShouldSayNothing() =>
            Assert.That(DirectoryClient.UnreachableReason(new InvalidOperationException("?"), 636), Is.Null);
    }
}
