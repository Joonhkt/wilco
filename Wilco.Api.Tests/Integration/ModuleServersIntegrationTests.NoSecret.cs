using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Integration;

/// <summary>What wilco does on a PBS with its own secret, once only the module of this PBS has one: refused in words, never by the PBS itself.</summary>
public sealed partial class ModuleServersIntegrationTests
{
    private const string _Node = "pve-node-01";

    private static string NoSecret => F(Messages.Error_Proxmox_NoSecret, "PBS Paris");

    [Test]
    public async Task HostBackup_WhenOnlyTheModuleHasTheSecret_ShouldSayItOnTheCardByHandAtNightAndForARestore()
    {
        var server = await SecretLessAsync();
        await ApiFactory.AllowAutomaticTasksAsync(_Client, _Datacenter);
        await _Client.PostAsync("/api/node-ssh/key", null);
        await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter}/{_Node}", null);
        var copy = DateTimeOffset.UtcNow.AddDays(-3).ToUnixTimeSeconds();
        var datacenter = await _Api.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Datacenter, CancellationToken.None);
        _Far.Giving["backup.list"] = JsonSerializer.Serialize(new
        {
            backups = new[] { new { kind = "host", id = HostBackupRules.BackupId(datacenter!.Number, _Node), time = copy, size = 1, owner = "o", comment = "", @protected = false, verified = "ok", encrypted = (string?)null } },
            unreadable = 0, partial = false, shown = "", shownProtected = ""
        });
        var path = $"/api/datacenters/{_Datacenter}/nodes/{_Node}/host-backup";

        var shown = await SendAsync<HostBackupDto>(HttpMethod.Get, path);
        Assert.That(shown.Data, Is.Not.Null, shown.Error?.Message);
        var card = shown.Data!;
        Assert.That((card.PbsName, card.Copies.Count, card.Problem, card.ReadError), Is.EqualTo(("PBS Paris", 1, (string?)null, NoSecret)));
        Assert.That((await SendAsync<HostBackupDto>(HttpMethod.Post, path)).Error?.Message, Is.EqualTo(NoSecret));
        var restored = await SendAsync<HostRestoreResultDto>(HttpMethod.Post, $"{path}/restore", new HostRestoreRequest { BackupTime = copy, Parts = [HostRestorePart.Network] });
        Assert.That(restored.Error?.Message, Is.EqualTo(NoSecret));

        // The PBS waits for its button: nothing at night, and the card says why.
        await _Api.Services.GetRequiredService<IHostBackupService>().RunNightlyAsync(CancellationToken.None);
        Assert.That(card.NightHeld, Is.EqualTo(F(Messages.HostBackup_NightNotAllowed, "PBS Paris")));
        Assert.That((await SendAsync<AuditPage>(HttpMethod.Get, $"/api/audit?action={AuditActions.NodeHostBackup}&datacenterId={_Datacenter}")).Data!.Items, Has.Count.EqualTo(1));

        await ApiFactory.AllowAutomaticTasksAsync(_Client, server, EndpointKind.Pbs);
        await _Api.Services.GetRequiredService<IHostBackupService>().RunNightlyAsync(CancellationToken.None);

        var audit = (await SendAsync<AuditPage>(HttpMethod.Get, $"/api/audit?action={AuditActions.NodeHostBackup}&datacenterId={_Datacenter}")).Data!.Items;
        Assert.That(audit.Select(e => (e.Success, e.Details!.Contains(NoSecret, StringComparison.Ordinal))), Is.EqualTo(new[] { (false, true), (false, true) }), "by hand, then at night");
        Assert.That(audit.Select(e => e.UserEmail).Distinct().Count(), Is.EqualTo(2));
    }

    // Where a passkey is asked, a key goes by the client of the core.
    [Test]
    public async Task ApiKey_WhenAPasskeyIsAskedAndOnlyTheModuleHasTheSecret_ShouldBeToldSo()
    {
        var record = await SecretLessAsync();
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "robot", Days = 7, Scope = ApiTokenScopes.WriteAll });
        Assert.That(created.Data, Is.Not.Null, created.Error?.Message);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);
        using var robot = _Api.CreateClient();
        robot.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Data!.Token);

        using var answer = await robot.PostAsync($"/api/pbs/{record}/datastores/backups/gc", null);

        var read = await answer.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(read!.Error?.Message, Is.EqualTo(NoSecret));
        Assert.That(_Far.Sent("clean.start"), Is.Empty);
    }

    [Test]
    public async Task KeylessRestore_WhenOnlyTheModuleHasTheSecret_ShouldSayItThenTheWayByHand()
    {
        var record = await SecretLessAsync();
        var server = await _Api.Services.GetRequiredService<IPbsServerRepository>().GetAsync(record, CancellationToken.None);
        var keyless = new PbsKeylessRestore(_Api.Services.GetRequiredService<IProxmoxClientFactory>(), _Api.Services.GetRequiredService<IAuditService>(), NullLogger<PbsKeylessRestore>.Instance);

        Assert.That(await keyless.RefusalAsync(server!, "backups", null, CancellationToken.None), Is.EqualTo($"{NoSecret} {Messages.PbsRestore_KeylessManual}"));
    }

    /// <summary>A PBS linked by hand, whose secret wilco erased.</summary>
    private async Task<string> SecretLessAsync()
    {
        var record = await DeclaredHereAsync("pbs");
        var linked = await LinkedByHandAsync("pbs", record, r => r with { ForgetSecret = true });
        Assert.That(linked.Data, Is.EqualTo(new ModulePlaceLinkedDto(true, null)), linked.Error?.Message);
        return record;
    }
}
