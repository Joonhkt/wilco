using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Support;

/// <summary>Fake Proxmox by path ("nodes/n1/qemu/101/config"): the body of "data", or a status when the answer is a refusal; an unknown path answers 501.</summary>
internal sealed class PveRoutes(Dictionary<string, string> data) : HttpMessageHandler
{
    /// <summary>Paths answered by this status instead of a body.</summary>
    public Dictionary<string, HttpStatusCode> Refused { get; } = new(StringComparer.Ordinal);

    /// <summary>Requests received ("GET nodes/n1/status").</summary>
    public List<string> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.Replace("/api2/json/", "", StringComparison.Ordinal));
        lock (Requests)
            Requests.Add($"{request.Method} {path}");
        if (Refused.TryGetValue(path, out var status))
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("""{"data":null}"""), ReasonPhrase = "refused" });
        return Task.FromResult(data.TryGetValue(path, out var body)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"data":{{body}}}""") }
            : new HttpResponseMessage(HttpStatusCode.NotImplemented) { Content = new StringContent("""{"data":null}"""), ReasonPhrase = "not implemented" });
    }

    /// <summary>Factory whose readers all read these routes.</summary>
    public IProxmoxClientFactory Factory()
    {
        var client = DirectProxmox.Client(new ProxmoxConnection { DatacenterId = "dc1", DatacenterName = "DC", ApiUrl = "http://pve.test:8006", TokenId = "t@pve!x", TokenSecret = "s" },
            new HttpClient(this) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
        return clients;
    }
}
