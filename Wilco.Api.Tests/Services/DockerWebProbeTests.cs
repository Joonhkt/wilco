using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Web interface of the published ports: real servers on the loopback (http, self-signed https, non-web protocol, closed port),
///     any port number.
/// </summary>
[TestFixture]
public sealed class DockerWebProbeTests
{
    [Test]
    public async Task MarkAsync_ShouldFindHttpAndSelfSignedHttpsOnAnyPortAndNothingElse()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var http = Serve(async (stream, token) =>
        {
            await ReadRequestAsync(stream, token);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
        }, cts.Token);
        var redis = Serve(async (stream, token) => await stream.WriteAsync("-ERR unknown command\r\n"u8.ToArray(), token), cts.Token);
        using var certificate = SelfSigned();
        var https = Serve(async (stream, token) =>
        {
            await using var ssl = new SslStream(stream);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
            await ReadRequestAsync(ssl, token);
            await ssl.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
        }, cts.Token);
        var closed = FreePort();

        // Every port answers or refuses at once: the delay of a trial, as long as the test itself, decides nothing.
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(DockerSettings.WebProbeSeconds).Returns(30);
        var probe = new DockerWebProbe(settings, TimeProvider.System, Options.Create(new WilcoOptions()));
        var container = new DockerContainerDto
        {
            Id = "c1", Name = "app", Image = "app", State = "running", Status = "Up",
            Ports =
            [
                Port(http.Port), Port(https.Port), Port(redis.Port), Port(closed), new DockerPortDto { ContainerPort = 6379 },
                new DockerPortDto { HostPort = http.Port, ContainerPort = 53, Protocol = "udp" }
            ]
        };

        var marked = (await probe.MarkAsync("127.0.0.1", [container], probe: true, cts.Token)).Single().Ports;
        var cached = (await probe.MarkAsync("127.0.0.1", [container], probe: false, cts.Token)).Single().Ports;

        Assert.Multiple(() =>
        {
            Assert.That(marked.Select(p => p.Web), Is.EqualTo(new string?[] { "http", "https", null, null, null, null }),
                "http, https auto-signé, pas web, fermé, interne, udp");
            Assert.That(cached.Select(p => p.Web), Is.EqualTo(marked.Select(p => p.Web)), "sans essai : le résultat gardé");
        });
        cts.Cancel();
    }

    /// <summary>First byte of a TLS handshake record.</summary>
    private const byte TlsHandshake = 0x16;

    private static DockerPortDto Port(int port) => new() { HostPort = port, ContainerPort = port };

    /// <summary>
    ///     Reads the request up to the blank line before answering: closing a socket whose request has not been read cuts it dead on Windows
    ///     (the client does not see the response). A TLS handshake has no blank line: the http server answers it at once, as a real one does.
    /// </summary>
    private static async Task ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var seen = new System.Text.StringBuilder();
        while (!seen.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0 || (seen.Length == 0 && buffer[0] == TlsHandshake))
                return;
            seen.Append(System.Text.Encoding.ASCII.GetString(buffer, 0, read));
        }
    }

    /// <summary>TCP server on the loopback: each connection receives the given response, then is closed.</summary>
    private static (int Port, Task Loop) Serve(Func<NetworkStream, CancellationToken, Task> answer, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var loop = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            try
                            {
                                var stream = client.GetStream();
                                await answer(stream, ct);
                            }
                            catch (Exception ex) when (ex is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
                            {
                                // The client cut off (https attempt on an http server…): nothing to do.
                            }
                        }
                    }, ct);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                listener.Stop();
            }
        }, ct);
        return (port, loop);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=docker-web-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }
}
