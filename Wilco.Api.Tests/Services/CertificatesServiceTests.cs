using Wilco.Connecteur.Proxmox;
using System.Collections.Concurrent;
using System.Net;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Integration;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Certificates page: "Enable ACME" waits for the account and respects its directory; the list skips a downed node without losing the
/// others.</summary>
[TestFixture]
[Category("Integration")] // PostgreSQL database of a test API: outside the fast suite, which runs without a database
public sealed class CertificatesServiceTests
{
    private const string AccountUpid = "UPID:pve1:0001:0002:0003:acmeregister:default:root@pam:";
    private const string OrderUpid = "UPID:pve1:0004:0005:0006:acmenewcert:pve1:root@pam:";
    private static readonly AppUser _User = new("alice", "alice@example.com", [], null, null);

    private readonly List<ProxmoxClientFactory> _Factories = [];
    private ApiFactory _Api = null!;
    private ScriptedHandler _Handler = null!;
    private ITaskTracker _Tracker = null!;
    private CertificatesService _Service = null!;
    private IInventoryService _Inventory = null!;
    private IAuditService _Audit = null!;
    private DatacenterRecord _Record = null!;

    // The page's database (pinned IPMI cards) is really read: the throwaway database of a test API, empty.
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Api = new ApiFactory();
        await _Api.InitializeFakeMetzAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Api.DisposeAsync();

    [SetUp]
    public void SetUp()
    {
        var record = TestData.Datacenter(protection: DatacenterProtection.Test);
        _Handler = new ScriptedHandler();
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(new List<DatacenterRecord> { record });
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => _Handler);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        settings.GetInteger(HealthSettings.CertificateWarningDays).Returns(30);
        settings.GetInteger(HealthSettings.CertificateCriticalDays).Returns(7);
        var factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(), datacenters,
            Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        _Factories.Add(factory);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        (_Inventory, _Record, _Audit) = (inventory, record, Substitute.For<IAuditService>());
        _Tracker = Substitute.For<ITaskTracker>();
        var pbs = Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns((IReadOnlyList<DatacenterRecord>)[]);
        _Service = new CertificatesService(datacenters, pbs, Substitute.For<IGatusClient>(), _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), inventory,
            factory, _Tracker, _Audit, settings, TimeProvider.System, NullLogger<CertificatesService>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var factory in _Factories)
            factory.Dispose();
        _Handler.Dispose();
    }

    private static readonly string _Pinned = string.Join(':', Enumerable.Repeat("AB", 32));

    /// <summary>Valid PEM certificate and key (self-signed), with the SHA-256 fingerprint that Wilco reads at import.</summary>
    private static NodeCertificateImportRequest Pem(out string fingerprint)
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=pve1.example.com", key,
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));
        var pem = new NodeCertificateImportRequest { Certificates = certificate.ExportCertificatePem(), Key = key.ExportPkcs8PrivateKeyPem() };
        fingerprint = global::Entities.Services.CertificateRules.CheckPem(pem.Certificates, pem.Key, DateTimeOffset.UtcNow).Fingerprint!;
        return pem;
    }

    /// <summary>Datacenter pinned on <paramref name="pinned" />, whose pve1 serves this certificate.</summary>
    private void PinTo(string pinned)
    {
        _Inventory.GetDatacenterAsync(_Record.Id, Arg.Any<CancellationToken>()).Returns(_Record with { TlsFingerprint = pinned });
        _Handler.Reply("GET", "nodes/pve1/certificates/info", $$"""[{"filename":"pveproxy-ssl.pem","fingerprint":"{{pinned}}"}]""");
        _Handler.Reply("POST", "nodes/pve1/certificates/custom", "null");
    }

    [Test]
    public async Task ImportNodeAsync_WhenNodeDoesNotPresentTheNewCertificateInTime_ShouldReturnAWarningNotAPlainSuccess()
    {
        PinTo(_Pinned);

        var result = await _Service.ImportNodeAsync(_Record.Id, "pve1", Pem(out _), _User, CancellationToken.None);

        Assert.That(result.Warning, Does.Contain("pve1"), "empreinte gardée : la fenêtre le dit en avertissement");
    }

    [Test]
    public async Task ImportNodeAsync_WhenPostedCertificateIsTheOnePinned_ShouldNotProbeNorAuditARepinFailure()
    {
        var pem = Pem(out var fingerprint);
        PinTo(fingerprint);

        var result = await _Service.ImportNodeAsync(_Record.Id, "pve1", pem, _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Warning, Is.Null, "même certificat : rien à réépingler");
            Assert.That(_Handler.Calls, Does.Not.Contain("GET version"), "aucune sonde");
            _Audit.DidNotReceive().LogAsync(Arg.Any<AppUser>(), AuditActions.Update, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AuditContext>());
        });
    }

    [Test]
    public async Task ImportNodeAsync_WhenReadingTheServedCertificateFails_ShouldStillImportAndAudit()
    {
        PinTo(_Pinned);
        _Handler.Fail("GET", "nodes/pve1/certificates/info");

        var result = await _Service.ImportNodeAsync(_Record.Id, "pve1", Pem(out _), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Handler.Calls, Does.Contain("POST nodes/pve1/certificates/custom"), "l'import est tenté");
            Assert.That(result.Warning, Is.Null, "lecture impossible : pas de réépinglage tenté");
            _Audit.Received(1).LogAsync(_User, AuditActions.NodeCertificate, AuditEntityTypes.Node, "pve1", Arg.Any<AuditContext>());
        });
    }

    private static TaskDto Done(TaskState state, string exit) =>
        new() { Upid = AccountUpid, DatacenterId = "dc1", DatacenterName = "Paris dc1", Node = "pve1", State = state, ExitStatus = exit };

    private static AcmeActivationRequest Request(bool staging = false) =>
        new() { Account = "default", Email = "ops@example.com", Domain = "pve1.example.com", Staging = staging };

    private void ScriptAccounts(params (string Name, string Directory)[] accounts)
    {
        _Handler.Reply("GET", "cluster/acme/account", "[" + string.Join(',', accounts.Select(a => $$"""{"name":"{{a.Name}}"}""")) + "]");
        foreach (var (name, directory) in accounts)
            _Handler.Reply("GET", $"cluster/acme/account/{name}", $$$"""{"directory":"{{{directory}}}","account":{}}""");
        _Handler.Reply("GET", "cluster/acme/tos", "\"https://letsencrypt.org/terms\"");
        _Handler.Reply("POST", "cluster/acme/account", $"\"{AccountUpid}\"");
        _Handler.Reply("PUT", "nodes/pve1/config", "null");
        _Handler.Reply("POST", "nodes/pve1/certificates/acme/certificate", $"\"{OrderUpid}\"");
    }

    [Test]
    public async Task ActivateAcmeAsync_WhenAccountIsCreated_ShouldWaitForItsRegistrationBeforeOrderingTheCertificate()
    {
        ScriptAccounts();
        _Tracker.WaitAsync(AccountUpid, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Assert.That(_Handler.Calls, Does.Not.Contain("POST nodes/pve1/certificates/acme/certificate"), "la commande attend la fin de la tâche du compte");
            return Done(TaskState.Ok, "OK");
        });

        var result = await _Service.ActivateAcmeAsync("dc1", "pve1", Request(), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Upid, Is.EqualTo(OrderUpid));
            Assert.That(_Handler.Calls.IndexOf("POST cluster/acme/account"), Is.LessThan(_Handler.Calls.IndexOf("POST nodes/pve1/certificates/acme/certificate")));
        });
        await _Tracker.Received(1).WaitAsync(AccountUpid, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ActivateAcmeAsync_WhenAccountRegistrationFails_ShouldStopWithItsReasonAndOrderNothing()
    {
        ScriptAccounts();
        _Tracker.WaitAsync(AccountUpid, Arg.Any<CancellationToken>())
            .Returns(Done(TaskState.Error, "Let's Encrypt refuse ce courriel"));

        var error = await Assert.ThrowsAsync<ApiException>(() => _Service.ActivateAcmeAsync("dc1", "pve1", Request(), _User, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("refuse ce courriel"));
            Assert.That(_Handler.Calls, Does.Not.Contain("PUT nodes/pve1/config"));
            Assert.That(_Handler.Calls, Does.Not.Contain("POST nodes/pve1/certificates/acme/certificate"));
        });
    }

    [TestCase("https://acme-v02.api.letsencrypt.org/directory", true)]
    [TestCase("https://acme-staging-v02.api.letsencrypt.org/directory", false)]
    public async Task ActivateAcmeAsync_WhenExistingAccountIsOnAnotherDirectory_ShouldRefuseBeforeWritingAnything(string directory, bool staging)
    {
        ScriptAccounts(("default", directory));

        var error = await Assert.ThrowsAsync<ApiException>(() => _Service.ActivateAcmeAsync("dc1", "pve1", Request(staging), _User, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.StatusCode, Is.EqualTo(400));
            Assert.That(error.Message, Does.Contain("default").And.Contain(directory));
            Assert.That(_Handler.Calls.Where(c => !c.StartsWith("GET ", StringComparison.Ordinal)), Is.Empty);
        });
    }

    [Test]
    public async Task ActivateAcmeAsync_WhenExistingAccountIsOnTheRequestedDirectory_ShouldOrderWithoutCreatingIt()
    {
        ScriptAccounts(("default", "https://acme-staging-v02.api.letsencrypt.org/directory"));

        await _Service.ActivateAcmeAsync("dc1", "pve1", Request(true), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Handler.Calls, Does.Not.Contain("POST cluster/acme/account"));
            Assert.That(_Handler.Calls, Does.Contain("POST nodes/pve1/certificates/acme/certificate"));
        });
    }

    [Test]
    public async Task GetAsync_WhenOneNodeFailsAfterTheList_ShouldKeepTheOthersAndSkipOnlyThatNode()
    {
        _Handler.Reply("GET", "nodes", """[{"node":"pve1","status":"online"},{"node":"pve2","status":"online"},{"node":"pve3","status":"online"}]""");
        foreach (var node in new[] { "pve1", "pve3" })
        {
            _Handler.Reply("GET", $"nodes/{node}/certificates/info", "[]");
            _Handler.Reply("GET", $"nodes/{node}/config", "{}");
        }

        _Handler.Fail("GET", "nodes/pve2/certificates/info");

        var overview = await _Service.GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(overview.Entries.Select(e => e.Name), Is.EqualTo(new[] { "pve1", "pve3" }));
            Assert.That(overview.Skipped, Has.Count.EqualTo(1));
            Assert.That(overview.Skipped[0], Does.Contain("pve2"));
        });
    }

    [TestCase("{}")]
    [TestCase("null")]
    public async Task GetAsync_WhenTheListOfNodesIsNotAList_ShouldSkipTheDatacenterAndSayIt(string nodes)
    {
        _Handler.Reply("GET", "nodes", nodes);

        var overview = await _Service.GetAsync(CancellationToken.None);

        Assert.That(overview.Skipped, Has.Count.EqualTo(1));
        Assert.That(overview.Skipped[0], Does.Contain(_Record.Name));
    }

    /// <summary>Fake node: responses set per "method path", log of calls; a path can answer with an error.</summary>
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, string> _Replies = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _Failures = new(StringComparer.Ordinal);
        private readonly List<string> _Calls = [];

        public List<string> Calls
        {
            get
            {
                lock (_Calls)
                    return [.. _Calls];
            }
        }

        public void Reply(string method, string path, string data) => _Replies[$"{method} {path}"] = data;

        public void Fail(string method, string path) => _Failures[$"{method} {path}"] = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var absolute = request.RequestUri!.AbsolutePath;
            var key = $"{request.Method.Method} {absolute[(absolute.IndexOf("api2/json/", StringComparison.Ordinal) + "api2/json/".Length)..]}";
            lock (_Calls)
                _Calls.Add(key);
            if (_Failures.ContainsKey(key))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { ReasonPhrase = "nœud muet", RequestMessage = request });
            var body = _Replies.TryGetValue(key, out var data) ? $$"""{"data":{{data}}}""" : """{"data":null}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request });
        }
    }
}
