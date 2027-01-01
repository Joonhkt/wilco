using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Guards of the ISO library: the answer ISO of a Windows installation (administrator password) is offered to nobody, an ISO is not
///     deleted while a VM may still have it in its drive, and a name is sent only once at a time.
/// </summary>
[TestFixture]
public sealed class IsoGuardsIntegrationTests
{
    private const string Answer = "wilco-answer-9071.iso";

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
        // The library is read again each time: the ISOs of the tests are put on the storage outside wilco.
        (await _Client.PutAsJsonAsync($"/api/settings/{IsoSettings.ContentCacheSeconds.Key}", new SettingUpdateRequest { Value = "0" })).EnsureSuccessStatusCode();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [TearDown]
    public void TearDown()
    {
        _Factory.FakePveState.OnWrite = null;
        _Factory.FakePveState.UnreadablePath = null;
    }

    private string Isos => $"/api/datacenters/{_Datacenter.Id}/isos";

    private Task<IsoLibraryDto> LibraryAsync() => _Client.GetDataAsync<IsoLibraryDto>(Isos);

    private async Task<IReadOnlyList<GuestSummary>> VmsAsync() =>
        [.. (await _Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={_Datacenter.Id}")).Guests.Where(g => g is { Type: GuestType.Qemu })];

    /// <summary>An ISO put on the storage of the library outside wilco; its volume.</summary>
    private async Task<IsoFileDto> PutIsoAsync(string name)
    {
        var library = await LibraryAsync();
        using var pve = _Factory.CreateFakePveClient();
        using var form = new FormUrlEncodedContent([new("content", "iso"), new("filename", name), new("url", $"https://exemple.test/{name}")]);
        (await pve.PostAsync($"api2/json/nodes/{library.Nodes[0]}/storage/{library.Storage}/download-url", form)).EnsureSuccessStatusCode();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{library.Nodes[0]}/storage/{library.Storage}/content?content=iso"));
            if (document.RootElement.GetProperty("data").EnumerateArray().Any(e => e.GetProperty("volid").GetString() == $"{library.Storage}:iso/{name}"))
                return new IsoFileDto { Storage = library.Storage!, Node = library.Nodes[0], Shared = library.Shared, VolId = $"{library.Storage}:iso/{name}", Name = name };
            await Task.Delay(100);
        }

        Assert.Fail($"{name} jamais arrivée");
        return null!;
    }

    [Test]
    public async Task AnswerIso_WhenAnInstallationLeftIt_ShouldNotBeOfferedNorMountedInAnotherVm()
    {
        var answer = await PutIsoAsync(Answer);
        var vm = (await VmsAsync()).First(v => !v.IsTemplate && v.Node == answer.Node);
        var root = $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}";

        var choices = await _Client.GetDataAsync<List<IsoFileDto>>($"{root}/isos");
        var options = await _Client.GetDataAsync<NewVmOptionsDto>($"/api/datacenters/{_Datacenter.Id}/new-vm/options");
        using var insert = await _Client.PutAsJsonAsync($"{root}/cdrom", new GuestCdromRequest { Iso = answer.VolId }, ApiFactory.Json);
        var library = await LibraryAsync();

        Assert.Multiple(() =>
        {
            Assert.That(choices, Is.Not.Empty);
            Assert.That(choices.Select(i => i.Name), Does.Not.Contain(Answer), "jamais proposée au lecteur d'une VM");
            Assert.That(options.Isos.Select(i => i.Name), Does.Not.Contain(Answer), "ni à une nouvelle VM");
            Assert.That(insert.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "ni montée par son nom");
            Assert.That(library.Files.Select(f => f.Name), Does.Contain(Answer), "toujours dans la bibliothèque, pour la supprimer à la main");
        });
    }

    [Test]
    public async Task Delete_WhenAVmCannotBeReadOrATemplateHoldsIt_ShouldRefuse()
    {
        var iso = await PutIsoAsync("garde-1.iso");
        var vms = await VmsAsync();
        var vm = vms.First(v => !v.IsTemplate && v.Node == iso.Node);
        _Factory.FakePveState.UnreadablePath = $"/qemu/{vm.VmId}/config";
        using var unread = await _Client.DeleteAsync($"{Isos}?volId={Uri.EscapeDataString(iso.VolId)}&node={iso.Node}");
        var unreadText = await unread.Content.ReadAsStringAsync();
        _Factory.FakePveState.UnreadablePath = null;

        var template = vms.First(v => v.IsTemplate);
        var config = _Factory.FakePveState.Guest(template.Node, "qemu", template.VmId).Config;
        config["ide3"] = $"{iso.VolId},media=cdrom";
        using var held = await _Client.DeleteAsync($"{Isos}?volId={Uri.EscapeDataString(iso.VolId)}&node={template.Node}");
        var heldText = await held.Content.ReadAsStringAsync();
        config.Remove("ide3");

        Assert.Multiple(() =>
        {
            Assert.That(unread.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une VM illisible l'a peut-être dans son lecteur");
            Assert.That(unreadText, Does.Contain(vm.Name));
            Assert.That(held.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un modèle compte aussi");
            Assert.That(heldText, Does.Contain(template.Name));
        });
    }

    [Test]
    public async Task Download_WhenTheSameNameIsAlreadyBeingSent_ShouldRefuseTheSecond()
    {
        var library = await LibraryAsync();
        var request = new IsoDownloadRequest { Url = "https://exemple.test/en-double.iso", FileName = "en-double.iso", Node = library.Nodes[0] };
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        var sent = 0;
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/download-url", StringComparison.Ordinal) && Interlocked.Increment(ref sent) == 1)
            {
                entered.Release();
                release.Wait(TimeSpan.FromSeconds(30));
            }

            return WriteFault.None;
        };

        var first = Task.Run(() => _Client.PostAsJsonAsync($"{Isos}/download", request, ApiFactory.Json));
        Assert.That(await entered.WaitAsync(TimeSpan.FromSeconds(60)), Is.True, "premier envoi parti");
        using var second = await _Client.PostAsJsonAsync($"{Isos}/download", request, ApiFactory.Json);
        release.Release();
        using var done = await first;

        Assert.Multiple(() =>
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(sent, Is.EqualTo(1), "le second n'arrive jamais à Proxmox");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le premier va au bout");
        });
    }
}
