using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>A Proxmox cluster already declared as a datacenter is not declared a second time (addition, or URL changed to it).</summary>
[TestFixture]
public sealed class DatacenterClusterIdentityIntegrationTests
{
    [Test]
    public async Task Create_WhenTheClusterIsAlreadyDeclared_ShouldRefuseNamingTheDatacenter()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var first = await ApiFactory.CreateDatacenterAsync(client);

        var again = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Autre nom"));
        var body = await again.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var all = (await client.GetFromJsonAsync<ApiResponse<List<DatacenterDto>>>("/api/datacenters", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Is.EqualTo($"Ce cluster est déjà déclaré : {first.Name}."));
            Assert.That(all.Select(d => d.Name), Is.EqualTo(new[] { first.Name }));
        });
    }

    [Test]
    public async Task Update_WhenTheUrlMovesToAnAlreadyDeclaredCluster_ShouldRefuseButOtherChangesStayAllowed()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        var paris = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var lyon = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2());
        var lyonId = (await lyon.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;

        var moved = await client.PutAsJsonAsync($"/api/datacenters/{lyonId}", ApiFactory.FakeDatacenter("Lab Lyon", DatacenterProtection.Test));
        var renamed = await client.PutAsJsonAsync($"/api/datacenters/{lyonId}", ApiFactory.FakeDatacenter2("Lyon"));
        var body = await moved.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(lyon.StatusCode, Is.EqualTo(HttpStatusCode.Created), "autre cluster : accepté");
            Assert.That(moved.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Is.EqualTo($"Ce cluster est déjà déclaré : {paris.Name}."));
            Assert.That(renamed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "même URL : pas relu");
        });
    }

    [Test]
    public async Task Update_WhenTheUrlMovesToAnotherUndeclaredCluster_ShouldRefuseAndKeepTheRecord()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        var paris = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var moved = await client.PutAsJsonAsync($"/api/datacenters/{paris.Id}", ApiFactory.FakeDatacenter2(paris.Name));
        var body = await moved.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var stored = (await client.GetFromJsonAsync<ApiResponse<List<DatacenterDto>>>("/api/datacenters", ApiFactory.Json))!.Data!.Single();

        Assert.Multiple(() =>
        {
            Assert.That(moved.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith($"Cette adresse mène à un autre cluster que celui de « {paris.Name} »"));
            Assert.That(stored.ApiUrl, Is.EqualTo(paris.ApiUrl), "enregistrement inchangé");
        });
    }

    [Test]
    public async Task Update_WhenTheNewConnectionSeesNoVmAnyMore_ShouldRefuseAndKeepTheRecord()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        // Two doors of the same cluster: through the second one, the rights show no VM at all.
        await factory.InitializeTwoFakePvesAsync(second: o => o with { ClusterName = "pve-test", NodePrefix = "pve-node", Seed = 1 });
        using var client = factory.CreateClient();
        var paris = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var same = await client.PutAsJsonAsync($"/api/datacenters/{paris.Id}", ApiFactory.FakeDatacenter2(paris.Name));
        await client.PutAsJsonAsync($"/api/datacenters/{paris.Id}", ApiFactory.FakeDatacenter(paris.Name, DatacenterProtection.Test));
        foreach (var vmId in factory.FakePve2State.Resources().Select(r => r.GetValueOrDefault("vmid")).OfType<int>())
            factory.FakePve2State.HiddenGuests[vmId] = 0;
        var blind = await client.PutAsJsonAsync($"/api/datacenters/{paris.Id}", ApiFactory.FakeDatacenter2(paris.Name));
        var body = await blind.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var stored = (await client.GetFromJsonAsync<ApiResponse<List<DatacenterDto>>>("/api/datacenters", ApiFactory.Json))!.Data!.Single();

        Assert.Multiple(() =>
        {
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK), "autre porte du même cluster : acceptée");
            Assert.That(blind.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith($"Avec ces réglages, plus aucune VM de « {paris.Name} » n'est visible"));
            Assert.That(stored.ApiUrl, Is.EqualTo(paris.ApiUrl), "enregistrement inchangé");
        });
    }

    [Test]
    public async Task Update_WhenAFallbackUrlLeadsToAnAlreadyDeclaredCluster_ShouldRefuseNamingTheDatacenter()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        var paris = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var lyon = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2());
        var lyonId = (await lyon.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;

        var edit = await client.PutAsJsonAsync($"/api/datacenters/{lyonId}", ApiFactory.FakeDatacenter2() with { FallbackUrls = ["http://fake-pve.test:8006"] });
        var body = await edit.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(edit.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Is.EqualTo($"Ce cluster est déjà déclaré : {paris.Name}."));
        });
    }

    [Test]
    public async Task Update_WhenAFallbackUrlLeadsToAnotherUndeclaredCluster_ShouldRefuse()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        var lyon = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2());
        var lyonId = (await lyon.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!.Id;

        var edit = await client.PutAsJsonAsync($"/api/datacenters/{lyonId}", ApiFactory.FakeDatacenter2() with { FallbackUrls = ["http://fake-pve.test:8006"] });
        var body = await edit.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var stored = (await client.GetFromJsonAsync<ApiResponse<List<DatacenterDto>>>("/api/datacenters", ApiFactory.Json))!.Data!.Single();

        Assert.Multiple(() =>
        {
            Assert.That(edit.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Is.EqualTo("L'adresse de secours http://fake-pve.test:8006 mène à un autre cluster."));
            Assert.That(stored.FallbackUrls, Is.Empty, "enregistrement inchangé");
        });
    }

    [Test]
    public async Task Create_WhenAFallbackUrlLeadsToAnotherCluster_ShouldRefuseButAnUnreachableOneStaysAllowed()
    {
        await using var factory = new ApiFactory { RefusesDuplicateClusters = true };
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();

        var other = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2() with { FallbackUrls = ["http://fake-pve.test:8006"] });
        var body = await other.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var down = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2() with { FallbackUrls = ["http://dead-secours.test:8006"] });

        Assert.Multiple(() =>
        {
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain("mène à un autre cluster"));
            Assert.That(down.StatusCode, Is.EqualTo(HttpStatusCode.Created), "adresse de secours injoignable : jamais bloquante");
        });
    }
}
