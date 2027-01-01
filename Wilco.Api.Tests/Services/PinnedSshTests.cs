using System.Net;
using System.Net.Sockets;
using Renci.SshNet;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Services;

/// <summary>SSH connection with a remembered host key, common to the four transports: key rule, translation of errors.</summary>
[TestFixture]
public sealed class PinnedSshTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ConnectAsync_WhenPortClosed_ShouldSayUnreachableWithoutHostKey", ConnectAsync_WhenPortClosed_ShouldSayUnreachableWithoutHostKey),
            ("Accepts_WhenNoKeyRetained_ShouldTrustTheFirstKey", () => { Accepts(null, "SHA256:abc", true); return Task.CompletedTask; }),
            ("Accepts_WhenSameKey_ShouldTrust", () => { Accepts("SHA256:abc", "SHA256:abc", true); return Task.CompletedTask; }),
            ("Accepts_WhenCaseDiffers_ShouldRefuse", () => { Accepts("SHA256:abc", "SHA256:ABC", false); return Task.CompletedTask; }),
            ("Accepts_WhenOtherKey_ShouldRefuse", () => { Accepts("SHA256:abc", "SHA256:xyz", false); return Task.CompletedTask; }),
            ("Refused_WhenNoKeyRetained_ShouldNotBlame", () => { Refused(null, "SHA256:abc", false); return Task.CompletedTask; }),
            ("Refused_WhenNoKeySeen_ShouldNotBlame", () => { Refused("SHA256:abc", "", false); return Task.CompletedTask; }),
            ("Refused_WhenSameKey_ShouldNotBlame", () => { Refused("SHA256:abc", "SHA256:abc", false); return Task.CompletedTask; }),
            ("Refused_WhenOtherKey_ShouldBlameTheHostKey", () => { Refused("SHA256:abc", "SHA256:xyz", true); return Task.CompletedTask; }),
            ("Fingerprint_ShouldUseTheRetainedFormat", () => { Fingerprint_ShouldUseTheRetainedFormat(); return Task.CompletedTask; }));

        async Task ConnectAsync_WhenPortClosed_ShouldSayUnreachableWithoutHostKey()
        {
            var info = new Renci.SshNet.ConnectionInfo("127.0.0.1", ClosedPort(), "root", new PasswordAuthenticationMethod("root", "x")) { Timeout = TimeSpan.FromSeconds(5) };

            var error = await Assert.ThrowsAsync<NodeShellUnreachableException>(async () => await PinnedSsh.ConnectAsync(info, "SHA256:abc", CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(error!.HostKey, Is.Null, "aucune clé vue");
                Assert.That(error.InnerException, Is.InstanceOf<SocketException>());
            });
        }

        void Accepts(string? expected, string seen, bool accepted) => Assert.That(HostKeyRules.Accepts(expected, seen), Is.EqualTo(accepted));

        void Refused(string? expected, string seen, bool refused) => Assert.That(HostKeyRules.Refused(expected, seen), Is.EqualTo(refused));

        void Fingerprint_ShouldUseTheRetainedFormat() => Assert.That(HostKeyRules.Fingerprint("q1w2e3"), Is.EqualTo("SHA256:q1w2e3"));
    }

    /// <summary>The screens say to compare the ed25519 key of the node: it has to be the one that is asked for.</summary>
    [Test]
    public void HostKeyAlgorithms_WhenTheServerHasSeveralKeys_ShouldPreferEd25519()
    {
        var info = new Renci.SshNet.ConnectionInfo("127.0.0.1", "root", new PasswordAuthenticationMethod("root", "x"));

        Assert.That(info.HostKeyAlgorithms.Keys.First(k => !k.Contains("-cert-", StringComparison.Ordinal)), Is.EqualTo("ssh-ed25519"));
    }

    /// <summary>Free local port: opened then closed, nobody listens on it.</summary>
    private static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
