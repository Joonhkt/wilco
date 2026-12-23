using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     NFS storage declared by two datacenters (same server, same export): seen as shared, so that restoring an archive as a
///     new VM requires "Backups" everywhere; another NFS server is not.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class StorageSharingIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task IsFileStorageSharedAsync_WhenAnotherDatacenterMountsTheSameExport_ShouldBeTrue()
    {
        var factory = await _Hosts.GetAsync();
        // Same seed: the second fake cluster mounts the same NFS server and the same export as the first.
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = 1 });

        Assert.That(await SharedAsync(factory), Is.True);
    }

    [Test]
    public async Task IsFileStorageSharedAsync_WhenTheOtherDatacenterUsesAnotherServer_ShouldBeFalse()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync();

        Assert.That(await SharedAsync(factory), Is.False);
    }

    [Test]
    public async Task RestoreInPlace_WhenTheBackupStorageIsMountedByAnotherDatacenter_ShouldRefuseBeforeStoppingAnything()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(second: o => o with { Seed = 1 });
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var guests = $"/api/datacenters/{paris.Id}/guests/103";
        var started = await client.PostDataAsync<OperationResult>($"{guests}/backups", new BackupRequest { Storage = "nfs-backup" });
        for (var i = 0; i < 100 && !(await client.GetDataAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked")).Any(t => t.Upid == started.Upid && t.IsFinished); i++)
            await Task.Delay(200);
        var backup = (await client.GetDataAsync<GuestBackupsDto>($"{guests}/backups")).Backups.First(b => b.Storage == "nfs-backup");
        var guest = (await client.GetDataAsync<GuestDetailDto>(guests)).Summary;
        await CreateAsync(client, ApiFactory.FakeDatacenter2());

        var response = await client.PostAsJsonAsync($"{guests}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var after = (await client.GetDataAsync<GuestDetailDto>(guests)).Summary;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict), body?.Error?.Message);
            Assert.That(body?.Error?.Message, Does.Contain("nfs-backup").And.Contain("autre datacenter"));
            Assert.That(after.Status, Is.EqualTo(guest.Status), "rien n'est arrêté");
        });
    }

    private static async Task<bool> SharedAsync(ApiFactory factory)
    {
        using var client = factory.CreateClient();
        var paris = await CreateAsync(client, ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        await CreateAsync(client, ApiFactory.FakeDatacenter2());
        using var scope = factory.Services.CreateScope();
        var record = (await scope.ServiceProvider.GetRequiredService<IDatacenterRepository>().GetAllAsync(CancellationToken.None)).Single(d => d.Id == paris.Id);
        var writers = scope.ServiceProvider.GetRequiredService<IPbsWriterService>();
        Assert.That(await writers.IsFileStorageSharedAsync(record, "local", CancellationToken.None), Is.False, "un stockage local n'est jamais partagé");
        return await writers.IsFileStorageSharedAsync(record, "nfs-backup", CancellationToken.None);
    }

    private static async Task<DatacenterDto> CreateAsync(HttpClient client, DatacenterUpsertRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/datacenters", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
