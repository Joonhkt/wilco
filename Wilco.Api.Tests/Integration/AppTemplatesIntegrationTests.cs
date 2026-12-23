using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Application templates against the fake Proxmox: writing a template requires "Manage app templates"; in the lab, a
///     person admitted by the template installs it on their environment (Checks, Source, Installation, Cleanup by the agent); a person
///     outside the "Who" is refused; elsewhere, "Install an app" on the VM is required; the file link only works once.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class AppTemplatesIntegrationTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private const string PasskeyId = "pk-local-admin";
    private readonly List<HttpClient> _Clients = [];
    private readonly LogCapture _Logs = new();
    private DatacenterDto? _Production;

    // The simulated node of these tests plays each command through a generic write (nodes/…/fake-ssh), which a command scope does not
    // cover: under passkey, it reads it without writing. The real judgment of signed commands by the veto is covered by CommandeLibreTests.
    private bool _SignedRun;
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Datacenter = null!;
    private GuestSummary _LaboVm = null!;
    private GuestSummary _OtherVm = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key), ["Wilco:SimulatedNodeShell"] = "true"
        }, extraServices: services =>
        {
            services.AddSingleton<ILoggerProvider>(_Logs);
            // Simulated passkey (like the demo): the local authentication of these tests would take the real verifier.
            services.AddSingleton<IVerificateurPasskey, VerificateurSimule>();
            services.AddSingleton<INodeShell>(sp => new SignedRunShell(sp.GetRequiredService<Wilco.Api.Proxmox.IProxmoxClientFactory>(), this));
        });
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Admin = Client("local:admin", [UserRoles.DevOps]);
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        Assert.That((await _Admin.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await _Admin.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{_Datacenter.Id}/{node}", new { })).Success, Is.True, node);
        var running = (await _Admin.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={_Datacenter.Id}")).Guests
            .Where(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu } && OsFamilies.Of(g.OsType) != OsFamily.Windows).ToList();
        (_LaboVm, _OtherVm) = (running[0], running[1]);
        // "Install an app" on everything, through a role of the Permissions page (like a real person).
        var installer = await _Admin.PostDataAsync<RoleDto>("/api/rights/roles",
            new RoleUpsertRequest { Name = "Installateur", Description = "Rôle de test", Functions = [Capabilities.AppInstall] });
        foreach (var person in new[] { "test:bob", "test:max" })
            await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, person, installer.Id);
        await using var db = await Db();
        db.LaboEnvironments.Add(new LaboEnvironmentRow
        {
            Id = "env-apps", Name = "env-apps", OwnerId = "test:lea", OwnerName = "Lea", DatacenterId = _Datacenter.Id, ModelName = "m", State = LaboState.Ready,
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        db.LaboVms.Add(new LaboVmRow { EnvironmentId = "env-apps", VmId = _LaboVm.VmId, Name = _LaboVm.Name });
        await db.SaveChangesAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        foreach (var client in _Clients.Where(c => c != _Admin))
            client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Create_WhenTheManageRightIsMissing_ShouldBeForbiddenAndAnAdminCreatesRevisionOne()
    {
        var bob = Client("test:bob", [UserRoles.Of(Capabilities.AppInstall)]);

        using var refused = await bob.PostAsJsonAsync("/api/app-templates", Template("t-refus"), ApiFactory.Json);
        var created = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-cree"));
        var audit = await _Admin.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.AppTemplateCreate}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(created.Revision, Is.EqualTo(1));
            Assert.That(audit.Items.Single(e => e.EntityId == "t-cree").OperationNumber, Does.StartWith("1771"));
        });
    }

    [Test]
    public async Task Install_WhenALaboDeveloperOpenedByTheTemplateTargetsHisEnvironment_ShouldRunTheFourStepsWithTheQuotedValue()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-labo") with { Users = ["test:lea"] });
        var lea = Client("test:lea", [UserRoles.WilcoLabo]);
        var before = Scripts(_LaboVm.VmId).Count;

        var job = await lea.PostDataAsync<JobDto>("/api/app-templates/install",
            new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _LaboVm.VmId, Template = "t-labo", Parameters = new Dictionary<string, string> { ["version"] = "2.5.0" } });
        var done = await FinishedAsync(job.Id);
        var scripts = Scripts(_LaboVm.VmId).Skip(before).ToList();
        var choices = await lea.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={_Datacenter.Id}&vmId={_LaboVm.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" | ", done.Steps.Select(s => $"{s.Label}:{s.State}:{s.Message}")));
            Assert.That(scripts, Has.Count.EqualTo(4));
            Assert.That(scripts[0], Does.Contain("mkdir -m 700 '/tmp/wilco-app-"));
            Assert.That(scripts[2], Does.StartWith("unset LANGUAGE; export LC_ALL=C.UTF-8; WILCO_P_VERSION='2.5.0'; readonly WILCO_P_VERSION; ").And.Contain("./install.sh --version \"${WILCO_P_VERSION}\""));
            Assert.That(scripts[3], Does.StartWith("rm -rf '/tmp/wilco-app-"));
            Assert.That(choices.Last.Single(l => l.Template == "t-labo").Version, Is.EqualTo("2.5.0"));
        });
    }

    [Test]
    public async Task Install_WhenThePersonIsNotInTheWhoOfTheTemplate_ShouldBeForbiddenAndAudited()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-qui") with { Users = ["test:lea"], Where = AppTemplateWhere.All });
        var max = Client("test:max", [UserRoles.Of(Capabilities.AppInstall)]);
        var before = Scripts(_OtherVm.VmId).Count;

        using var refused = await max.PostAsJsonAsync("/api/app-templates/install",
            new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-qui" }, ApiFactory.Json);
        var audit = await _Admin.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.AppInstall}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "rien n'est parti vers la VM");
            Assert.That(audit.Items, Has.Some.Matches<AuditEntryDto>(e => e is { Success: false } && e.OperationNumber!.StartsWith("1788", StringComparison.Ordinal)));
        });
    }

    [Test]
    public async Task Choices_WhenAnOpenTemplateIsKeptForLaboEnvironments_ShouldCountItAsElsewhereOnly()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-labo-seul") with { Everyone = true });
        var bob = Client("test:bob", [UserRoles.Of(Capabilities.AppInstall)]);

        var choices = await bob.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={_Datacenter.Id}&vmId={_OtherVm.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(choices.Templates.Select(t => t.Key), Has.No.Member("t-labo-seul"));
            Assert.That(choices.ElsewhereOnly, Is.GreaterThanOrEqualTo(1), "la fenêtre dit pourquoi le modèle n'est pas proposé");
            Assert.That(AppTemplateRules.ElsewhereKind(choices.ElsewhereOnly, choices.ElsewhereLaboOnly), Is.EqualTo(AppElsewhere.Labo),
                "VM d'un datacenter de test, modèle réservé au labo : la phrase ne cite pas les datacenters de test");
        });
    }

    [Test]
    public async Task Install_WhenOutsideTheLaboWithoutTheInstallRight_ShouldBeForbiddenAndWithItShouldRun()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-partout") with { Everyone = true, Where = AppTemplateWhere.All });
        var lea = Client("test:lea", [UserRoles.WilcoLabo]);
        var bob = Client("test:bob", [UserRoles.Of(Capabilities.AppInstall)]);
        const string url = "/api/app-templates/install";
        var request = new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-partout" };

        using var refused = await lea.PostAsJsonAsync(url, request, ApiFactory.Json);
        var job = await bob.PostDataAsync<JobDto>(url, request);
        var done = await FinishedAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(done.State, Is.EqualTo(JobState.Ok));
        });
    }

    [Test]
    public async Task Install_WhenAStepFails_ShouldStopThereAndStillCleanUp()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-echec") with { Everyone = true, Where = AppTemplateWhere.All });
        _Factory.FakePveState.AppFailOn[_OtherVm.VmId] = "install.sh";
        try
        {
            var before = Scripts(_OtherVm.VmId).Count;
            var job = await _Admin.PostDataAsync<JobDto>("/api/app-templates/install",
                new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-echec" });
            var done = await FinishedAsync(job.Id);
            var scripts = Scripts(_OtherVm.VmId).Skip(before).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.Not.EqualTo(JobState.Ok));
                Assert.That(scripts, Has.Count.EqualTo(4), "Contrôles, Source, Installation en échec, Nettoyage quand même");
                Assert.That(scripts[^1], Does.StartWith("rm -rf "));
            });
        }
        finally
        {
            _Factory.FakePveState.AppFailOn.TryRemove(_OtherVm.VmId, out _);
        }
    }

    [Test]
    public async Task Install_WhenAStepFailsOnTheSshSide_ShouldShowNeitherTheSecretNorTheScript()
    {
        const string secret = "S3cret-Valeur-42";
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-secret") with
        {
            Everyone = true, Where = AppTemplateWhere.All, InstallCommand = "./install.sh --token {{jeton}}",
            Parameters = [new AppTemplateParameter { Name = "jeton", Type = AppParameterType.Secret }], Secrets = new Dictionary<string, string> { ["jeton"] = secret }
        });
        long lastAudit;
        await using (var db = await AuditDb())
            lastAudit = await db.AuditLog.MaxAsync(a => (long?)a.Id) ?? 0;
        _Factory.FakePveState.AppSshFailOn[_OtherVm.VmId] = "install.sh";
        try
        {
            var before = Scripts(_OtherVm.VmId).Count;
            var job = await _Admin.PostDataAsync<JobDto>("/api/app-templates/install",
                new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-secret" });
            var done = await FinishedAsync(job.Id);
            var install = Scripts(_OtherVm.VmId).Skip(before).Single(s => s.Contains("install.sh", StringComparison.Ordinal));
            var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(install));
            var messages = string.Join(" | ", done.Steps.Select(s => $"{s.Label}:{s.Message}"));
            await using var db = await AuditDb();
            var audits = string.Join(" | ", await db.AuditLog.AsNoTracking().Where(a => a.Id > lastAudit).Select(a => a.Details).ToListAsync());

            Assert.Multiple(() =>
            {
                Assert.That(install, Does.Contain(secret), "le script part bien avec le secret");
                Assert.That(done.State, Is.Not.EqualTo(JobState.Ok));
                Assert.That(messages, Does.Contain("255"), "l'échec reste dit");
                Assert.That(messages, Does.Not.Contain(secret).And.Not.Contain(payload[..40]));
                Assert.That(audits, Does.Not.Contain(secret).And.Not.Contain(payload[..40]));
            });
        }
        finally
        {
            _Factory.FakePveState.AppSshFailOn.TryRemove(_OtherVm.VmId, out _);
        }
    }

    [Test]
    public async Task Install_WhenProductionPasskeyIsOnAndTheDatacenterIsATest_ShouldBeRefusedBeforeAnyStep()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-passkey") with { Everyone = true, Where = AppTemplateWhere.All });
        var before = Scripts(_OtherVm.VmId).Count;
        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, true);
        HttpResponseMessage refused;
        string body;
        AppInstallChoicesDto choices;
        try
        {
            choices = await _Admin.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={_Datacenter.Id}&vmId={_OtherVm.VmId}");
            refused = await _Admin.PostAsJsonAsync("/api/app-templates/install",
                new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-passkey" }, ApiFactory.Json);
            body = await refused.Content.ReadAsStringAsync();
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }

        using (refused)
        {
            Assert.Multiple(() =>
            {
                Assert.That((int)refused.StatusCode, Is.EqualTo(403));
                Assert.That(body, Does.Contain("datacenter de test").And.Contain("installation impossible"), "dit clairement pourquoi");
                Assert.That(choices.PasskeyBlocked, Is.True, "la fenêtre le sait avant tout essai");
                Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "aucune étape lancée");
            });
        }
    }

    [Test]
    public async Task Choices_WhenTheVmIsOutsideTheScope_ShouldNotShowItsLastInstalls()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-vu") with { Everyone = true, Where = AppTemplateWhere.All });
        var done = await FinishedAsync((await _Admin.PostDataAsync<JobDto>("/api/app-templates/install",
            new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-vu" })).Id);
        var lea = Client("test:lea", [UserRoles.WilcoLabo]);

        var choices = await lea.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={_Datacenter.Id}&vmId={_OtherVm.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok));
            Assert.That(choices.Templates, Is.Empty);
            Assert.That(choices.Last, Is.Empty, "rien d'une VM hors de sa portée");
        });
    }

    [Test]
    public async Task Install_WhenARenderedLineIsTooLong_ShouldBeRefusedBeforeAnyStep()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-long") with
        {
            Everyone = true, Where = AppTemplateWhere.All, InstallCommand = "./install.sh {{version}} " + new string('x', AppTemplateRules.MaxLineBytes - 40)
        });
        var before = Scripts(_OtherVm.VmId).Count;

        using var refused = await _Admin.PostAsJsonAsync("/api/app-templates/install",
            new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-long" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "aucune étape lancée");
        });
    }

    [Test]
    public async Task OneTimeLink_WhenUsedTwiceOrLate_ShouldServeTheFileOnceOnly()
    {
        var template = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-fichier") with
        {
            Source = AppSourceKind.Url, Url = "https://example.org/app.tgz", InstallCommand = "tar xzf {{fichier}}"
        });
        var bytes = "contenu du paquet"u8.ToArray();
        using var upload = await _Admin.PostAsync($"/api/app-templates/{template.Id}/file?fileName=app.tgz", new ByteArrayContent(bytes));
        var token = AppTemplateRules.NewLinkToken();
        var late = AppTemplateRules.NewLinkToken();
        await using (var db = await Db())
        {
            db.AppFileLinks.Add(new AppFileLinkDbRow
            {
                TokenHash = AppTemplateRules.HashToken(token), TemplateId = template.Id, DatacenterId = _Datacenter.Id, VmId = _LaboVm.VmId, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
            });
            db.AppFileLinks.Add(new AppFileLinkDbRow
            {
                TokenHash = AppTemplateRules.HashToken(late), TemplateId = template.Id, DatacenterId = _Datacenter.Id, VmId = _LaboVm.VmId, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }

        var anonymous = _Factory.CreateClient();
        _Clients.Add(anonymous);
        var first = await GetLinkAsync(anonymous, token);
        var second = await GetLinkAsync(anonymous, token);
        var expired = await GetLinkAsync(anonymous, late);

        Assert.Multiple(() =>
        {
            Assert.That(upload.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(first.Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(first.Body, Is.EqualTo(bytes));
            Assert.That(second.Status, Is.EqualTo(HttpStatusCode.NotFound), "usage unique");
            Assert.That(expired.Status, Is.EqualTo(HttpStatusCode.NotFound), "échu");
        });
    }

    [Test]
    public async Task Install_WhenPlannedThenSignedByPasskeyOnProduction_ShouldRunTheSignedCommandsAndNeverShowTheLinkToken()
    {
        var production = await ProductionAsync();
        var template = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-pk-fichier") with
        {
            Everyone = true, Where = AppTemplateWhere.All, Source = AppSourceKind.Url, Url = "https://example.org/app.tgz", InstallCommand = "tar xzf {{fichier}}"
        });
        using (var upload = await _Admin.PostAsync($"/api/app-templates/{template.Id}/file?fileName=app.tgz", new ByteArrayContent("paquet"u8.ToArray())))
            Assert.That(upload.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await PutAsync($"/api/app-templates/{template.Id}", Template("t-pk-fichier") with
        {
            Everyone = true, Where = AppTemplateWhere.All, Source = AppSourceKind.ServerFile, InstallCommand = "tar xzf {{fichier}}"
        });
        var request = new AppInstallRequest { DatacenterId = production.Id, VmId = _OtherVm.VmId, Template = "t-pk-fichier" };
        long lastAudit;
        await using (var db = await AuditDb())
            lastAudit = await db.AuditLog.MaxAsync(a => (long?)a.Id) ?? 0;
        await PasskeyAsync(true);
        try
        {
            using var unplanned = await _Admin.PostAsJsonAsync("/api/app-templates/install", request, ApiFactory.Json);
            var plan = await _Admin.PostDataAsync<AppInstallPlanDto>("/api/app-templates/install/plan", request);
            await SignAsync(production.Id, plan.ToPasskeyPlan());
            var before = Scripts(_OtherVm.VmId).Count;
            _SignedRun = true;
            var job = await _Admin.PostDataAsync<JobDto>("/api/app-templates/install", request with { PlanId = plan.PlanId });
            var done = await FinishedAsync(job.Id);
            _SignedRun = false;
            var ran = Scripts(_OtherVm.VmId).Skip(before).ToList();
            using var replay = await _Admin.PostAsJsonAsync("/api/app-templates/install", request with { PlanId = plan.PlanId }, ApiFactory.Json);
            var token = Regex.Match(string.Join("\n", ran), AppTemplateService.LinkPath + "([A-Za-z0-9_-]+)").Groups[1].Value;
            var shown = JsonSerializer.Serialize(plan) + " | " + string.Join(" | ", done.Steps.Select(st => $"{st.Label}:{st.Message}"));
            await using var audits = await AuditDb();
            var audited = string.Join(" | ", await audits.AuditLog.AsNoTracking().Where(a => a.Id > lastAudit).Select(a => a.Details).ToListAsync());

            Assert.Multiple(() =>
            {
                Assert.That((int)unplanned.StatusCode, Is.EqualTo(403), "sans plan signé, rien ne part");
                Assert.That(plan.Steps, Has.Count.EqualTo(4));
                Assert.That(plan.Targets, Does.Contain($"qemu/{_OtherVm.VmId}"));
                Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" | ", done.Steps.Select(st => st.Message)));
                Assert.That(ran, Has.Count.EqualTo(4));
                Assert.That(ran.Select(r => GuestCommandRules.FingerprintTargetPrefix + GuestCommandRules.Fingerprint(r)),
                    Is.EquivalentTo(plan.Targets.Where(t => t.StartsWith(GuestCommandRules.FingerprintTargetPrefix, StringComparison.Ordinal))),
                    "le job joue les commandes signées, rien de rendu de nouveau");
                Assert.That(token, Has.Length.GreaterThan(20), "le lien part bien avec son jeton");
                Assert.That(shown, Does.Not.Contain(token), "écran : plan, étapes, sortie");
                Assert.That(audited, Does.Not.Contain(token));
                Assert.That(string.Join(" | ", _Logs.Messages), Does.Not.Contain(token));
                Assert.That((int)replay.StatusCode, Is.EqualTo(403), "un plan ne sert qu'une fois");
            });
        }
        finally
        {
            _SignedRun = false;
            await PasskeyAsync(false);
        }
    }

    [Test]
    public async Task Plan_WhenTheTemplateHoldsASecret_ShouldNotLetAShownLineAndItsFingerprintGiveTheSecretAway()
    {
        const string secret = "azerty12";
        var production = await ProductionAsync();
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-pk-secret") with
        {
            Everyone = true, Where = AppTemplateWhere.All, InstallCommand = "./install.sh --token {{jeton}}",
            Parameters = [new AppTemplateParameter { Name = "jeton", Type = AppParameterType.Secret }], Secrets = new Dictionary<string, string> { ["jeton"] = secret }
        });
        var request = new AppInstallRequest { DatacenterId = production.Id, VmId = _OtherVm.VmId, Template = "t-pk-secret" };
        await PasskeyAsync(true);
        try
        {
            var plan = await _Admin.PostDataAsync<AppInstallPlanDto>("/api/app-templates/install/plan", request);
            // What the launcher receives: each line (secret masked) and its fingerprint to sign. It puts a tried secret in place of the
            // mask, recomputes the fingerprint and compares it: it must never tell it that it found it.
            var masked = plan.Steps.Where(s => s.Command.Contains(AppTemplateRules.Mask, StringComparison.Ordinal)).ToList();
            var guessed = masked.Select(s => GuestCommandRules.FingerprintTargetPrefix
                + GuestCommandRules.Fingerprint(s.Command.Replace(AppTemplateRules.Mask, AppTemplateRules.Quote(secret), StringComparison.Ordinal))).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(masked, Is.Not.Empty, "la ligne d'installation porte le secret, masqué");
                Assert.That(JsonSerializer.Serialize(plan), Does.Not.Contain(secret));
                Assert.That(plan.Targets.Intersect(guessed, StringComparer.Ordinal), Is.Empty, "empreinte retrouvée à partir de la ligne montrée et du secret essayé");
            });
        }
        finally
        {
            await PasskeyAsync(false);
        }
    }

    [Test]
    public async Task RunGuestCommand_WhenSignedByPasskeyOnProduction_ShouldRunTheSignedCommandAndRefuseAnotherOne()
    {
        var production = await ProductionAsync();
        // The fake node only plays a command of this working path (template step): another one is not known to it.
        const string command = "echo signe /tmp/wilco-app-x";
        var url = $"/api/datacenters/{production.Id}/guests/{_OtherVm.VmId}/command";
        await PasskeyAsync(true);
        try
        {
            await SignAsync(production.Id, PasskeyPlan.ForGuestCommand(GuestType.Qemu, _OtherVm.VmId, command));
            var before = Scripts(_OtherVm.VmId).Count;
            _SignedRun = true;
            using var signed = await _Admin.PostAsJsonAsync(url, new GuestCommandRequest { Command = command }, ApiFactory.Json);
            var signedBody = await signed.Content.ReadAsStringAsync();
            var afterSigned = Scripts(_OtherVm.VmId).Count;
            using var other = await _Admin.PostAsJsonAsync(url, new GuestCommandRequest { Command = "echo autre" }, ApiFactory.Json);
            _SignedRun = false;

            Assert.Multiple(() =>
            {
                Assert.That(signed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la commande signée passe : " + signedBody);
                Assert.That(afterSigned, Is.EqualTo(before + 1));
                Assert.That((int)other.StatusCode, Is.EqualTo(409), "une autre commande n'est pas couverte par la portée signée");
                Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(afterSigned), "rien d'autre n'est parti");
            });
        }
        finally
        {
            _SignedRun = false;
            await PasskeyAsync(false);
        }
    }

    [Test]
    public async Task RunGuestCommand_WhenProductionPasskeyIsOnAndTheDatacenterIsATest_ShouldBeRefusedBeforeAnyStepAndSaySo()
    {
        var url = $"/api/datacenters/{_Datacenter.Id}/guests/{_OtherVm.VmId}/command";
        var before = Scripts(_OtherVm.VmId).Count;
        await PasskeyAsync(true);
        try
        {
            var limits = await _Admin.GetDataAsync<GuestCommandLimitsDto>(url + "/limits");
            using var refused = await _Admin.PostAsJsonAsync(url, new GuestCommandRequest { Command = "echo test" }, ApiFactory.Json);
            var body = await refused.Content.ReadAsStringAsync();

            Assert.Multiple(() =>
            {
                Assert.That((int)refused.StatusCode, Is.EqualTo(403));
                Assert.That(body, Does.Contain("datacenter de test").And.Contain("commande impossible"));
                Assert.That(limits.ProductionPasskey, Is.True, "la fenêtre le sait avant tout essai");
                Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "rien n'est parti");
            });
        }
        finally
        {
            await PasskeyAsync(false);
        }
    }

    [Test]
    public async Task Install_WhenAStoredLineUsesAParameterInAShellCalculation_ShouldBeRefusedBeforeAnyStep()
    {
        var template = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-calc") with { Everyone = true, Where = AppTemplateWhere.All });
        // Line written before the format check: reread at launch.
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.AppTemplates.Where(t => t.Id == template.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.InstallCommand, "echo $(( {{version}} + 1 ))"));
        var before = Scripts(_OtherVm.VmId).Count;

        using var refused = await _Admin.PostAsJsonAsync("/api/app-templates/install",
            new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-calc" }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("{{version}}"));
            Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "aucune étape lancée");
        });
    }

    [Test]
    public async Task Install_WhenThePlanIsReplacedOrTheTemplateChangesAfterSigning_ShouldRunNothing()
    {
        var production = await ProductionAsync();
        var template = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-pk-change") with { Everyone = true, Where = AppTemplateWhere.All });
        var request = new AppInstallRequest { DatacenterId = production.Id, VmId = _OtherVm.VmId, Template = "t-pk-change" };
        await PasskeyAsync(true);
        try
        {
            var before = Scripts(_OtherVm.VmId).Count;
            // Plan signed then replaced by another plan (other working folder): its commands are not the signed ones.
            var signed = await _Admin.PostDataAsync<AppInstallPlanDto>("/api/app-templates/install/plan", request);
            await SignAsync(production.Id, signed.ToPasskeyPlan());
            var other = await _Admin.PostDataAsync<AppInstallPlanDto>("/api/app-templates/install/plan", request);
            using var first = await _Admin.PostAsJsonAsync("/api/app-templates/install", request with { PlanId = signed.PlanId }, ApiFactory.Json);
            var otherSigned = PasskeyPlan.ForAppInstall(_OtherVm.VmId, []).Gestures.SequenceEqual(other.Gestures)
                              && !other.Targets.Where(t => t.StartsWith(GuestCommandRules.FingerprintTargetPrefix, StringComparison.Ordinal))
                                  .Intersect(signed.Targets).Any();
            // Template changed between plan and launch: refused, to be prepared again.
            var stale = await _Admin.PostDataAsync<AppInstallPlanDto>("/api/app-templates/install/plan", request);
            await SignAsync(production.Id, stale.ToPasskeyPlan());
            await PutAsync($"/api/app-templates/{template.Id}", Template("t-pk-change") with
            {
                Everyone = true, Where = AppTemplateWhere.All, SourceCommand = "echo autre"
            });
            using var changed = await _Admin.PostAsJsonAsync("/api/app-templates/install", request with { PlanId = stale.PlanId }, ApiFactory.Json);
            var changedText = await changed.Content.ReadAsStringAsync();

            Assert.Multiple(() =>
            {
                Assert.That((int)first.StatusCode, Is.EqualTo(403), "plan remplacé : il ne sert plus");
                Assert.That(otherSigned, Is.True, "nouveau plan : dossier et commandes neufs, aucune empreinte de l'ancien plan signé");
                Assert.That((int)changed.StatusCode, Is.EqualTo(403));
                Assert.That(changedText, Does.Contain("préparez de nouveau").Or.Contain("prepare the install again"));
                Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "aucune commande jouée dans la VM");
            });
        }
        finally
        {
            await PasskeyAsync(false);
        }
    }

    [Test]
    public async Task Choices_WhenProductionPasskeyIsOn_ShouldAskForAPlanOnProductionOnly()
    {
        var production = await ProductionAsync();
        await PasskeyAsync(true);
        try
        {
            var prod = await _Admin.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={production.Id}&vmId={_OtherVm.VmId}");
            var test = await _Admin.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={_Datacenter.Id}&vmId={_OtherVm.VmId}");

            Assert.Multiple(() =>
            {
                Assert.That(prod.SignedPlan, Is.True);
                Assert.That(test.SignedPlan, Is.False);
            });
        }
        finally
        {
            await PasskeyAsync(false);
        }
    }

    [Test]
    public async Task Install_WhenALaboRowKeepsAVmidNowHeldByAnotherVm_ShouldNotTreatItAsHerLaboVm()
    {
        await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-repris") with { Users = ["test:lea"], Where = AppTemplateWhere.All });
        await using (var db = await Db())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "env-repris", Name = "env-repris", OwnerId = "test:lea", OwnerName = "Lea", DatacenterId = _Datacenter.Id, ModelName = "m", State = LaboState.Ready,
                CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
            });
            // Lab VM deleted by hand: its VMID is taken by another VM, with another name.
            db.LaboVms.Add(new LaboVmRow { EnvironmentId = "env-repris", VmId = _OtherVm.VmId, Name = _OtherVm.Name + "-supprimee" });
            await db.SaveChangesAsync();
        }

        try
        {
            var lea = Client("test:lea", [UserRoles.WilcoLabo]);
            var before = Scripts(_OtherVm.VmId).Count;

            using var refused = await lea.PostAsJsonAsync("/api/app-templates/install",
                new AppInstallRequest { DatacenterId = _Datacenter.Id, VmId = _OtherVm.VmId, Template = "t-repris" }, ApiFactory.Json);
            var choices = await lea.GetDataAsync<AppInstallChoicesDto>($"/api/app-templates/choices?datacenterId={_Datacenter.Id}&vmId={_OtherVm.VmId}");

            Assert.Multiple(() =>
            {
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(choices.Templates, Is.Empty);
                Assert.That(Scripts(_OtherVm.VmId), Has.Count.EqualTo(before), "rien joué dans la VM d'un autre");
            });
        }
        finally
        {
            await using var db = await Db();
            await db.LaboVms.Where(v => v.EnvironmentId == "env-repris").ExecuteDeleteAsync();
            await db.LaboEnvironments.Where(e => e.Id == "env-repris").ExecuteDeleteAsync();
        }
    }

    /// <summary>A template without a file uploaded on a server without an "applications" folder can be deleted: the row went, then the API answered 500 and wrote no trace.</summary>
    [Test]
    public async Task Delete_WhenNoFileWasEverSentAndTheFolderIsMissing_ShouldDeleteAndAudit()
    {
        var folder = Path.Combine(_Factory.DataDirectory, "applications");
        var created = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-sans-fichier"));
        var moved = folder + ".parked";
        if (Directory.Exists(folder))
            Directory.Move(folder, moved);
        try
        {
            using var deleted = await _Admin.DeleteAsync($"/api/app-templates/{created.Id}");
            var audit = await _Admin.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.AppTemplateDelete}&pageSize=50");

            Assert.Multiple(() =>
            {
                Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK), "pas de 500 sans dossier");
                Assert.That(audit.Items.Any(e => e.EntityId == "t-sans-fichier"), Is.True, "trace d'audit écrite");
            });
        }
        finally
        {
            if (Directory.Exists(moved))
                Directory.Move(moved, folder);
        }
    }

    [Test]
    public async Task Create_WhenTheNameOrDescriptionHoldsAHiddenCharacter_ShouldBeRefusedWithAFrenchMessage()
    {
        using var name = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-nom-cache") with { Name = "A\u200bB" }, ApiFactory.Json);
        using var bidi = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-nom-bidi") with { Name = "A\u202eB" }, ApiFactory.Json);
        using var description = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-desc-cachee") with { Description = "a\u200bb" }, ApiFactory.Json);
        using var multiline = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-desc-lignes") with { Description = "a\nb" }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(new[] { name.StatusCode, bidi.StatusCode, description.StatusCode }, Has.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await name.Content.ReadAsStringAsync(), Does.Contain("Nom : sans caractère invisible"));
            Assert.That(await description.Content.ReadAsStringAsync(), Does.Contain("Description : sans caractère invisible"));
            Assert.That(multiline.StatusCode, Is.EqualTo(HttpStatusCode.OK), "les retours à la ligne d'une description restent permis");
        });
    }

    [Test]
    public async Task Update_WhenTheTemplateWasSavedByAnotherPersonSinceItWasRead_ShouldBeRefusedWithoutOverwriting()
    {
        using var created = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-perime"), ApiFactory.Json);
        var read = (await created.Content.ReadFromJsonAsync<ApiResponse<AppTemplateDto>>(ApiFactory.Json))!.Data!;

        using var first = await _Admin.PutAsJsonAsync($"/api/app-templates/{read.Id}", Template("t-perime") with { Description = "première", ExpectedRevision = read.Revision }, ApiFactory.Json);
        using var second = await _Admin.PutAsJsonAsync($"/api/app-templates/{read.Id}", Template("t-perime") with { Description = "seconde", ExpectedRevision = read.Revision }, ApiFactory.Json);
        var current = (await _Admin.GetFromJsonAsync<ApiResponse<List<AppTemplateDto>>>("/api/app-templates", ApiFactory.Json))!.Data!.Single(t => t.Id == read.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await second.Content.ReadAsStringAsync(), Does.Contain("modifié par quelqu'un d'autre"));
            Assert.That(current.Description, Is.EqualTo("première"), "le second enregistrement n'écrase rien");
        });
    }

    [Test]
    public async Task Upload_WhenTheFileNameHasAccentsOrIsEmpty_ShouldKeepTheLettersAndAskForAName()
    {
        using var created = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-nom-fichier") with { Source = AppSourceKind.ServerFile }, ApiFactory.Json);
        var template = (await created.Content.ReadFromJsonAsync<ApiResponse<AppTemplateDto>>(ApiFactory.Json))!.Data!;

        using var accents = await _Admin.PostAsync($"/api/app-templates/{template.Id}/file?fileName={Uri.EscapeDataString("é app (1).tar.gz")}", new ByteArrayContent("x"u8.ToArray()));
        using var hidden = await _Admin.PostAsync($"/api/app-templates/{template.Id}/file?fileName={Uri.EscapeDataString("a\u202eb\u200bc.tgz")}", new ByteArrayContent("x"u8.ToArray()));
        using var empty = await _Admin.PostAsync($"/api/app-templates/{template.Id}/file?fileName=", new ByteArrayContent("x"u8.ToArray()));

        Assert.Multiple(async () =>
        {
            Assert.That((await accents.Content.ReadFromJsonAsync<ApiResponse<AppTemplateDto>>(ApiFactory.Json))!.Data!.FileName, Is.EqualTo("é_app__1_.tar.gz"));
            Assert.That((await hidden.Content.ReadFromJsonAsync<ApiResponse<AppTemplateDto>>(ApiFactory.Json))!.Data!.FileName, Is.EqualTo("a_b_c.tgz"), "contrôles et caractères cachés restent remplacés");
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await empty.Content.ReadAsStringAsync(), Does.Contain("Nom de fichier requis."));
        });
    }

    [Test]
    public async Task Setting_WhenTheHelperScriptsCatalogAddressIsNotAnHttpsAddressOfAllowedHost_ShouldBeRefused()
    {
        var key = global::Entities.Settings.HelperScriptsSettings.Source.Key;
        var answers = new List<HttpStatusCode>();
        foreach (var value in new[] { "not a url", "ftp://example.org/x", "http://example.org/x", "https://169.254.169.254/latest", "https://localhost/x" })
        {
            using var response = await _Admin.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value }, ApiFactory.Json);
            answers.Add(response.StatusCode);
        }

        using var valid = await _Admin.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "https://example.org/api/records" }, ApiFactory.Json);
        using var reset = await _Admin.DeleteAsync($"/api/settings/{key}");

        Assert.Multiple(() =>
        {
            Assert.That(answers, Has.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(valid.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Save_WhenTwoCreationsShareTheSameKeyAtOnce_ShouldAnswerConflictNever500()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var response = await _Admin.PostAsJsonAsync("/api/app-templates", Template("t-double"), ApiFactory.Json);
            return response.StatusCode;
        }));

        Assert.Multiple(() =>
        {
            Assert.That(answers.Count(a => a == HttpStatusCode.OK), Is.EqualTo(1), string.Join(", ", answers));
            Assert.That(answers.Where(a => a != HttpStatusCode.OK), Has.All.EqualTo(HttpStatusCode.Conflict), string.Join(", ", answers));
        });
    }

    [Test]
    public async Task Upload_WhenTwoFilesAreSentAtOnce_ShouldKeepEachUploadApart()
    {
        var created = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-envois"));
        var service = _Factory.Services.GetRequiredService<IAppTemplateService>();
        var first = new HeldStream([1, 2, 3]);

        var slow = service.UploadAsync(created.Id, "a.bin", first, Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var fast = await service.UploadAsync(created.Id, "b.bin", new MemoryStream([4, 5]), Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        first.Release.SetResult();
        var late = await slow;

        Assert.Multiple(() =>
        {
            Assert.That(fast.FileName, Is.EqualTo("b.bin"));
            Assert.That(late.FileName, Is.EqualTo("a.bin"));
        });
    }

    [Test]
    public async Task Upload_WhenSeveralFilesAreSentAtOnce_ShouldKeepTheFileOnDiskAndTheRowFromTheSameUpload()
    {
        var created = await _Admin.PostDataAsync<AppTemplateDto>("/api/app-templates", Template("t-envois-paire"));
        using (var upload = await _Admin.PostAsync($"/api/app-templates/{created.Id}/file?fileName=app.tgz", new ByteArrayContent("paquet"u8.ToArray())))
            Assert.That(upload.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await PutAsync($"/api/app-templates/{created.Id}", Template("t-envois-paire") with { Source = AppSourceKind.ServerFile, InstallCommand = "tar xzf {{fichier}}" });
        await using var db = await Db();
        var revision = (await db.AppTemplates.AsNoTracking().SingleAsync(t => t.Id == created.Id)).Revision;
        var service = _Factory.Services.GetRequiredService<IAppTemplateService>();

        await Task.WhenAll(Enumerable.Range(1, 8).Select(n => Task.Run(() =>
            service.UploadAsync(created.Id, $"f{n}.bin", new MemoryStream(Enumerable.Repeat((byte)n, n * 1000).ToArray()), Wilco.Api.Auth.AppUser.System,
                CancellationToken.None))));

        var row = await db.AppTemplates.AsNoTracking().SingleAsync(t => t.Id == created.Id);
        var onDisk = await File.ReadAllBytesAsync(Path.Combine(_Factory.DataDirectory, "applications", $"{created.Id}.bin"));
        Assert.Multiple(() =>
        {
            Assert.That(row.Sha256, Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(onDisk))));
            Assert.That(row.FileSize, Is.EqualTo(onDisk.Length));
            Assert.That(row.FileName, Is.EqualTo($"f{onDisk[0]}.bin"));
            Assert.That(row.Revision, Is.EqualTo(revision + 8), "chaque envoi compté une fois");
        });
    }

    /// <summary>Stream that returns a first block then waits for <see cref="Release" />: an upload still in progress.</summary>
    private sealed class HeldStream(byte[] data) : Stream
    {
        private bool _Sent;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_Sent)
            {
                await Release.Task;
                return 0;
            }

            _Sent = true;
            data.CopyTo(buffer);
            Started.SetResult();
            return data.Length;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private async Task PutAsync(string url, AppTemplateSaveRequest body)
    {
        using var response = await _Admin.PutAsJsonAsync(url, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    /// <summary>Production datacenter on the same fake Proxmox, maintenance key reached on the VM's node.</summary>
    private async Task<DatacenterDto> ProductionAsync()
    {
        if (_Production is not null)
            return _Production;
        _Production = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Production);
        Assert.That((await _Admin.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{_Production.Id}/{_OtherVm.Node}", new { })).Success, Is.True);
        return _Production;
    }

    /// <summary>"Production arming by passkey" turned on or off, an active simulated passkey for the admin, the public address set.</summary>
    private async Task PasskeyAsync(bool on)
    {
        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, on);
        await using var scope = _Factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        var stock = _Factory.Services.GetRequiredService<IStockPasskeys>();
        await settings.SetAsync(global::Entities.Settings.SecuritySettings.PublicAddress.Key, on ? "https://wilco.test" : "", Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        if (on)
            await stock.EcrireAsync(new PasskeyConnue(PasskeyId, "local:admin", "Admin", [1], [2], 0, true, EtatPasskey.Active, DateTimeOffset.UtcNow, null,
                _Factory.Services.GetRequiredService<ServicePasskeys>().Simule, "admin@wilco.test"), CancellationToken.None);
        else
            await stock.RetirerAsync(PasskeyId, CancellationToken.None);
    }

    /// <summary>Signs the scope with the simulated passkey, like the screen: challenge, response, arming.</summary>
    private async Task SignAsync(string datacenterId, PasskeyPlan plan)
    {
        var challenge = await _Admin.PostDataAsync<PasskeyChallengeDto>($"/api/datacenters/{datacenterId}/arming/passkey/challenge", plan.ToRequest());
        var response = new JsonObject
        {
            ["simule"] = true, ["id"] = PasskeyId, ["challenge"] = JsonNode.Parse(challenge.Options)!["challenge"]!.GetValue<string>()
        }.ToJsonString();
        await _Admin.PostDataAsync<ArmingStatusDto>($"/api/datacenters/{datacenterId}/arming/passkey",
            new PasskeyResponseRequest { ChallengeId = challenge.ChallengeId, Response = response });
    }

    /// <summary>
    ///     Simulated node; during a signed installation (<see cref="_SignedRun" />), the "guest-run" line goes to the fake Proxmox without going through
    ///     the simulated node's generic write, which a command scope does not cover.
    /// </summary>
    private sealed class SignedRunShell(Wilco.Api.Proxmox.IProxmoxClientFactory clients, AppTemplatesIntegrationTests owner) : INodeShell
    {
        private readonly SimulatedNodeShell _Inner = new(clients);

        public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (!owner._SignedRun || !command.StartsWith(NodeSshRules.Wire(NodeSshCommand.GuestRun) + " ", StringComparison.Ordinal))
                return await _Inner.ExecuteAsync(target, command, onLines, ct);
            using var fake = owner._Factory.CreateFakePveClient();
            using var response = await fake.PostAsync($"api2/json/nodes/{target.Node}/fake-ssh", new FormUrlEncodedContent([new("command", command)]), ct);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var data = json.RootElement.GetProperty("data");
            JsonElement? Field(string name) =>
                data.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();
            string[] Lines(string name) => Field(name) is { ValueKind: JsonValueKind.Array } lines ? [.. lines.EnumerateArray().Select(l => l.GetString() ?? "")] : [];
            var (output, errors) = (Lines("output"), Lines("errors"));
            if (output.Length > 0)
                await onLines(output);
            if (errors.Length > 0)
                await onLines(errors);
            return new NodeShellResult(Field("exit")?.GetInt32() ?? 1, target.ExpectedHostKey ?? "", string.Join('\n', errors));
        }
    }

    /// <summary>API logs, all messages, to search them for a secret.</summary>
    private sealed class LogCapture : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _Messages = new();

        public IReadOnlyList<string> Messages => [.. _Messages];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _Messages.Enqueue(formatter(state, exception) + " " + exception);

        public void Dispose()
        {
        }
    }

    private static async Task<(HttpStatusCode Status, byte[] Body)> GetLinkAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AppFileEndpoint.Path);
        request.Headers.Add(AppFileEndpoint.Header, token);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync());
    }

    internal static AppTemplateSaveRequest Template(string key) => new()
    {
        Key = key, Name = "Application " + key, Source = AppSourceKind.Command, SourceCommand = "echo source", InstallCommand = "./install.sh --version {{version}}",
        Parameters = [new AppTemplateParameter { Name = "version", Type = AppParameterType.Version, Default = "1.0.0" }], Where = AppTemplateWhere.Labo
    };

    private List<string> Scripts(int vmId) => [.. _Factory.FakePveState.AppScripts.Where(s => s.VmId == vmId).Select(s => s.Script)];

    private async Task<JobDto> FinishedAsync(string id)
    {
        var jobs = _Factory.Services.GetRequiredService<IJobRunner>();
        for (var i = 0; i < 300; i++)
        {
            if (await jobs.GetAsync(id, CancellationToken.None) is { State: not (JobState.Running or JobState.Pending) } job)
                return job;
            await Task.Delay(100);
        }

        Assert.Fail("job pas fini");
        return null!;
    }

    private async Task<AuditDbContext> AuditDb() =>
        await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();

    private async Task<WilcoDbContext> Db() =>
        await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private HttpClient Client(string subject, string[] roles)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = subject, ["roles"] = roles },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Clients.Add(client);
        return client;
    }
}

/// <summary>
///     Application templates by a key and by MCP: managing a template is refused to any key (even "Write everything" and "Applications");
///     no MCP tool writes a template; under "Production arming by passkey", install_app_template is refused.
/// </summary>
[TestFixture]
public sealed class AppTemplatesMcpIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Mcp_WhenAKeyCreatesATemplateOrInstallsUnderPasskey_ShouldBeRefused()
    {
        var factory = await _Hosts.GetAsync(settings: ApiFactory.NodeShell);
        await factory.InitializeFakePveAsync(seed: 1);
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await client.PostDataAsync<AppTemplateDto>("/api/app-templates", AppTemplatesIntegrationTests.Template("t-mcp") with { Everyone = true, Where = AppTemplateWhere.All });
        using var created = await client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "apps-mcp", Scope = $"{ApiTokenScopes.WriteAll},{ApiTokenScopes.AppsGrant}" }, ApiFactory.Json);
        var token = (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        using var keyClient = factory.CreateClient();
        keyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var byKey = await keyClient.PostAsJsonAsync("/api/app-templates", AppTemplatesIntegrationTests.Template("t-cle"), ApiFactory.Json);
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(client.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, factory.CreateClient(), NullLoggerFactory.Instance, ownsHttpClient: true));
        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToList();
        var listed = string.Concat((await mcp.CallToolAsync("list_app_templates", new Dictionary<string, object?>())).Content.OfType<TextContentBlock>().Select(c => c.Text));
        var vm = (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}")).Guests.First(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu });
        await ProductionPasskeyTestSetup.SetAsync(factory.Services, true);
        CallToolResult underPasskey;
        try
        {
            underPasskey = await mcp.CallToolAsync("install_app_template",
                new Dictionary<string, object?> { ["datacenter"] = dc.Id, ["vmId"] = vm.VmId, ["template"] = "t-mcp" });
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(factory.Services, false);
        }

        Assert.Multiple(() =>
        {
            Assert.That(byKey.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "gérer un modèle : jamais par une clé");
            Assert.That(tools, Does.Contain("list_app_templates").And.Contain("install_app_template"));
            Assert.That(tools.Where(t => t.Contains("app_template", StringComparison.Ordinal)), Is.EquivalentTo(new[] { "list_app_templates", "install_app_template" }));
            Assert.That(listed, Does.Contain("t-mcp").And.Not.Contain("install.sh"), "jamais les lignes");
            Assert.That(underPasskey.IsError, Is.True);
            Assert.That(string.Concat(underPasskey.Content.OfType<TextContentBlock>().Select(c => c.Text)), Does.Contain("passkey"));
        });
    }
}
