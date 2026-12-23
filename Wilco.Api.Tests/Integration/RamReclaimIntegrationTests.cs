using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Free host RAM" against the fake cluster: read-only analysis, summary of a node, then a run where
///     each VM ends with its balloon given back (RAM given to the guest = RAM allocated), tracked VM by VM.
/// </summary>
[TestFixture]
public sealed class RamReclaimIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Url(string tail = "") => $"/api/datacenters/{_Datacenter.Id}/tools/ram-reclaim{tail}";

    // Speed: a 2nd opening within the minute reuses the data read from the VMs (42 fewer Proxmox calls).
    [Test]
    public async Task Analyse_WhenOpenedAgainWithinTheKeptTime_ShouldReuseTheVmReads()
    {
        var first = (await _Client.GetFromJsonAsync<ApiResponse<RamReclaimAnalysisDto>>(Url(), ApiFactory.Json))!.Data!;
        var vm = first.Guests.First(g => g.Skip is null && g.RecoverableBytes > 0);
        // Proxmox now says the VM is a template: read again, it would be ignored.
        _Factory.Network.Tamper($"/qemu/{vm.VmId}/config", """{"data":{"memory":"512","template":1}}""");
        try
        {
            var again = (await _Client.GetFromJsonAsync<ApiResponse<RamReclaimAnalysisDto>>(Url(), ApiFactory.Json))!.Data!;
            Assert.That(again.Guests.Single(g => g.VmId == vm.VmId), Has.Property(nameof(RamReclaimVmDto.Skip)).Null
                .And.Property(nameof(RamReclaimVmDto.RecoverableBytes)).EqualTo(vm.RecoverableBytes), "lecture gardée reprise");
        }
        finally
        {
            _Factory.Network.Untamper($"/qemu/{vm.VmId}/config");
        }
    }

    [Test]
    public async Task RamReclaim_WhenAnalysedThenLaunched_ShouldGiveEveryBalloonBack()
    {
        var analysis = (await _Client.GetFromJsonAsync<ApiResponse<RamReclaimAnalysisDto>>(Url(), ApiFactory.Json))!.Data!;
        var candidates = analysis.Guests.Where(g => g.Skip is null && g.RecoverableBytes > 0).Take(3).ToList();
        var node = analysis.Nodes[0].Node;
        var summary = await _Client.GetFromJsonAsync<ApiResponse<RamReclaimNodeSummaryDto>>(Url($"/nodes/{node}"), ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(analysis.Nodes, Is.Not.Empty);
            Assert.That(analysis.Nodes.Select(n => n.RecoverableBytes), Is.Ordered.Descending, "le plus récupérable d'abord");
            Assert.That(analysis.Guests.Where(g => g.Skip is not null).All(g => g.RecoverableBytes == 0), Is.True, "une VM ignorée ne compte pour rien");
            Assert.That(candidates, Is.Not.Empty, "le faux cluster a des VM Linux au ballon actif et à l'agent qui répond");
            // A VM without ballooninfo (fake Proxmox: Windows without the VirtIO Balloon driver) is never proposed.
            Assert.That(analysis.Guests.Where(g => g.Windows && g.Skip is null), Is.Empty, "pilote du ballon absent : ignorée");
            Assert.That(summary!.Data!.Node, Is.EqualTo(node));
        });

        var apply = await _Client.PostAsJsonAsync(Url("/apply"), new RamReclaimRequest { VmIds = [.. candidates.Select(c => c.VmId)] }, ApiFactory.Json);
        Assert.That(apply.StatusCode, Is.EqualTo(HttpStatusCode.OK), await apply.Content.ReadAsStringAsync());
        var job = (await apply.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        job = await WaitForJobAsync(job.Id);
        var progress = (await _Client.GetFromJsonAsync<ApiResponse<RamReclaimProgressDto>>(Url($"/runs/{job.Id}"), ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(job.IsFinished, Is.True);
            Assert.That(progress.Guests.Select(g => g.VmId), Is.EquivalentTo(candidates.Select(c => c.VmId)));
            Assert.That(progress.Guests.All(g => g.Phase == RamReclaimPhase.Finished), Is.True);
            Assert.That(progress.Guests.Any(g => g.RecoveredBytes > 0), Is.True, "le ballon gonflé fait baisser la RAM vue par l'hôte");
            Assert.That(progress.Nodes, Is.Not.Empty);
        });
        foreach (var vm in candidates)
        {
            var balloon = (await _Client.GetFromJsonAsync<ApiResponse<GuestBalloonDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/balloon", ApiFactory.Json))!.Data!;
            Assert.That(balloon.ActualMb ?? balloon.MemoryMb, Is.EqualTo(balloon.MemoryMb), $"ballon de {vm.Name} rendu");
        }
    }

    [Test]
    public async Task Apply_WhenTheVmsComeFromTheAnalysisOfAnotherDatacenter_ShouldRefuse()
    {
        var analysis = (await _Client.GetFromJsonAsync<ApiResponse<RamReclaimAnalysisDto>>(Url(), ApiFactory.Json))!.Data!;
        var ids = analysis.Guests.Where(g => g.Skip is null && g.RecoverableBytes > 0).Select(g => g.VmId).Take(1).ToList();

        var apply = await _Client.PostAsJsonAsync(Url("/apply"), new RamReclaimRequest { VmIds = ids, DatacenterId = "un-autre-datacenter" }, ApiFactory.Json);

        Assert.That(apply.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "numéros d'un autre datacenter : rien n'est lancé");
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 150);
}
