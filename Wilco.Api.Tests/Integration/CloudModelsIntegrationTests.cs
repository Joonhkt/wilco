using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cloud-init templates (ISOs and images › Templates) against the fake Proxmox: missing slot created under its number, late slot refreshed under the
///     same number (the old one kept, marked), refusal without arming in production, automatic refresh limited to test datacenters.
/// </summary>
[TestFixture]
public sealed class CloudModelsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Production = null!;
    private readonly TestFeed _Feed = new();

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(_Feed)));
        _Client = _Api.CreateClient();
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Production = await ApiFactory.CreateDatacenterAsync(_Client);
        await ApiFactory.AllowAutomaticTasksAsync(_Client, _Test.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Start_WhenTheModelIsAbsent_ShouldCreateItUnderItsNumber()
    {
        _Feed.Dates["debian-12"] = new DateOnly(2026, 10, 14);
        var before = Cell(await ColumnAsync(_Test), "debian-12");

        var job = await StartAsync(_Test, "debian-12");
        var after = Cell(await ColumnAsync(_Test), "debian-12");
        var config = await ReadConfigAsync(after.Node!, 9201);

        Assert.Multiple(() =>
        {
            Assert.That(before.State, Is.EqualTo(CloudModelState.Absent));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
            Assert.That(job.Tool, Is.EqualTo(ToolIds.CloudModel));
            Assert.That(after, Is.EqualTo(new CloudModelCellDto
            {
                ImageId = "debian-12", VmId = 9201, State = CloudModelState.UpToDate, ImageDate = new DateOnly(2026, 10, 14), Name = "tpl-debian-12", Node = after.Node
            }));
            Assert.That(config["template"], Is.EqualTo("1"));
            Assert.That(config["description"], Is.EqualTo("wilco-modele=debian-12;image=2026-10-14"));
            Assert.That(config["ide2"], Does.Contain("cloudinit"));
        });
    }

    [Test]
    public async Task Start_WhenANewerImageIsPublished_ShouldRecreateTheModelUnderTheSameNumberAndKeepTheOldOne()
    {
        _Feed.Dates["ubuntu-2404"] = new DateOnly(2026, 10, 2);
        var created = await StartAsync(_Test, "ubuntu-2404");
        _Feed.Dates["ubuntu-2404"] = new DateOnly(2026, 10, 17);
        var stale = Cell(await ColumnAsync(_Test), "ubuntu-2404");

        var refreshed = await StartAsync(_Test, "ubuntu-2404");
        var after = Cell(await ColumnAsync(_Test), "ubuntu-2404");
        var templates = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>(
            $"/api/datacenters/{_Test.Id}/cloud-templates", ApiFactory.Json))!.Data!;
        var old = templates.SingleOrDefault(t => t.Name.StartsWith("tpl-ubuntu-2404-ancien-", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
            Assert.That((stale.State, stale.ImageDate), Is.EqualTo((CloudModelState.Stale, (DateOnly?)new DateOnly(2026, 10, 2))));
            Assert.That(refreshed.State, Is.EqualTo(JobState.Ok), Steps(refreshed));
            Assert.That(refreshed.OperationNumber, Does.StartWith("1479"), "rafraîchir un modèle : 14 · 79");
            Assert.That((after.State, after.VmId, after.ImageDate), Is.EqualTo((CloudModelState.UpToDate, 9202, (DateOnly?)new DateOnly(2026, 10, 17))));
            Assert.That(old, Is.Not.Null, "ancien modèle gardé sous un autre n°");
            Assert.That(old?.VmId, Is.EqualTo(9302));
            Assert.That(old?.Superseded, Is.True, "marqué : ni Nouvelle VM, ni Labo");
            Assert.That(templates.Single(t => t.VmId == 9202).Model, Is.EqualTo("ubuntu-2404"));
        });
    }

    [Test]
    public async Task Start_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseAndCreateNothing()
    {
        // Image followed by this test only (the fake Proxmox is common to both datacenters): its number stays free.
        var setting = await _Client.PutAsJsonAsync("/api/settings/operations.modeles.images",
            new SettingUpdateRequest { Value = "debian-12=9201, ubuntu-2404=9202, rocky-9=9203, debian-13=9210" }, ApiFactory.Json);
        Assert.That(setting.IsSuccessStatusCode, Is.True, await setting.Content.ReadAsStringAsync());
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Production.Id}/cloud-models/debian-13", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.Multiple(async () =>
        {
            Assert.That(body.Success, Is.False);
            Assert.That(body.Error?.Message, Does.Contain("armez-le"));
            Assert.That(Cell(await ColumnAsync(_Production), "debian-13").State, Is.EqualTo(CloudModelState.Absent));
        });
    }

    [Test]
    public async Task Start_WhenTheImageIsNotFollowed_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Test.Id}/cloud-models/alma-9", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.That(body.Error?.Message, Is.EqualTo("Image non suivie : alma-9."));
    }

    [Test]
    public async Task RunSchedule_WhenAModelIsStaleInProductionOnly_ShouldLeaveItAlone()
    {
        // Separate factory: the only datacenter is production; the template is created there by a person who armed it, the automatic
        // refresh, for its part, never arms.
        var feed = new TestFeed();
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var api = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(feed)));
        using var client = api.CreateClient();
        var production = await ApiFactory.CreateDatacenterAsync(client);
        await ApiFactory.AllowAutomaticTasksAsync(client, production.Id);
        await client.ArmAsync(production.Id);
        feed.Dates["rocky-9"] = new DateOnly(2026, 10, 1);
        var created = await WaitAsync(client, await PostAsync(client, production, "rocky-9"));
        feed.Dates["rocky-9"] = new DateOnly(2026, 10, 9);

        var started = await api.Services.GetRequiredService<ICloudModelService>().RunScheduleAsync(CancellationToken.None);
        var cell = Cell((await client.GetFromJsonAsync<ApiResponse<CloudModelColumnDto>>($"/api/datacenters/{production.Id}/cloud-models", ApiFactory.Json))!.Data!,
            "rocky-9");

        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
            Assert.That(started, Is.Zero);
            Assert.That(cell.State, Is.EqualTo(CloudModelState.Stale), "production : à rafraîchir d'un clic, avec l'armement");
        });
    }

    [Test]
    public async Task RunSchedule_WhenAModelIsStaleOnATestDatacenter_ShouldRefreshIt()
    {
        _Feed.Dates["rocky-9"] = new DateOnly(2026, 9, 1);
        var created = await StartAsync(_Test, "rocky-9");
        _Feed.Dates["rocky-9"] = new DateOnly(2026, 10, 9);

        var started = await _Api.Services.GetRequiredService<ICloudModelService>().RunScheduleAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(90);
        CloudModelCellDto cell;
        do
        {
            await Task.Delay(200);
            cell = Cell(await ColumnAsync(_Test), "rocky-9");
        } while (cell.ImageDate != new DateOnly(2026, 10, 9) && DateTime.UtcNow < deadline);

        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
            Assert.That(started, Is.GreaterThanOrEqualTo(1));
            Assert.That((cell.State, cell.ImageDate), Is.EqualTo((CloudModelState.UpToDate, (DateOnly?)new DateOnly(2026, 10, 9))));
        });
    }

    [Test]
    public async Task Start_WhenTheStaleTemplateHasNoWilcoMark_ShouldRefreshIt()
    {
        // Separate factory: the demo's Debian 13 (number 9010) followed as a template, without wilco mark (made before the mark, or description
        // rewritten by "Notes") but under the name wilco gives the template: late according to its creation date, its refresh
        // goes through (slot and template flag prove the machine; another name would be "no. taken", QualifR11CloudIntegrationTests).
        var feed = new TestFeed();
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var api = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(feed)));
        using var client = api.CreateClient();
        var test = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        (await client.PutAsJsonAsync("/api/settings/operations.modeles.images", new SettingUpdateRequest { Value = "debian-12=9201, debian-13=9010" }, ApiFactory.Json))
            .EnsureSuccessStatusCode();
        feed.Dates["debian-13"] = new DateOnly(2026, 10, 10);
        using (var pve = factory.CreateFakePveClient())
        {
            var node = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>($"/api/datacenters/{test.Id}/cloud-templates", ApiFactory.Json))!
                .Data!.Single(t => t.VmId == 9010).Node;
            using var rename = new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "tpl-debian-13" });
            (await pve.PutAsync($"api2/json/nodes/{node}/qemu/9010/config", rename)).EnsureSuccessStatusCode();
        }

        api.Services.GetRequiredService<IInventoryService>().Invalidate(test.Id);

        var cell = Cell((await client.GetFromJsonAsync<ApiResponse<CloudModelColumnDto>>($"/api/datacenters/{test.Id}/cloud-models", ApiFactory.Json))!.Data!,
            "debian-13");
        var job = await WaitAsync(client, await PostAsync(client, test, "debian-13"));

        Assert.Multiple(() =>
        {
            Assert.That(cell.State, Is.EqualTo(CloudModelState.Stale), "modèle sans marque montré en retard");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
        });
    }

    [Test]
    public async Task Start_WhenTheStaleModelHasLinkedClones_ShouldRefuseWithTheReasonAndKeepIt()
    {
        // The demo's Debian 13 (number 9010, disk base-9010-disk-0) followed as a template, late, with a linked clone like those of the Lab.
        const string images = "debian-12=9201, ubuntu-2404=9202, rocky-9=9203, debian-13=9010";
        (await _Client.PutAsJsonAsync("/api/settings/operations.modeles.images", new SettingUpdateRequest { Value = images }, ApiFactory.Json)).EnsureSuccessStatusCode();
        try
        {
            var node = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>($"/api/datacenters/{_Test.Id}/cloud-templates", ApiFactory.Json))!
                .Data!.Single(t => t.VmId == 9010).Node;
            using var pve = _Factory.CreateFakePveClient();
            using (var mark = new FormUrlEncodedContent(new Dictionary<string, string> { ["description"] = "wilco-modele=debian-13;image=2026-09-01" }))
                (await pve.PutAsync($"api2/json/nodes/{node}/qemu/9010/config", mark)).EnsureSuccessStatusCode();
            using (var clone = new FormUrlEncodedContent(new Dictionary<string, string> { ["newid"] = "9905", ["name"] = "labo-lie", ["full"] = "0" }))
                (await pve.PostAsync($"api2/json/nodes/{node}/qemu/9010/clone", clone)).EnsureSuccessStatusCode();
            _Feed.Dates["debian-13"] = new DateOnly(2026, 10, 10);
            // Inventory reread: the linked clone is in it, like those of the Lab environments.
            (await _Client.GetAsync($"/api/dashboard?datacenterId={_Test.Id}&refresh=true")).EnsureSuccessStatusCode();

            var cell = Cell(await ColumnAsync(_Test), "debian-13");
            var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Test.Id}/cloud-models/debian-13", new { }, ApiFactory.Json);
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
            var after = Cell(await ColumnAsync(_Test), "debian-13");

            Assert.Multiple(() =>
            {
                Assert.That((cell.State, cell.LinkedClones), Is.EqualTo((CloudModelState.Linked, 1)), "clone lié vu avant de rafraîchir");
                Assert.That(body?.Success, Is.False);
                Assert.That(body?.Error?.Message, Does.Contain("clones liés"));
                Assert.That((after.State, after.VmId), Is.EqualTo((CloudModelState.Linked, 9010)), "l'ancien est gardé");
            });
        }
        finally
        {
            (await _Client.DeleteAsync("/api/settings/operations.modeles.images")).EnsureSuccessStatusCode();
        }
    }

    [Test]
    public async Task Latest_ShouldGiveTheDateAndVersionOfTheNewestModelImageOnTheNodes()
    {
        // Nothing created here (the other tests expect their slots to be missing): the response follows the read slots, whatever the order.
        var column = await ColumnAsync(_Test);

        var body = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudImageLatestDto>>>("/api/cloud-models/latest", ApiFactory.Json))!;

        var expected = column.Images.Select(i => column.Cells.Single(c => c.ImageId == i.Id)).Select(c =>
            c.State is CloudModelState.Absent or CloudModelState.Taken || c.ImageDate is not { } date
                ? new CloudImageLatestDto { Id = c.ImageId, Total = 2 }
                : new CloudImageLatestDto { Id = c.ImageId, Date = date, Version = CloudModelRules.Version(date), Datacenters = 2, Total = 2 });
        Assert.Multiple(() =>
        {
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data, Is.EqualTo(expected), "même faux Proxmox derrière les deux datacenters : chaque modèle compte deux fois");
        });
    }

    [Test]
    public async Task Column_ShouldAlsoShowTheOtherModelsOfTheDatacenter()
    {
        var column = await ColumnAsync(_Test);

        Assert.Multiple(() =>
        {
            Assert.That(column.Others.Select(o => o.Template.Name), Does.Contain("tpl-alma9-cloud"), "modèle hors des images suivies");
            Assert.That(column.Others.Select(o => o.Template.VmId), Has.None.EqualTo(9201).And.None.EqualTo(9202).And.None.EqualTo(9203));
            Assert.That(column.Others.Single(o => o.Template.Name == "tpl-alma9-cloud").Template.Ready, Is.False, "à compléter");
        });
    }

    // ------------------------------------------------------------------------------------------------ Outils

    /// <summary>Publication dates set by the test (no Internet call); unknown if absent.</summary>
    private sealed class TestFeed : ICloudImageFeed
    {
        public ConcurrentDictionary<string, DateOnly> Dates { get; } = new(StringComparer.Ordinal);

        public Task<DateOnly?> PublishedAsync(CloudImage image, CancellationToken ct) =>
            Task.FromResult(Dates.TryGetValue(image.Id, out var date) ? date : (DateOnly?)null);
        public Task<string?> ReadTextAsync(string url, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private static CloudModelCellDto Cell(CloudModelColumnDto column, string image) => column.Cells.Single(c => c.ImageId == image);

    private static string Steps(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}"));

    private async Task<CloudModelColumnDto> ColumnAsync(DatacenterDto datacenter)
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<CloudModelColumnDto>>($"/api/datacenters/{datacenter.Id}/cloud-models", ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<JobDto> StartAsync(DatacenterDto datacenter, string image) => await WaitAsync(_Client, await PostAsync(_Client, datacenter, image));

    private static async Task<JobDto> PostAsync(HttpClient client, DatacenterDto datacenter, string image)
    {
        var response = await client.PostAsJsonAsync($"/api/datacenters/{datacenter.Id}/cloud-models/{image}", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static Task<JobDto> WaitAsync(HttpClient client, JobDto started) => client.PollJobAsync(started.Id, 90);

    private async Task<Dictionary<string, string>> ReadConfigAsync(string node, int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }
}
