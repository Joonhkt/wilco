using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Client page "operator view" end to end, against the fake Metz cluster and the fake Semaphore (templates "Relancer les services" and
///     "Relancer le tunnel VPN"): levels 1 and 2, client lock (409 during an operation), "Restart all" sequence (database then
///     application, end traced), .rdp file without secret, refusals traced.
/// </summary>
[TestFixture]
public sealed class ClientActionsIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string SemaphoreToken = "jeton-semaphore-fiche";
    private const string ServicesUrl = "http://fake-services.test";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private DatacenterDto _Metz = null!;
    private HttpClient _Admin = null!;
    private HttpClient _Operator = null!;
    private HttpClient _SupportAcme = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        // 150 ms per log line: a restart still lasts a few seconds, the lock is visible.
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(150) },
            configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();

        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        })
        {
            FakeServices = () => _Services.GetTestServer(),
            // End of a restart seen as fast as possible (2 s, the minimum): the client lock is lifted without waiting for the default pass.
            SavedSettings = new Dictionary<string, string>
            {
                [global::Entities.Settings.ClientsSettings.RunWatchSeconds.Key] = "2", [global::Entities.Settings.MaintenanceSettings.PollSeconds.Key] = "1"
            }
        };
        // VMs under HA (acme): stopped 2 s after the request, like the Proxmox HA manager (short "hastop" task).
        await _Factory.InitializeFakeMetzAsync(o => o with { HaStopAfter = TimeSpan.FromSeconds(2) });

        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Metz = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        });
        await SendAsync<ClientImportResultDto>(_Admin, HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = _Metz.Id });

        _Operator = await PersonAsync("marc.metz", Profiles.OperateurClient, ScopeType.All, null);
        _SupportAcme = await PersonAsync("support.acme", Profiles.SupportClient, ScopeType.Client, "acme");
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Niveaux

    [Test]
    public async Task Detail_WhenLevel1OrLevel2_ShouldOfferTheMatchingButtons()
    {
        var level1 = await GetAsync<ClientDetailDto>(_SupportAcme, "/api/clients/acme");
        var level2 = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/acme");

        Assert.Multiple(() =>
        {
            Assert.That(level1.CanLevel2, Is.False, "Support client : niveau 1");
            Assert.That(level1.CanRelaunchApp, Is.True, "template « Relancer les services » trouvé");
            Assert.That(level1.CanRelaunchVpn, Is.True);
            Assert.That(level2.CanLevel2, Is.True, "Opérateur client : « Mettre à jour les clients »");
            Assert.That(level2.Totals.Vms, Is.EqualTo(level2.Vms.Count));
            Assert.That(level2.Totals.Vcpu, Is.EqualTo(level2.Vms.Sum(v => v.CpuCores)));
            Assert.That(level2.Totals.StorageBytes, Is.GreaterThan(0), "disques lus dans la configuration des VM");
            Assert.That(level2.Links.Semaphore, Is.EqualTo(ServicesUrl + "/semaphore/project/1/environment"));
            Assert.That(level2.Links.Guacamole, Is.False, "adresse de Guacamole non réglée : bouton masqué");
        });
    }

    [Test]
    public async Task Detail_WhenTheClientIsAMemberOfAGroup_ShouldAnswerLikeTheFormerClientScope()
    {
        var group = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "client-acme-" + Guid.NewGuid().ToString("N")[..6], Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Client, Id = "acme", Label = "acme" }]
        });
        var member = await PersonAsync("groupe.acme", Profiles.SupportClient, ScopeType.Group, group.Id);
        var other = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).First(c => c.Code != "acme").Code;

        var own = await GetAsync<ClientDetailDto>(member, "/api/clients/acme");
        var former = await GetAsync<ClientDetailDto>(_SupportAcme, "/api/clients/acme");
        using var foreign = await member.GetAsync($"/api/clients/{other}");
        using var formerForeign = await _SupportAcme.GetAsync($"/api/clients/{other}");

        Assert.Multiple(() =>
        {
            Assert.That(own.CanLevel2, Is.EqualTo(former.CanLevel2));
            Assert.That(own.Vms.Select(v => v.VmId), Is.EqualTo(former.Vms.Select(v => v.VmId)));
            Assert.That(foreign.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));
            Assert.That(foreign.StatusCode, Is.EqualTo(formerForeign.StatusCode), "comme l'ancien périmètre « client »");
        });
    }

    [Test]
    public async Task RunAction_WhenLevel1AsksForALevel2Button_ShouldRefuseAndAuditIt()
    {
        await ArmClientAsync(_SupportAcme, "acme");

        using var response = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/actions", new ClientActionRequest { Action = ClientActionKind.RestartAll }, ApiFactory.Json);
        var denied = (await AuditAsync(AuditActions.AccessDenied)).Where(a => a.EntityId == "client:acme").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(denied.Any(a => a.Details!.Contains("Mettre à jour", StringComparison.OrdinalIgnoreCase) || a.Details!.Contains("403", StringComparison.Ordinal)),
                Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task Detail_WhenThePoolWasDeletedInProxmox_ShouldRaiseAPoolMissingAlert()
    {
        using var pve = _Factory.CreateFakePveClient();
        (await pve.PostAsync("api2/json/pools", new FormUrlEncodedContent(new Dictionary<string, string> { ["poolid"] = "vide", ["comment"] = "Client Vide" }))).Dispose();
        await SendAsync<ClientDto>(_Admin, HttpMethod.Post, "/api/clients-registry", new ClientUpsertRequest
        {
            Code = "vide", Name = "Client Vide", DatacenterId = _Metz.Id, Pool = "vide"
        });
        var before = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/vide");
        (await pve.DeleteAsync("api2/json/pools/vide")).Dispose();

        var detail = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/vide");
        var accueil = await GetAsync<AccueilClientsDto>(_Operator, "/api/clients/accueil");

        Assert.Multiple(() =>
        {
            Assert.That(before.Alerts, Is.Empty, "pool vide mais présent : rien à dire");
            Assert.That(detail.Alerts.Select(a => a.Kind), Is.EqualTo(new[] { ClientAlertKind.PoolMissing }), "pool supprimé : dit, pas « aucune VM » seul");
            Assert.That(detail.Alerts[0].Message, Does.Contain("vide").And.Contain("Metz"));
            Assert.That(accueil.Clients.Single(c => c.Code == "vide").Alerts.Select(a => a.Kind), Does.Contain(ClientAlertKind.PoolMissing), "à l'accueil aussi");
        });
    }

    // ------------------------------------------------------------------------------------------- Restart and lock

    [Test]
    public async Task RunAction_WhenRelaunchRuns_ShouldLockTheClientUntilItEnds()
    {
        await ArmClientAsync(_SupportAcme, "acme");

        var result = await SendAsync<ClientActionResultDto>(_SupportAcme, HttpMethod.Post, "/api/clients/acme/actions",
            new ClientActionRequest { Action = ClientActionKind.RelaunchApp });
        var locked = await GetAsync<ClientLockStateDto>(_SupportAcme, "/api/clients/acme/lock");
        using var second = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/actions", new ClientActionRequest { Action = ClientActionKind.RelaunchVpn }, ApiFactory.Json);
        using var check = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/checks", new ClientCheckRequest { Scope = ClientCheckScope.Vpn }, ApiFactory.Json);
        var secondError = await ErrorAsync(second);
        var unlocked = await WaitUnlockedAsync(_SupportAcme, "acme");
        var mine = await GetAsync<IReadOnlyList<ClientRunDto>>(_SupportAcme, "/api/clients/runs/mine");
        var runs = (await AuditAsync(AuditActions.ClientRun)).Where(a => a.EntityId == "acme").ToList();
        // End traced just after the task closes (which lifts the lock): waited for, not read only once.
        var ends = await WaitForAsync(async () => (await AuditAsync(AuditActions.ClientRunEnd)).Where(a => a.EntityId == "acme").ToList(), e => e.Count > 0);

        Assert.Multiple(() =>
        {
            Assert.That(result.Run is { Kind: ClientRunKind.Action, OperationId: null, Label: "Relance des services de l'application" }, Is.True, "tâche suivie comme une opération");
            Assert.That(locked.Lock?.Source, Is.EqualTo(ClientLockSource.Semaphore), "client verrouillé pendant la relance");
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "deuxième geste refusé");
            Assert.That(secondError?.Message, Does.Contain("Relance des services de l'application"), "le refus nomme l'opération en cours");
            Assert.That(check.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "« Vérifier » aussi bloqué");
            Assert.That(unlocked, Is.True, "verrou levé à la fin de la tâche");
            Assert.That(runs.Any(a => a.Success && a.Details!.Contains("Relancer les services", StringComparison.Ordinal)), Is.True, "lancement tracé");
            Assert.That(runs.Any(a => !a.Success && a.Details!.Contains("Refus de", StringComparison.Ordinal)), Is.True, "refus tracé");
            Assert.That(ends, Is.Not.Empty, "fin de la tâche tracée");
            Assert.That(mine.Any(r => r.Id == result.Run!.Id && r.ClientCode == "acme"), Is.True, "dans « Mes actions » de la personne");
        });
    }

    [Test]
    public async Task RunAction_WhenDatacenterIsNotArmed_ShouldRefuseWithDatacenterLocked()
    {
        (await _Operator.DeleteAsync("/api/clients/citadel/arming")).Dispose();

        using var response = await _Operator.PostAsJsonAsync("/api/clients/citadel/actions", new ClientActionRequest { Action = ClientActionKind.RelaunchVpn }, ApiFactory.Json);
        var error = await ErrorAsync(response);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        });
    }

    [Test]
    public async Task RunAction_WhenTwoRelaunchesStartAtOnce_ShouldLaunchOnlyOne()
    {
        await ArmClientAsync(_Operator, "boreal");

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            _Operator.PostAsJsonAsync("/api/clients/boreal/actions", new ClientActionRequest { Action = ClientActionKind.RelaunchApp }, ApiFactory.Json)));
        var codes = responses.Select(r => r.StatusCode).ToList();
        responses.ToList().ForEach(r => r.Dispose());
        await WaitUnlockedAsync(_Operator, "boreal");

        Assert.Multiple(() =>
        {
            Assert.That(codes.Count(c => c == HttpStatusCode.OK), Is.EqualTo(1), string.Join(", ", codes));
            Assert.That(codes.Count(c => c == HttpStatusCode.Conflict), Is.EqualTo(3), "les autres : opération en cours, ou lancement en cours");
        });
    }

    [Test]
    public async Task Lock_WhenTheSemaphoreConnectorIsOffDuringARelaunch_ShouldUnlockWithAGreyBannerAndAnAuditLine()
    {
        await ArmClientAsync(_Operator, "delta");
        var run = (await SendAsync<ClientActionResultDto>(_Operator, HttpMethod.Post, "/api/clients/delta/actions",
            new ClientActionRequest { Action = ClientActionKind.RelaunchApp })).Run!;
        var semaphore = new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        };
        ClientLockStateDto off;
        ClientDetailDto detail;
        try
        {
            await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", semaphore with { Enabled = false });
            off = await GetAsync<ClientLockStateDto>(_Operator, "/api/clients/delta/lock");
            detail = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/delta");
        }
        finally
        {
            await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", semaphore);
        }

        var audit = (await AuditAsync(AuditActions.ClientRun)).Where(a => a.EntityId == "delta" && a.Details!.Contains("plus suivie", StringComparison.Ordinal)).ToList();
        var unlocked = await WaitUnlockedAsync(_Operator, "delta");

        Assert.Multiple(() =>
        {
            Assert.That(off.Lock, Is.Null, "connecteur coupé : la tâche ne bloque plus le client");
            Assert.That(off.Unfollowed?.Select(r => r.Id), Is.EqualTo(new[] { run.Id }), "mais elle est dite (bandeau gris)");
            Assert.That(detail.Unfollowed.Select(r => r.Id), Is.EqualTo(new[] { run.Id }));
            Assert.That(audit, Has.Count.EqualTo(1), "déverrouillage tracé, une fois");
            Assert.That(unlocked, Is.True, "connecteur rétabli : la tâche est relue jusqu'à sa fin");
        });
    }

    // ------------------------------------------------------------------------------------------- Sequence

    [Test]
    public async Task RunAction_WhenLevel2RestartsAll_ShouldRebootTheDatabaseFirstAndAuditTheEnd()
    {
        await ArmClientAsync(_Operator, "eole");
        var detail = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/eole");
        var expected = ClientOperatorRules.Targets(detail.Vms, ClientActionKind.RestartAll);
        Assume.That(expected, Is.Not.Empty, "au moins une VM en marche");

        using var unconfirmed = await _Operator.PostAsJsonAsync("/api/clients/eole/actions", new ClientActionRequest { Action = ClientActionKind.RestartAll }, ApiFactory.Json);
        var result = await SendAsync<ClientActionResultDto>(_Operator, HttpMethod.Post, "/api/clients/eole/actions",
            new ClientActionRequest { Action = ClientActionKind.RestartAll, ConfirmCode = "EOLE" });
        using var during = await _Operator.PostAsJsonAsync("/api/clients/eole/actions",
            new ClientActionRequest { Action = ClientActionKind.ShutdownAll, ConfirmCode = "eole" }, ApiFactory.Json);
        var unlocked = await WaitUnlockedAsync(_Operator, "eole");
        var audit = (await AuditAsync(AuditActions.ClientOperation)).Where(a => a.EntityId == "eole").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(unconfirmed.IsSuccessStatusCode, Is.False, "couper le client entier : code du client ressaisi exigé");
            Assert.That(result.Lock is { Source: ClientLockSource.Sequence, Done: 0 } && result.Lock.Total == expected.Count, Is.True, "verrou de l'enchaînement");
            Assert.That(during.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un seul enchaînement à la fois");
            Assert.That(unlocked, Is.True);
            var launch = audit.Single(a => a.Success && a.Details!.Contains("dans l'ordre", StringComparison.Ordinal));
            Assert.That(launch.Details, Does.Contain(string.Join(", ", expected.Select(v => $"{v.Name} ({v.VmId})"))), "base d'abord");
            if (expected.Any(v => v.Role == ClientOperatorRules.DatabaseRole))
                Assert.That(expected[0].Role, Is.EqualTo(ClientOperatorRules.DatabaseRole), "la base redémarre la première");
            Assert.That(audit.Any(a => a.Success && a.Details!.Contains($"terminé : {expected.Count} VM sur {expected.Count}", StringComparison.Ordinal)), Is.True,
                string.Join("\n", audit.Select(a => a.Details)));
        });
    }

    [Test]
    public async Task Detail_WhenTheFicheHasNoSemaphoreEnvironment_ShouldNotOfferTheRelaunches()
    {
        var fjord = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "fjord");
        Assume.That(fjord.SemaphoreEnvironmentId, Is.Not.Null, "environnement rapproché à l'import");
        var original = new ClientUpsertRequest
        {
            Code = fjord.Code, Name = fjord.Name, DatacenterId = fjord.DatacenterId, Pool = fjord.Pool, SemaphoreProjectId = fjord.SemaphoreProjectId,
            SemaphoreEnvironmentId = fjord.SemaphoreEnvironmentId, GuacamoleGroup = fjord.GuacamoleGroup, UptimeFilter = fjord.UptimeFilter,
            AppVersion = fjord.AppVersion, Contact = fjord.Contact, MaintenanceWindow = fjord.MaintenanceWindow, Notes = fjord.Notes, Active = fjord.Active
        };
        // The "Update" operation of the catalog, offered according to the fake Semaphore: the big "Update the application" button.
        if ((await GetAsync<IReadOnlyList<ClientOperationDto>>(_Operator, "/api/clients-catalog")).All(o => o.Category != ClientOperationCategory.Update))
        {
            var proposals = (await GetAsync<ClientCatalogProposalsDto>(_Operator, "/api/clients-catalog/proposals")).Proposals;
            await SendAsync<IReadOnlyList<ClientOperationDto>>(_Operator, HttpMethod.Post, "/api/clients-catalog/import", new ClientCatalogImportRequest
            {
                Operations = [.. proposals.Select(p => p.Operation).Where(o => o.Category == ClientOperationCategory.Update).Take(1)]
            });
        }

        var before = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/fjord");
        try
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original with { SemaphoreEnvironmentId = null });

            var detail = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/fjord");

            Assert.Multiple(() =>
            {
                Assert.That(detail.CanRelaunchApp, Is.False, "sans environnement, la relance est refusée : pas de bouton");
                Assert.That(detail.CanRelaunchVpn, Is.False);
                Assert.That(before.UpdateOperation, Is.Not.Null, "avec l'environnement : « Mettre à jour l'application »");
                Assert.That(detail.UpdateOperation, Is.Null, "sans lui, la mise à jour est refusée : pas de gros bouton");
            });
        }
        finally
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original);
        }
    }

    [Test]
    public async Task RunAction_WhenTheDatacenterDoesNotAnswer_ShouldSaySoRatherThanNoVm()
    {
        await ArmClientAsync(_Operator, "fjord");
        var host = new Uri(_Metz.ApiUrl).Host;
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        _Factory.Network.Kill(host);
        inventory.Invalidate(_Metz.Id);
        try
        {
            using var response = await _Operator.PostAsJsonAsync("/api/clients/fjord/actions", new ClientActionRequest { Action = ClientActionKind.StartAll }, ApiFactory.Json);
            var error = await ErrorAsync(response);

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That(error?.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
                Assert.That(error?.Message, Does.Contain("Metz").And.Not.Contains("aucune VM"), "le datacenter qui ne répond pas, pas « aucune VM »");
            });
        }
        finally
        {
            _Factory.Network.Revive(host);
            inventory.Invalidate(_Metz.Id);
        }
    }

    [Test]
    public async Task RunAction_WhenVmsAreUnderHa_ShouldWaitForEachToStopBeforeTheNext()
    {
        await ArmClientAsync(_Operator, "acme");
        var detail = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/acme");
        var targets = ClientOperatorRules.Targets(detail.Vms, ClientActionKind.ShutdownAll);
        Assume.That(targets.Count, Is.GreaterThan(1), "plusieurs VM en marche, dont celles sous HA");

        await SendAsync<ClientActionResultDto>(_Operator, HttpMethod.Post, "/api/clients/acme/actions",
            new ClientActionRequest { Action = ClientActionKind.ShutdownAll, ConfirmCode = "acme" });
        // Seen as soon as the end is traced: a VM under HA only stops after its "hastop" task, the next one (the database last) waits for it.
        var end = await WaitForAsync(async () => (await AuditAsync(AuditActions.ClientOperation)).FirstOrDefault(a => a.EntityId == "acme"
                && a.Details!.Contains("« Arrêt du client » terminé", StringComparison.Ordinal)), e => e is not null);
        var running = targets.Where(v => _Factory.FakePveState.Guest(v.Node, "qemu", v.VmId).Status != "stopped").Select(v => v.Name).ToList();
        var unlocked = await WaitUnlockedAsync(_Operator, "acme");

        // Started again for the other tests of the page.
        await SendAsync<ClientActionResultDto>(_Operator, HttpMethod.Post, "/api/clients/acme/actions", new ClientActionRequest { Action = ClientActionKind.StartAll });
        await WaitUnlockedAsync(_Operator, "acme");

        Assert.Multiple(() =>
        {
            Assert.That(unlocked, Is.True);
            Assert.That(running, Is.Empty, "« terminé » seulement une fois chaque VM vue arrêtée");
            Assert.That(end, Is.Not.Null, "fin tracée");
        });
    }

    /// <summary>
    ///     R9 qualification (V7A): "Shut down all" runs in the background VM by VM; a VM removed from the client's pool during the sequence is never
    ///     hit (scope reread at each step), the sequence stops before it and says so.
    /// </summary>
    [Test]
    public async Task RunAction_WhenAVmLeavesTheClientPoolDuringTheSequence_ShouldNotTouchIt()
    {
        await ArmClientAsync(_Operator, "acme");
        var detail = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/acme");
        var targets = ClientOperatorRules.Targets(detail.Vms, ClientActionKind.ShutdownAll);
        Assume.That(targets.Count, Is.GreaterThan(1), "plusieurs VM en marche (la première sous HA : 2 s)");
        var last = _Factory.FakePveState.Guest(targets[^1].Node, "qemu", targets[^1].VmId);
        var pool = last.Pool;

        await SendAsync<ClientActionResultDto>(_Operator, HttpMethod.Post, "/api/clients/acme/actions",
            new ClientActionRequest { Action = ClientActionKind.ShutdownAll, ConfirmCode = "acme" });
        last.Pool = null;
        var unlocked = await WaitUnlockedAsync(_Operator, "acme");
        var status = last.Status;
        last.Pool = pool;
        var end = (await AuditAsync(AuditActions.ClientOperation)).Where(a => a.EntityId == "acme").Select(a => a.Details ?? "").ToList();

        // Started again for the other tests of the page.
        await SendAsync<ClientActionResultDto>(_Operator, HttpMethod.Post, "/api/clients/acme/actions", new ClientActionRequest { Action = ClientActionKind.StartAll });
        await WaitUnlockedAsync(_Operator, "acme");

        Assert.Multiple(() =>
        {
            Assert.That(unlocked, Is.True);
            Assert.That(status, Is.Not.EqualTo("stopped"), "VM sortie du pool du client : jamais arrêtée par l'opérateur du client");
            Assert.That(end, Has.Some.Contains("n'est plus une VM de ce client"), string.Join("\n", end));
        });
    }

    // ------------------------------------------------------------------------------------------- RDP file

    [Test]
    public async Task GetRdp_WhenVmRuns_ShouldGiveAFileWithoutSecret()
    {
        var detail = await GetAsync<ClientDetailDto>(_SupportAcme, "/api/clients/acme");
        var vm = detail.Vms.First(v => v.IsRunning);

        var file = await GetAsync<ClientRdpFileDto>(_SupportAcme, $"/api/clients/acme/vms/{vm.VmId}/rdp");
        using var other = await _SupportAcme.GetAsync("/api/clients/acme/vms/5010/rdp");

        Assert.Multiple(() =>
        {
            Assert.That(file.FileName, Is.EqualTo($"{vm.Name}.rdp"));
            Assert.That(file.Content, Does.StartWith("full address:s:"));
            Assert.That(file.Content, Does.Contain(":3389"));
            Assert.That(file.Content, Does.Not.Contain("password").IgnoreCase);
            Assert.That(file.Content, Does.Not.Contain(ApiFactory.FakeSecret), "aucun jeton");
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "VM d'un autre client");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    private static async Task<bool> WaitUnlockedAsync(HttpClient client, string code)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            if ((await GetAsync<ClientLockStateDto>(client, $"/api/clients/{code}/lock")).Lock is null)
                return true;
            await Task.Delay(300);
        }

        return false;
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var value = await read();
            if (done(value) || watch.Elapsed > TimeSpan.FromSeconds(15))
                return value;
            await Task.Delay(150);
        }
    }

    private static async Task ArmClientAsync(HttpClient client, string code)
    {
        var url = $"/api/clients/{code}/arming";
        var challenge = await client.GetChallengeAsync(url);
        var (_, body) = await client.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    private async Task<HttpClient> PersonAsync(string login, string role, ScopeType scope, string? scopeId)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = login + "@example.com" });
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role, ScopeType = scope, ScopeId = scopeId
        });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private static async Task<ErrorDetail?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error;

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        _Clients.Add(client);
        return client;
    }

    /// <summary>Same token as LocalApiTokenProvider on the interface side.</summary>
    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }
}
