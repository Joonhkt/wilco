using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Progress of a PBS restore end to end. The fake Proxmox writes the live log (disk after disk), the API returns it
///     through <c>/api/tasks/log</c> and the core of the application derives the overall share, the throughput and the disks from it.
/// </summary>
[TestFixture]
public sealed class RestoreProgressIntegrationTests
{
    private const string Ns = "pve-test";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Server = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin"
        });
        // Restore long enough for its log to be read while running.
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test", TaskDuration = TimeSpan.FromSeconds(6) },
            pbs => pbs with { PbsNamespaces = [Ns] });
        _Admin = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = "local:admin", ["preferred_username"] = "admin", ["roles"] = new[] { UserRoles.DevOps } },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Test = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC test", DatacenterProtection.Test));
        _Server = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS restauration"));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Log_WhenAPbsRestoreRuns_ShouldGiveARestoreProgressWithItsDisksAndRate()
    {
        var snapshot = (await SendAsync<IReadOnlyList<PbsSnapshotDto>>(HttpMethod.Get,
            $"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type=vm&backupId=100&ns={Ns}"))[0];
        var options = await SendAsync<PbsRestoreOptionsDto>(HttpMethod.Get,
            $"/api/datacenters/{_Test.Id}/pbs-restore/{_Server.Id}/backups/options?ns={Ns}&type={snapshot.BackupType}&id={snapshot.BackupId}&time={snapshot.Time.ToUnixTimeSeconds()}");
        var request = new PbsRestoreRequest
        {
            Storage = options.Storage, BackupType = snapshot.BackupType, BackupId = snapshot.BackupId, Time = snapshot.Time, Node = options.Nodes[0],
            NewVmId = options.NextVmId, Name = "copie-progression",
            TargetStorage = PbsRestoreRules.MissingOrigins(options.OriginStorages, options.Storages, options.Nodes[0]).Count == 0
                ? ""
                : options.Storages.First(s => s.Node == options.Nodes[0]).Storage
        };
        var started = await SendAsync<OperationResult>(HttpMethod.Post, $"/api/datacenters/{_Test.Id}/pbs-restore/{_Server.Id}/backups?ns={Ns}", request);

        TaskProgress? progress = null;
        for (var attempt = 0; attempt < 40 && progress?.Restore is not { Disks.Count: > 0, BytesPerSecond: > 0 }; attempt++)
        {
            await Task.Delay(150);
            var log = await SendAsync<TaskLogDto>(HttpMethod.Get, $"/api/tasks/log?datacenterId={_Test.Id}&upid={Uri.EscapeDataString(started.Upid!)}");
            progress = TaskProgressParser.Parse(log.Lines, TimeSpan.FromSeconds(attempt));
        }

        Assert.Multiple(() =>
        {
            Assert.That(progress?.Restore, Is.Not.Null, "le journal de la restauration se lit");
            Assert.That(progress!.Restore!.Disks, Is.Not.Empty);
            Assert.That(progress.Restore.BytesPerSecond, Is.GreaterThan(0));
            Assert.That(progress.Fraction, Is.GreaterThan(0).And.LessThan(1));
            Assert.That(GuestSheetRules.ProgressText(progress, "qmrestore"), Does.Contain("/s"));
        });
    }

    /// <summary>
    ///     "VM deleted" page of a number without a VM. The restore started there is seen there in the tracked tasks (same datacenter, same
    ///     number, qmrestore type: the "Restore in progress" card replaces the button), then, when it ends, the VM exists again (the page becomes
    ///     its page).
    /// </summary>
    [Test]
    public async Task Tracked_WhenARestoreRunsForANumberWithoutGuest_ShouldBeSeenByTheGonePageThenTheGuestShouldExist()
    {
        var snapshot = (await SendAsync<IReadOnlyList<PbsSnapshotDto>>(HttpMethod.Get,
            $"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type=vm&backupId=100&ns={Ns}"))[0];
        var options = await SendAsync<PbsRestoreOptionsDto>(HttpMethod.Get,
            $"/api/datacenters/{_Test.Id}/pbs-restore/{_Server.Id}/backups/options?ns={Ns}&type={snapshot.BackupType}&id={snapshot.BackupId}&time={snapshot.Time.ToUnixTimeSeconds()}");
        var vmId = options.NextVmId;
        using (var before = await _Admin.GetAsync($"/api/datacenters/{_Test.Id}/guests/{vmId}"))
            Assert.That(before.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.NotFound), "ce n° n'a pas de VM : la page « VM supprimée »");
        var request = new PbsRestoreRequest
        {
            Storage = options.Storage, BackupType = snapshot.BackupType, BackupId = snapshot.BackupId, Time = snapshot.Time, Node = options.Nodes[0], NewVmId = vmId,
            Name = "revenue",
            TargetStorage = PbsRestoreRules.MissingOrigins(options.OriginStorages, options.Storages, options.Nodes[0]).Count == 0
                ? ""
                : options.Storages.First(s => s.Node == options.Nodes[0]).Storage
        };
        var started = await SendAsync<OperationResult>(HttpMethod.Post, $"/api/datacenters/{_Test.Id}/pbs-restore/{_Server.Id}/backups?ns={Ns}", request);

        var tracked = await SendAsync<IReadOnlyList<TaskDto>>(HttpMethod.Get, "/api/tasks/tracked");
        var running = GuestGoneRestoreRules.Running(tracked, _Test.Id, vmId);
        Assert.That(running?.Upid, Is.EqualTo(started.Upid), "la page voit la restauration en cours de ce n°");

        TaskDto? done = null;
        for (var attempt = 0; attempt < 80 && done is null; attempt++)
        {
            await Task.Delay(250);
            tracked = await SendAsync<IReadOnlyList<TaskDto>>(HttpMethod.Get, "/api/tasks/tracked");
            done = GuestGoneRestoreRules.JustSucceeded(tracked, _Test.Id, vmId, DateTimeOffset.UtcNow.AddMinutes(-5));
        }

        Assert.That(done, Is.Not.Null, "la restauration finit sans erreur");
        Assert.That(GuestGoneRestoreRules.Running(tracked, _Test.Id, vmId), Is.Null);
        var guest = await SendAsync<GuestDetailDto>(HttpMethod.Get, $"/api/datacenters/{_Test.Id}/guests/{vmId}");
        Assert.That(guest.Summary.VmId, Is.EqualTo(vmId), "la VM existe de nouveau : la page redevient sa fiche");
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
