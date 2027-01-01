using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;
using static Wilco.Api.Tests.Passkeys.PasskeysDistantTests;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Passkeys: what changes between the check and the use, counts and revocations that must survive a clock or a disk.</summary>
[TestFixture]
public sealed class PasskeyDefencesTests
{
    private const string Alice = "oid-alice";
    private Clock _Clock = null!;
    private RegistrePortees _Registry = null!;
    private Store _Stock = null!;
    private ServicePasskeys _Service = null!;
    private string _Folder = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Clock = new Clock();
        _Registry = new RegistrePortees(_Clock);
        _Stock = new Store();
        await _Stock.EcrireAsync(Passkey("pk-alice", Alice, false), CancellationToken.None);
        await _Stock.EcrireAsync(Passkey("pk-admin", "oid-admin", true), CancellationToken.None);
        _Service = new ServicePasskeys("local", _Stock, new VerificateurSimule(), new DefisPasskey(_Clock), _Registry, _Clock, NullLogger.Instance);
        _Folder = Directory.CreateTempSubdirectory("wilco-passkeys-").FullName;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Folder, true);

    [Test]
    public async Task SignerAsync_WhenThePasskeyIsRemovedBeforeTheScopeIsKept_ShouldArmNothing()
    {
        var challenge = (await _Service.DefiArmementAsync(Scope(), TimeSpan.FromHours(1), CancellationToken.None)).Valeur!;
        RemoveOnceVerified();

        var signed = await _Service.SignerAsync(challenge.Id, Answer(challenge, "pk-alice"), Alice, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(signed.Refus, Is.EqualTo(CodesPasskey.SignatureRefusee));
            Assert.That(_Registry.Actives(Alice, "dc-prod"), Is.Empty);
        });
    }

    [Test]
    public async Task RearmerAsync_WhenThePasskeyIsRemovedBeforeTheRunIsKept_ShouldArmNothing()
    {
        var proof = PreuvePortee.De(Preuve(Scope(job: "plan:1")));
        var counter = Substitute.For<ICompteurPortees>();
        counter.PrendreAsync(default!, default, default, default).ReturnsForAnyArgs(async _ =>
        {
            await _Stock.RetirerAsync("pk-alice", CancellationToken.None);
            _Registry.AnnulerDe(Alice);
            return true;
        });
        var service = new ServicePasskeys("local", _Stock, new VerificateurSimule(), new DefisPasskey(_Clock), _Registry, _Clock, NullLogger.Instance, counter);

        var refusal = await service.RearmerAsync(proof, "plan:1", "job-1", _Clock.GetUtcNow().AddHours(1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Is.EqualTo(CodesPasskey.SignatureRefusee));
            Assert.That(_Registry.Actives(Alice, "dc-prod"), Is.Empty);
        });
    }

    [Test]
    public async Task RegisterAsync_WhenTheAdminRoleWasLostSinceTheChallenge_ShouldNotMakeAnAdminPasskey()
    {
        await _Stock.RetirerAsync("pk-admin", CancellationToken.None);
        var service = Core();
        var admin = new AppUser("oid-bob", "bob@example.com", [UserRoles.DevOps], null, null);
        var challenge = await service.RegisterChallengeAsync(admin, new PasskeyNameRequest { Name = "clé" }, CancellationToken.None);

        var passkey = await service.RegisterAsync(admin with { Roles = [] },
            new PasskeyResponseRequest { ChallengeId = challenge.ChallengeId, Response = Answer(new DefiEmis(challenge.ChallengeId, challenge.Options), null) }, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(passkey.Pending, Is.True);
            Assert.That((await _Stock.ListerAsync(CancellationToken.None)).Single(p => p.Oid == "oid-bob").Admin, Is.False);
        });
    }

    [Test]
    public async Task ContresignerAsync_WhenAnotherKeyTookTheIdentifierSinceTheChallenge_ShouldActivateNothing()
    {
        await _Stock.EcrireAsync(Passkey("pk-new", "oid-bob", false) with { Etat = EtatPasskey.EnAttente, ClePublique = [1, 2, 3] }, CancellationToken.None);
        var challenge = (await _Service.DefiContresignatureAsync("oid-admin", "pk-new", CancellationToken.None)).Valeur!;
        await _Stock.EcrireAsync(Passkey("pk-new", "oid-bob", false) with { Etat = EtatPasskey.EnAttente, ClePublique = [9, 9, 9] }, CancellationToken.None);

        var result = await _Service.ContresignerAsync(challenge.Id, Answer(challenge, "pk-admin"), "oid-admin", CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(result.Refus, Is.EqualTo(CodesPasskey.ContresignatureRefusee));
            Assert.That((await _Stock.ListerAsync(CancellationToken.None)).Single(p => p.Id == "pk-new").Etat, Is.EqualTo(EtatPasskey.EnAttente));
        });
    }

    [Test]
    public void PreuvePour_WhenAProofIsUsedUp_ShouldCarryTheOneSignedAgain()
    {
        foreach (var _ in new[] { 1, 2 })
        {
            var proof = PreuvePortee.De(Preuve(Scope(count: 1, connector: "prod1")));
            _Registry.Enregistrer(proof.Portee, proof);
        }

        var first = _Registry.PreuvePour(Order("11131.26A-1"), Reboot(104));
        var again = _Registry.PreuvePour(Order("11131.26A-1"), Reboot(104));
        var second = _Registry.PreuvePour(Order("11131.26A-2"), Reboot(104));

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Null);
            Assert.That(again?.D, Is.EqualTo(first?.D), "same operation, same proof");
            Assert.That(second, Is.Not.Null);
            Assert.That(second?.D, Is.Not.EqualTo(first?.D), "the first one has served its number of operations");
        });
    }

    [Test]
    public async Task PrendreAsync_WhenTheClockWentAheadThenBack_ShouldNotCountAgainFromZero()
    {
        using var counter = new CompteurPorteesFichier(Path.Combine(_Folder, "counts.json"), _Clock);
        var start = _Clock.Now;
        var end = start.AddHours(1);
        var taken = await counter.PrendreAsync("a", 1, end, CancellationToken.None);
        _Clock.Now = start.AddDays(30);
        await counter.PrendreAsync("b", 1, _Clock.Now.AddHours(1), CancellationToken.None);
        _Clock.Now = start.AddMinutes(1);

        Assert.That((taken, await counter.PrendreAsync("a", 1, end, CancellationToken.None)), Is.EqualTo((true, false)));
    }

    [Test]
    public async Task VerifierAsync_WhenTheFileOfTheCountsIsLost_ShouldRefuseTheScopesAlreadySeen()
    {
        var job = Preuve(Scope(count: 1, job: "plan:1", connector: "prod1"));
        var screen = Preuve(Scope(count: 1, connector: "prod1"));
        using (var before = Remote())
        {
            Assert.That(await before.VerifierAsync(Order("11131.26A-1", job, "job-1"), Reboot(104), CancellationToken.None), Is.Null);
            Assert.That(await before.VerifierAsync(Order("11131.26A-1", screen), Reboot(104), CancellationToken.None), Is.Null);
        }

        File.Delete(Path.Combine(_Folder, "portees-comptees.json"));
        using var after = Remote();

        Assert.Multiple(async () =>
        {
            Assert.That((await after.VerifierAsync(Order("11131.26A-2", job, "job-2"), Reboot(104), CancellationToken.None))?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
            Assert.That((await after.VerifierAsync(Order("11131.26A-2", screen), Reboot(104), CancellationToken.None))?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    [TestCase(false, TestName = "Files_WhenTheirDiskIsNotMounted_ShouldFailInsteadOfStartingEmpty")]
    [TestCase(true, TestName = "Files_WhenTheirFolderMayNotBeRead_ShouldFailInsteadOfStartingEmpty")]
    public async Task Files_WhenTheirFolderCannotBeSeen_ShouldFailInsteadOfStartingEmpty(bool closed)
    {
        if (OperatingSystem.IsWindows())
            Assert.Ignore("rights of a folder: Linux only");
        var data = Path.Combine(_Folder, "data");
        if (closed && !OperatingSystem.IsWindows())
            Directory.CreateDirectory(data, UnixFileMode.None);
        else
            Directory.CreateSymbolicLink(data, Path.Combine(_Folder, "absent"));
        using var revocations = new RevocationsPortees(Path.Combine(data, "revoked.json"), _Clock);
        using var passkeys = new StockPasskeysFichier(Path.Combine(data, "passkeys.json"));

        var failures = new List<bool>();
        foreach (var read in new Func<Task>[] { () => revocations.RevoqueeAsync("a", CancellationToken.None), () => passkeys.ListerAsync(CancellationToken.None) })
            try
            {
                await read();
                failures.Add(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(true);
            }

        if (closed && !OperatingSystem.IsWindows())
            File.SetUnixFileMode(data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.That(failures, Is.All.True);
    }

    [Test]
    public async Task RearmJobAsync_WhenTheProofIsRevokedMeanwhile_ShouldArmNothing()
    {
        var proof = PreuvePortee.De(Preuve(Scope(job: "plan:1")));
        var store = Substitute.For<IPasskeyJobScopeStore>();
        // The execution cannot be counted any more: the substitute answers "no row", as the database does for a revoked scope.
        store.GetAsync("plan:7", Arg.Any<CancellationToken>()).Returns((proof, 0));

        var refusal = await Core(store).RearmJobAsync("plan:7", Alice, "job-1", _Clock.Now.AddHours(1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Is.EqualTo(CodesPasskey.PorteeRevoquee));
            Assert.That(_Registry.Actives(Alice, "dc-prod"), Is.Empty);
        });
    }

    [Test]
    public async Task RevokeAsync_WhenTheDatabaseFailsOnceAndARunStartsMeanwhile_ShouldTryAgainAndCutTheRun()
    {
        var proof = PreuvePortee.De(Preuve(Scope(job: "plan:1")));
        var store = Substitute.For<IPasskeyJobScopeStore>();
        var calls = 0;
        store.RevokeAsync(Alice, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++calls == 1)
                throw new InvalidOperationException("database down");
            _Registry.EnregistrerPourJob(proof.Portee, "job-1", _Clock.Now.AddHours(1), proof);
            return Task.FromResult<IReadOnlyList<PreuvePortee>>([proof]);
        });
        var revoked = new List<PorteePasskey>();
        _Registry.Revoquees += revoked.AddRange;
        var service = new PasskeyJobRevocations(store, _Registry, NullLogger<PasskeyJobRevocations>.Instance);

        await service.RevokeAsync(Alice, "dc-prod", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(2));
            Assert.That(revoked, Is.EqualTo(new[] { proof.Portee }));
            Assert.That(_Registry.Actives(Alice, "dc-prod"), Is.Empty, "run started between the cancellation and its writing");
        });
    }

    [Test]
    public async Task RemoteRevocations_WhenKeptWithALaterEndOrJustEnded_ShouldStayToBeSent()
    {
        var store = new PasskeyRemoteRevocationMemory(_Clock);
        var now = _Clock.Now;
        await store.KeepAsync("prod1", [new PorteeRevoquee("a", now.AddMinutes(1)), new PorteeRevoquee("b", now.AddMinutes(1))], CancellationToken.None);
        await store.KeepAsync("prod1", [new PorteeRevoquee("a", now.AddHours(5))], CancellationToken.None);
        _Clock.Now = now.AddHours(1);
        var pending = await store.PendingAsync("prod1", CancellationToken.None);
        _Clock.Now = now.AddDays(30);

        Assert.Multiple(async () =>
        {
            Assert.That(pending.Select(p => (p.Id, p.Fin)), Is.EquivalentTo(new[] { ("a", now.AddHours(5)), ("b", now.AddMinutes(1)) }));
            Assert.That(await store.PendingAsync("prod1", CancellationToken.None), Is.Empty);
        });
    }

    // --- Tools ---

    private void RemoveOnceVerified() => _Stock.Written = () =>
    {
        _Stock.Written = null;
        _Stock.RetirerAsync("pk-alice", CancellationToken.None).GetAwaiter().GetResult();
        _Registry.AnnulerDe(Alice);
    };

    private PorteePasskey Scope(int count = 3, string? job = null, string connector = "local") =>
        new(connector, "dc-prod", Alice, ["1113"], [], count, _Clock.Now.AddMinutes(30), job);

    private static string Answer(DefiEmis challenge, string? passkey)
    {
        var answer = new JsonObject { ["simule"] = true, ["challenge"] = JsonNode.Parse(challenge.Options)!["challenge"]!.GetValue<string>() };
        if (passkey is not null)
            answer["id"] = passkey;
        return answer.ToJsonString();
    }

    private static ISettingsService Settings()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        return settings;
    }

    private PasskeyService Core(IPasskeyJobScopeStore? store = null)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("dc-prod"));
        var settings = Settings();
        return new PasskeyService(_Service, _Registry, datacenters, Substitute.For<IPbsServerRepository>(), new ArmingService(_Clock, settings, _Registry),
            Substitute.For<IAuditService>(), Substitute.For<IHubNotifier>(), settings, _Clock, store);
    }

    private ArmementDistant Remote()
    {
        var settings = Substitute.For<IConnecteurSettings>();
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        settings.GetInteger(ZoneSettings.PasskeyOfflineMinutes).Returns(60);
        return new ArmementDistant("prod1", ["dc-prod"], _Stock, new VerificateurSimule(), settings,
            new CompteurPorteesFichier(Path.Combine(_Folder, "portees-comptees.json"), _Clock), _Clock, NullLogger.Instance,
            new RevocationsPortees(Path.Combine(_Folder, "portees-revoquees.json"), _Clock));
    }

    private Ordre Order(string number, PreuvePasskey? proof = null, string? run = null) =>
        new(VersionsContrat.Courante, NumeroOrdre.Nouveau(), _Clock.Now, _Clock.Now.AddSeconds(30), "prod1", "dc-prod",
            new Emetteur(Alice, null, run is null ? NatureEmetteur.Personne : NatureEmetteur.Auto, run, number), null, new Geste(GestesVeto.Armement, []), proof);

    private static ProxmoxWrite Reboot(int vmid) => new(HttpMethod.Post, $"/nodes/pve1/qemu/{vmid}/status/reboot", null);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>In-memory store that calls <see cref="Written" /> after the update of a verified passkey.</summary>
    private sealed class Store : IStockPasskeys
    {
        private readonly StockPasskeysMemoire _Inner = new();

        public Action? Written { get; set; }

        public Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct) => _Inner.ListerAsync(ct);
        public Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct) => _Inner.EcrireAsync(passkey, ct);
        public Task RetirerAsync(string id, CancellationToken ct) => _Inner.RetirerAsync(id, ct);

        public async Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct)
        {
            var written = await _Inner.ChangerAsync(choix, ct);
            Written?.Invoke();
            return written;
        }

        public Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct) => _Inner.RetirerSiAsync(id, refus, ct);
    }
}
