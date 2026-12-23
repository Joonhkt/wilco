using System.Net;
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
///     "Restore" from PBS › Content, end to end against the fake Proxmox and the fake PBS (Local mode, accounts from the Permissions
///     page): arming veto, number taken, node in maintenance, chosen name and storage, audit; rights: "VM backups" alone
///     open the restore in place, never the new VM.
/// </summary>
[TestFixture]
public sealed class PbsRestoreIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string Ns = "pve-test";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Server = null!;
    private DatacenterDto _Production = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin"
        });
        // The "pbs" storage of the fake cluster writes to the "pve-test" namespace of the fake PBS (same address as the declared PBS server).
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs with { PbsNamespaces = [Ns] });
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Test = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC test", DatacenterProtection.Test));
        _Production = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC prod"));
        _Server = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS restauration"));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Options_WhenTheMachineStillHasItsNumberAndName_ShouldOfferBothWaysAndItsOwnName()
    {
        var snapshot = await SnapshotAsync("100");

        var options = await OptionsAsync(_Admin, _Test, snapshot);

        Assert.Multiple(() =>
        {
            Assert.That(options.Existing?.VmId, Is.EqualTo(100));
            Assert.That(options.BackupName, Is.EqualTo(options.Existing?.Name), "nom lu dans la configuration de la sauvegarde");
            Assert.That(options.NewName, Is.EqualTo(options.BackupName), "son nom, jamais « -restauree »");
            Assert.That(options.KeyRefused, Is.False, "stockage sans clé : comme avant");
            Assert.That(options is { CanCreate: true, CanRestoreInPlace: true }, Is.True);
            Assert.That(options.FirstFreeVmId, Is.GreaterThan(0).And.Not.EqualTo(100), "le n° libre proposé à « Nouvelle VM » n'est pas celui de la machine qui existe");
            Assert.That(options.Storages, Is.Not.Empty);
            Assert.That(options.Storages.All(s => s.Content.Contains("images", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public async Task Options_WhenTheMachineStillRuns_ShouldOfferItsOriginHostFirstWithTheRamOfEachNode()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);

        Assert.Multiple(() =>
        {
            Assert.That(options.OriginNode, Is.EqualTo(options.Existing?.Node), "l'hôte d'origine est celui de la VM");
            Assert.That(options.Nodes[0], Is.EqualTo(options.OriginNode), "proposé d'abord");
            Assert.That(options.NodeLoads.Select(n => n.Name), Is.EqualTo(options.Nodes), "mêmes nœuds, même ordre");
            Assert.That(options.NodeLoads.All(n => n.MemTotal > 0), Is.True, "RAM connue pour afficher la RAM libre");
        });
    }

    [Test]
    public async Task Restore_WhenAllIsValid_ShouldCreateTheVmUnderTheChosenNameAndAuditIt()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);
        var request = Request(options, snapshot) with { Name = "dev-sql-copie" };

        var result = await SendAsync<OperationResult>(_Admin, HttpMethod.Post, Url(_Test), request);
        var created = await WaitForGuestAsync(_Test, options.NextVmId);
        var audit = (await GetAsync<AuditPage>(_Admin, $"/api/audit?datacenterId={_Test.Id}&action={AuditActions.Restore}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(result.Upid, Is.Not.Empty);
            Assert.That(created.Name, Is.EqualTo("dev-sql-copie"), "nom choisi, pas celui de l'originale");
            Assert.That(audit.Any(e => e.Success && e.Details!.Contains($"nouvelle machine={options.NextVmId}", StringComparison.Ordinal)
                                       && e.Details.Contains("nom=dev-sql-copie", StringComparison.Ordinal)), Is.True);
        });
    }

    /// <summary>
    ///     Three restores started together on the same storage of a node (Proxmox: "can't lock file '/var/lock/pve-manager/pve-storage-…'
    ///     - got timeout"): only one at a time, the others queued (job, rank), and all succeed.
    /// </summary>
    [Test]
    public async Task Restore_WhenThreeRestoresStartTogetherOnTheSameStorage_ShouldQueueThemAndAllSucceed()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);
        var node = options.Nodes[0];
        var storage = options.Storages.First(s => s.Node == node).Storage;
        var ids = Enumerable.Range(0, 3).Select(i => options.NextVmId + 20 + i).ToList();

        var responses = await Task.WhenAll(ids.Select(id => _Admin.PostAsJsonAsync(Url(_Test),
            Request(options, snapshot) with { Node = node, TargetStorage = storage, NewVmId = id, Name = $"file-{id}" }, ApiFactory.Json)));
        var results = new List<OperationResult>();
        foreach (var response in responses)
        {
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
            Assert.That(body?.Success, Is.True, $"{(int)response.StatusCode} {body?.Error?.Message}");
            results.Add(body!.Data!);
        }

        var statuses = await WaitForRestoresAsync(ids);

        Assert.Multiple(() =>
        {
            Assert.That(results.Count(r => r.Job is null), Is.EqualTo(1), "une seule part tout de suite");
            Assert.That(results.Where(r => r.Job is not null).All(r => r.Waiting?.Contains("rang", StringComparison.Ordinal) == true), Is.True, "les autres : en file, avec leur rang");
            Assert.That(results.Where(r => r.Job is not null).Select(r => r.Job!.Origin), Is.All.AnyOf(ids.Select(id => global::Entities.Services.AppLinks.Guest(_Test.Id, id)).Cast<object>().ToArray()),
                "le job en file a pour origine la fiche de la VM qui naît (la page « VM supprimée » de ce n° le reconnaît)");
            Assert.That(statuses.Values, Is.All.EqualTo("OK"), "aucune restauration en échec de verrou : " + string.Join(" | ", statuses.Select(s => $"{s.Key}={s.Value}")));
            Assert.That(statuses, Has.Count.EqualTo(3));
        });
    }

    /// <summary>Waits for the three restores (VMs created then unlocked) and returns the final state of their task, read in the audit.</summary>
    private async Task<Dictionary<int, string?>> WaitForRestoresAsync(IReadOnlyList<int> ids)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            var audit = (await GetAsync<AuditPage>(_Admin, $"/api/audit?datacenterId={_Test.Id}&action={AuditActions.Restore}&pageSize=200")).Items;
            var statuses = ids.ToDictionary(id => id, id => audit.FirstOrDefault(e => e.Details!.Contains($"nouvelle machine={id};", StringComparison.Ordinal))?.TaskStatus);
            if (statuses.Values.All(s => s is not (null or "Running")))
                return statuses;
            await Task.Delay(250);
        }

        Assert.Fail("restaurations jamais terminées");
        throw new InvalidOperationException("inaccessible");
    }

    [Test]
    public async Task Restore_WhenRestoringToANewVm_ShouldMakeAMarkedCopyOutsideTheClientWithTheOriginalMac()
    {
        var original = _Factory.FakePveState.Guest((await WaitForGuestAsync(_Test, 100)).Node, "qemu", 100);
        var (pool, tags) = (original.Pool, original.Config.GetValueOrDefault("tags"));
        original.Pool = "client-acme";
        original.Config["onboot"] = "1";
        original.Config["tags"] = "client;acme";
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);

        await SendAsync<OperationResult>(_Admin, HttpMethod.Post, Url(_Test), Request(options, snapshot) with { Name = "copie-mac" });
        var created = await WaitForGuestAsync(_Test, options.NextVmId);
        var copy = _Factory.FakePveState.Guest(created.Node, "qemu", options.NextVmId);
        original.Pool = pool;
        if (tags is null)
            original.Config.Remove("tags");
        else
            original.Config["tags"] = tags;

        Assert.Multiple(() =>
        {
            Assert.That(copy.Pool, Is.Null, "hors du pool, donc du client");
            Assert.That(copy.Config["onboot"], Is.EqualTo("0"));
            Assert.That(copy.Config["tags"], Is.EqualTo("restauration"));
            Assert.That(copy.Config["description"], Does.Contain("restauration"));
            Assert.That(copy.Config["net0"].Split(',')[0], Is.EqualTo(original.Config["net0"].Split(',')[0]), "MAC d'origine gardée sans « Régénérer »");
            Assert.That(copy.Config["net0"], Does.EndWith("link_down=1"), "carte réseau débranchée d'office");
            Assert.That(original.Config["net0"], Does.Not.Contain("link_down"));
        });
    }

    /// <summary>To a new VM too, "start during the copy" and the bandwidth limit go to Proxmox and to the audit.</summary>
    [Test]
    public async Task Restore_WhenLiveRestoreAndLimitAreAskedForANewVm_ShouldSendThemAndAuditThem()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);

        await SendAsync<OperationResult>(_Admin, HttpMethod.Post, Url(_Test),
            Request(options, snapshot) with { Name = "copie-live", LiveRestore = true, BwlimitMbps = 50 });
        await WaitForGuestAsync(_Test, options.NextVmId);
        // The audit write is not ordered with the appearance of the VM: read again until the entry is present.
        AuditEntryDto? entry = null;
        await ApiCalls.WaitUntilAsync(async () =>
        {
            var audit = (await GetAsync<AuditPage>(_Admin, $"/api/audit?datacenterId={_Test.Id}&action={AuditActions.Restore}")).Items;
            entry = audit.FirstOrDefault(e => e.Success && e.Details!.Contains("nom=copie-live", StringComparison.Ordinal));
            return entry is not null;
        }, 15 * ApiFactory.SlowMachineFactor, "entrée d'audit de la restauration jamais écrite");

        Assert.Multiple(() =>
        {
            Assert.That(entry!.Details, Does.Contain(RestoreOptionsRules.Detail(true, 50)));
            Assert.That(entry!.Details, Does.Contain("start=False"), "« démarrer après » remplacé par live-restore");
        });
    }

    [Test]
    public async Task Restore_WhenOriginStoragesAreNotOnTheChosenNode_ShouldRefuseBeforeProxmoxFails()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);
        var elsewhere = options.Nodes.First(n => PbsRestoreRules.MissingOrigins(options.OriginStorages, options.Storages, n).Count > 0);

        var response = await _Admin.PostAsJsonAsync(Url(_Test), Request(options, snapshot) with { Node = elsewhere, TargetStorage = "" }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(options.OriginStorages, Does.Contain("zfs-fast"), "disque de dev-sql-01, local à son nœud");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body?.Error?.Message, Does.Contain("zfs-fast").And.Contain(elsewhere));
        });
    }

    [Test]
    public async Task Restore_WhenTheNumberIsTaken_ShouldAnswerConflictWithoutCallingProxmox()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);

        var response = await _Admin.PostAsJsonAsync(Url(_Test), Request(options, snapshot) with { NewVmId = 100 }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task Restore_WhenTheNodeIsInHaMaintenance_ShouldRefuseIt()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Test, snapshot);
        var node = options.Nodes[0];
        _Factory.FakePveState.SetHaMaintenance(node, true);
        try
        {
            var response = await _Admin.PostAsJsonAsync(Url(_Test), Request(options, snapshot) with { Node = node }, ApiFactory.Json);
            var after = await OptionsAsync(_Admin, _Test, snapshot);

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(after.Nodes, Does.Not.Contain(node), "nœud en maintenance retiré des choix");
            });
        }
        finally
        {
            _Factory.FakePveState.SetHaMaintenance(node, false);
        }
    }

    [Test]
    public async Task Restore_WhenTheDatacenterIsNotArmed_ShouldBeRefusedByTheVeto()
    {
        var snapshot = await SnapshotAsync("100");
        var options = await OptionsAsync(_Admin, _Production, snapshot);

        var response = await _Admin.PostAsJsonAsync(Url(_Production), Request(options, snapshot), ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.False);
            Assert.That(body!.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        });
    }

    [Test]
    public async Task Options_WhenTheUserHasOnlyVmBackups_ShouldOfferInPlaceOnlyAndRefuseTheNewVm()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Restauration seule", Description = "Sauvegardes des VM", Functions = [Capabilities.VmBackups]
        });
        var user = await ActivateAsync("restauration.seule", "Restauration Seule");
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = role.Id, ScopeType = ScopeType.Datacenter, ScopeId = _Test.Id,
            ScopeLabel = _Test.Name
        });
        var snapshot = await SnapshotAsync("100");
        var orphan = await SnapshotAsync("120");

        var options = await OptionsAsync(user.Client, _Test, snapshot);
        var newVm = await user.Client.PostAsJsonAsync(Url(_Test), Request(await OptionsAsync(_Admin, _Test, snapshot), snapshot), ApiFactory.Json);
        var deleted = await user.Client.GetAsync(OptionsUrl(_Test, orphan));

        Assert.Multiple(() =>
        {
            Assert.That(options is { CanCreate: false, CanRestoreInPlace: true }, Is.True, "à sa place seulement");
            Assert.That(newVm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "nouvelle VM : « Création des VM » exigée");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "VM supprimée : rien de permis sans la création");
        });
    }

    [Test]
    public async Task Options_WhenTheUserCanOnlyRestoreInPlace_ShouldNotListTheRestOfTheDatacenter()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Restauration à sa place", Description = "Sauvegardes des VM", Functions = [Capabilities.VmBackups]
        });
        var user = await ActivateAsync("restauration.place", "Restauration Place");
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = role.Id, ScopeType = ScopeType.Datacenter, ScopeId = _Test.Id,
            ScopeLabel = _Test.Name
        });
        var snapshot = await SnapshotAsync("100");

        var options = await OptionsAsync(user.Client, _Test, snapshot);

        Assert.Multiple(() =>
        {
            Assert.That(options is { CanCreate: false, CanRestoreInPlace: true }, Is.True);
            Assert.That(options.Existing?.VmId, Is.EqualTo(100));
            Assert.That(options.UsedNames, Is.Empty, "noms des autres machines : seulement pour la nouvelle VM");
            Assert.That(options.Nodes, Is.Empty);
            Assert.That(options.NodeLoads, Is.Empty);
            Assert.That(options.Storages, Is.Empty);
            Assert.That(options.PbsGroupIds, Is.Empty);
        });
    }

    /// <summary>Like the window: original storages if they are on the proposed node, otherwise the freest of that node.</summary>
    private static PbsRestoreRequest Request(PbsRestoreOptionsDto options, PbsSnapshotDto snapshot) => new()
    {
        Storage = options.Storage, BackupType = snapshot.BackupType, BackupId = snapshot.BackupId, Time = snapshot.Time, Node = options.Nodes[0],
        NewVmId = options.NextVmId,
        TargetStorage = PbsRestoreRules.MissingOrigins(options.OriginStorages, options.Storages, options.Nodes[0]).Count == 0
            ? ""
            : options.Storages.First(s => s.Node == options.Nodes[0]).Storage
    };

    private string Url(DatacenterDto dc) => $"/api/datacenters/{dc.Id}/pbs-restore/{_Server.Id}/backups?ns={Ns}";

    private string OptionsUrl(DatacenterDto dc, PbsSnapshotDto snapshot) =>
        $"/api/datacenters/{dc.Id}/pbs-restore/{_Server.Id}/backups/options?ns={Ns}&type={snapshot.BackupType}&id={snapshot.BackupId}" +
        $"&time={snapshot.Time.ToUnixTimeSeconds()}";

    private Task<PbsRestoreOptionsDto> OptionsAsync(HttpClient client, DatacenterDto dc, PbsSnapshotDto snapshot) =>
        GetAsync<PbsRestoreOptionsDto>(client, OptionsUrl(dc, snapshot));

    private async Task<PbsSnapshotDto> SnapshotAsync(string vmId) =>
        (await GetAsync<IReadOnlyList<PbsSnapshotDto>>(_Admin, $"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type=vm&backupId={vmId}&ns={Ns}"))[0];

    private async Task<GuestSummary> WaitForGuestAsync(DatacenterDto dc, int vmId)
    {
        for (var attempt = 0; attempt < 100 * ApiFactory.SlowMachineFactor; attempt++)
        {
            var response = await _Admin.GetAsync($"/api/datacenters/{dc.Id}/guests/{vmId}");
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<ApiResponse<GuestDetailDto>>(ApiFactory.Json))!.Data!.Summary;
            await Task.Delay(100);
        }

        Assert.Fail($"VM {vmId} jamais apparue");
        throw new InvalidOperationException("inaccessible");
    }

    private sealed record LocalUser(string Id, HttpClient Client);

    /// <summary>Account from the Permissions page, temporary password already replaced: its rights are active.</summary>
    private async Task<LocalUser> ActivateAsync(string login, string name)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return new LocalUser(created.User.Id, client);
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Clients.Add(client);
        return client;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
