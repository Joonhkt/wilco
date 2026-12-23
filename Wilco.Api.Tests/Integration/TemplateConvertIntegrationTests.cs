using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Convert to template" of the VM page: VM stopped, name retyped, arming and journal, against the fake Proxmox.</summary>
[TestFixture]
public sealed class TemplateConvertIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Convert_WhenStoppedAndNameRetyped_ShouldMakeATemplateAndRefuseOtherwise()
    {
        var summary = (await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/106")).Summary;
        var fake = _Factory.FakePveState.Guest(summary.Node, "qemu", 106);
        fake.Status = "running";
        fake.Status = "stopped";
        var refusedSnapshots = await PostAsync($"106/template", summary.Name);
        fake.Snapshots.Clear();
        fake.Status = "running";
        var running = await PostAsync($"106/template", summary.Name);
        fake.Status = "stopped";
        var wrongName = await PostAsync($"106/template", "pas-elle");
        var converted = await PostAsync($"106/template", summary.Name.ToUpperInvariant());
        for (var i = 0; i < 50 && !fake.Template; i++)
            await Task.Delay(100);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.TemplateConvert}");

        Assert.Multiple(() =>
        {
            Assert.That(refusedSnapshots.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "snapshots : refusée avant Proxmox, comme Proxmox");
            Assert.That(running.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "VM en marche : refusée avant Proxmox");
            Assert.That(wrongName.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nom non retapé");
            Assert.That(converted.StatusCode, Is.EqualTo(HttpStatusCode.OK), "majuscules libres");
            Assert.That(fake.Template, Is.True);
            Assert.That(audit.Items.Any(e => e.EntityId == "106" && e.Success), Is.True, "tracé au journal");
        });
    }

    private Task<HttpResponseMessage> PostAsync(string path, string confirmName) =>
        _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{path}", new TemplateConvertRequest { ConfirmName = confirmName }, ApiFactory.Json);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
