using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>My account › My SSH keys: add, refusal, removal; when cloning a cloud-init VM, my keys added to those of the source.</summary>
[TestFixture]
public sealed class MySshKeysIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task MyKeys_WhenAddedRefusedAndRemoved_ShouldListOnlyTheAcceptedOnes()
    {
        var line = SshKeyLines.Ed25519("jules@portable", 3);

        var added = await _Client.PostAsJsonAsync("/api/me/ssh-keys", new LaboSshKeyRequest { Line = line });
        var key = (await added.Content.ReadFromJsonAsync<ApiResponse<LaboSshKeyDto>>(ApiFactory.Json))!.Data!;
        var again = await _Client.PostAsJsonAsync("/api/me/ssh-keys", new LaboSshKeyRequest { Line = line });
        var shortRsa = await _Client.PostAsJsonAsync("/api/me/ssh-keys", new LaboSshKeyRequest { Line = SshKeyLines.Rsa(1024, "vieux") });
        var listed = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LaboSshKeyDto>>>("/api/me/ssh-keys", ApiFactory.Json))!.Data!;
        var removed = await _Client.DeleteAsync($"/api/me/ssh-keys/{key.Id}");
        var after = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LaboSshKeyDto>>>("/api/me/ssh-keys", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((key.Name, key.Line), Is.EqualTo(("jules@portable", line)));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(shortRsa.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(listed.Select(k => k.Id), Does.Contain(key.Id));
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Select(k => k.Id), Does.Not.Contain(key.Id));
        });
    }

    [Test]
    public async Task MyKeys_WhenTheNameIsTooLongOrTheKeyUnknown_ShouldAnswerReadableRefusals()
    {
        var tooLong = await _Client.PostAsJsonAsync("/api/me/ssh-keys", new LaboSshKeyRequest { Line = SshKeyLines.Ed25519(new string('n', 129), 9) });
        var unknown = await _Client.DeleteAsync("/api/me/ssh-keys/999999");
        var tooLongBody = (await tooLong.Content.ReadFromJsonAsync<ApiResponse<LaboSshKeyDto>>(ApiFactory.Json))!;
        var unknownBody = (await unknown.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(tooLong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(tooLongBody.Error!.Message, Does.Contain("128"));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(unknownBody.Error!.Message, Does.Contain("introuvable").And.Not.Contain("invalides"));
        });
    }

    [Test]
    public async Task Clone_WhenMyKeysAreAdded_ShouldPutThemNextToTheSourceKeys()
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false, Lock: null });
        var team = SshKeyLines.Ed25519("equipe", 5);
        var mine = SshKeyLines.Ed25519("jules@bureau", 6);
        using (var pve = _Factory.CreateFakePveClient())
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["ide3"] = $"ceph-vm:vm-{vm.VmId}-cloudinit", ["ipconfig0"] = "ip=dhcp", ["sshkeys"] = CloudInitRules.EncodeKeys([team])
            });
            (await pve.PutAsync($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config", form)).EnsureSuccessStatusCode();
        }

        var root = $"/api/datacenters/{datacenter.Id}/guests/{vm.VmId}";
        var options = (await _Client.GetFromJsonAsync<ApiResponse<CloneOptionsDto>>($"{root}/clone-options", ApiFactory.Json))!.Data!;
        var response = await _Client.PostAsJsonAsync($"{root}/clone", new CloneRequest { Name = "clone-cles", VmId = options.NextVmId, AddKeys = [mine] }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Job!.Id);
        using var pveRead = _Factory.CreateFakePveClient();
        using var config = JsonDocument.Parse(await pveRead.GetStringAsync($"api2/json/nodes/{vm.Node}/qemu/{options.NextVmId}/config"));
        var keys = CloudInitRules.ParseKeys(config.RootElement.GetProperty("data").GetProperty("sshkeys").GetString());

        Assert.Multiple(() =>
        {
            Assert.That(options.CloudInitKeys, Is.EqualTo(1));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(keys.Select(k => k.Name), Is.EqualTo(new[] { "equipe", "jules@bureau" }));
        });
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 30);
}
