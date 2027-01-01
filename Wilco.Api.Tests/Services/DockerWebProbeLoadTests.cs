using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>A host that publishes a great many ports: they are all tried, a few at a time.</summary>
[TestFixture]
public sealed class DockerWebProbeLoadTests
{
    [Test]
    public async Task MarkAsync_WhenTheHostPublishesManyPorts_ShouldTryAFewAtATime()
    {
        var listeners = Enumerable.Range(0, 100).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToList();
        foreach (var listener in listeners)
            listener.Start();
        var (open, most) = (0, 0);
        var seen = new HashSet<TcpListener>();
        var gate = new Lock();
        var serving = listeners.Select(async listener =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    lock (gate)
                    {
                        seen.Add(listener);
                        most = Math.Max(most, ++open);
                    }

                    await Task.Delay(100);
                    lock (gate)
                        open--;
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Listener stopped at the end of the test.
            }
        }).ToList();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(10);
        using var probe = new DockerWebProbe(settings, TimeProvider.System, Options.Create(new WilcoOptions()));
        var containers = new[]
        {
            new DockerContainerDto
            {
                Id = "c", Name = "c",
                Ports = [.. listeners.Select(l => new DockerPortDto { HostPort = ((IPEndPoint)l.LocalEndpoint).Port, ContainerPort = 80, Protocol = "tcp" })]
            }
        };

        await probe.MarkAsync("127.0.0.1", containers, true, CancellationToken.None);
        foreach (var listener in listeners)
            listener.Stop();
        await Task.WhenAll(serving);

        Assert.That((seen.Count, most <= 40), Is.EqualTo((100, true)), $"{most} connexions à la fois");
    }
}
