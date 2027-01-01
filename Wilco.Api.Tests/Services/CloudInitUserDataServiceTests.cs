using System.Net;
using System.Reflection;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Free user-data of a VM: written by the script verb (base64 input, audit of the fingerprint), "cicustom: user= " set by the
///     configuration (veto), storage without snippets refused without attempting anything, unreadable YAML refused, removal of the Wilco file
///     only, rights.
/// </summary>
[TestFixture]
public sealed class CloudInitUserDataServiceTests
{
    private const string Content = "#cloud-config\npackages:\n  - htop\npassword: S3cr3t\n";
    private static readonly AppUser _User = new("u1", "u1@x", [], null, null);

    private IInventoryService _Inventory = null!;
    private IGuestOperationsService _Guests = null!;
    private FakeShell _Shell = null!;
    private ISettingsService _Settings = null!;
    private IPbsWriterService _Writers = null!;
    private readonly List<ProxmoxClientFactory> _Factories = [];

    [SetUp]
    public void SetUp()
    {
        _Inventory = Substitute.For<IInventoryService>();
        _Guests = Substitute.For<IGuestOperationsService>();
        _Shell = new FakeShell();
        _Writers = Substitute.For<IPbsWriterService>();
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(ModelesSettings.UserDataMaxKb).Returns(16);
        _Settings.GetInteger(HealthSettings.SnapshotReads).Returns(4);
        _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(TestData.Datacenter(), Vm(101, "web1")));
        _Inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Vm(101, "web1")]);
        _Inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(
        [
            new StorageSummary { DatacenterId = "dc1", Storage = "local", Node = "pve1", Content = "iso,backup", Active = true },
            new StorageSummary { DatacenterId = "dc1", Storage = "snip", Node = "pve1", Content = "snippets", Active = true }
        ]);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var factory in _Factories)
            factory.Dispose();
        _Factories.Clear();
    }

    private static GuestSummary Vm(int vmId, string name) =>
        new() { DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Type = GuestType.Qemu, Name = name, Node = "pve1" };

    /// <summary>Every VM has this configuration and no snapshot, except the paths of <paramref name="others" /> (after "nodes/pve1/qemu/"; null: refused).</summary>
    private CloudInitUserDataService Service(string config = "{}", IReadOnlyDictionary<string, string?>? others = null)
    {
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader(path =>
            others is not null && others.TryGetValue(path, out var other) ? other : path.EndsWith("/snapshot", StringComparison.Ordinal) ? "[]" : config));
        var services = new ServiceCollection().AddSingleton(_Inventory).AddSingleton(clients).AddSingleton(_Guests).AddSingleton(_Settings)
            .AddSingleton<ICloudInitUserDataShell>(_Shell).AddSingleton(_Writers).BuildServiceProvider();
        return ActivatorUtilities.CreateInstance<CloudInitUserDataService>(services);
    }

    /// <summary>
    ///     The file is named after the number of the VM: on a storage that another datacenter mounts too, it would be that of another VM, which
    ///     would run it as root. Neither written nor deleted there.
    /// </summary>
    [Test]
    public async Task ApplyAsync_WhenTheSnippetsStorageMayBeSharedWithAnotherDatacenter_ShouldNeitherWriteNorDeleteTheFile()
    {
        _Writers.IsFileStorageSharedAsync(Arg.Any<DatacenterRecord>(), "snip", Arg.Any<CancellationToken>()).Returns(true);
        const string Current = "{\"cicustom\":\"user=snip:snippets/wilco-101-user.yaml\"}";

        var error = (await Assert.ThrowsAsync<ApiException>(() => Service().ApplyAsync("dc1", 101, Request(Content), _User, CancellationToken.None)))!;
        await Service(Current).ApplyAsync("dc1", 101, Request(""), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(error.StatusCode, Is.EqualTo(409));
            Assert.That(error.Message, Does.Contain("snip"));
            Assert.That(_Shell.Calls, Is.Empty);
        });
        await _Guests.Received(1).ConfigureAsync("dc1", 101, Arg.Is<IReadOnlyDictionary<string, string?>>(v => v["delete"] == "cicustom"),
            AuditActions.CloudInit, Arg.Any<string>(), _User, Arg.Any<CancellationToken>());
    }

    private static CloudInitUpdateRequest Request(string? userData, string? storage = "snip") => new() { User = "debian", UserData = userData, UserDataStorage = storage };

    [Test]
    public async Task ApplyAsync_WhenUserDataIsGiven_ShouldWriteItAsBase64AuditTheHashThenSetCicustom()
    {
        await Service("{\"cicustom\":\"vendor=local:snippets/wilco-agent.yaml\"}").ApplyAsync("dc1", 101, Request(Content), _User, CancellationToken.None);

        var call = _Shell.Calls.Single();
        Assert.Multiple(() =>
        {
            Assert.That((call.Node, call.Command, call.Argument, call.Input, call.VmId), Is.EqualTo(("pve1", NodeSshCommand.SnippetUser, "snip:101", CloudInitUserDataRules.Input(Content), 101)));
            Assert.That(call.Details, Does.Contain(CloudInitUserDataRules.Hash(Content)).And.Not.Contain("S3cr3t"), "audit : l'empreinte, jamais le contenu");
        });
        await _Guests.Received(1).ConfigureAsync("dc1", 101,
            Arg.Is<IReadOnlyDictionary<string, string?>>(v => v["cicustom"] == "vendor=local:snippets/wilco-agent.yaml,user=snip:snippets/wilco-101-user.yaml"),
            AuditActions.CloudInit, Arg.Is<string>(d => !d.Contains("S3cr3t")), _User, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenTheStorageTakesNoSnippets_ShouldRefuseWithoutTouchingTheNode()
    {
        var error = (await Assert.ThrowsAsync<ApiException>(() => Service().ApplyAsync("dc1", 101, Request(Content, "local"), _User, CancellationToken.None)))!;

        Assert.Multiple(() =>
        {
            Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(error.Message, Does.Contain("local").And.Contain("Snippets"), "dit comment l'activer");
            Assert.That(_Shell.Calls, Is.Empty);
            Assert.That(_Guests.ReceivedCalls(), Is.Empty);
        });
    }

    [Test]
    public async Task ApplyAsync_WhenNoStorageOfTheNodeTakesSnippets_ShouldSayHowToEnableIt()
    {
        _Inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>())
            .Returns([new StorageSummary { DatacenterId = "dc1", Storage = "local", Node = "pve1", Content = "iso", Active = true }]);

        var error = (await Assert.ThrowsAsync<ApiException>(() => Service().ApplyAsync("dc1", 101, Request(Content, null), _User, CancellationToken.None)))!;

        Assert.Multiple(() =>
        {
            Assert.That(error.Message, Does.Contain("pvesm set"));
            Assert.That(_Shell.Calls, Is.Empty);
        });
    }

    [TestCase("#cloud-config\nruncmd: [a, b\n")]
    [TestCase("#cloud-config\n- a\n- b\n")]
    [TestCase("#cloud-config\n")]
    [TestCase("packages: [htop]\n")]
    public async Task ApplyAsync_WhenTheContentIsNotACloudConfigMapping_ShouldRefuseBeforeTheNode(string content)
    {
        var error = (await Assert.ThrowsAsync<ApiException>(() => Service().ApplyAsync("dc1", 101, Request(content), _User, CancellationToken.None)))!;

        Assert.Multiple(() =>
        {
            Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(_Shell.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task ApplyAsync_WhenLargerThanTheSetting_ShouldRefuse()
    {
        _Settings.GetInteger(ModelesSettings.UserDataMaxKb).Returns(1);

        await Assert.ThrowsAsync<ApiException>(() => Service().ApplyAsync("dc1", 101, Request(Content + "# " + new string('x', 1100) + "\n"), _User, CancellationToken.None));
        Assert.That(_Shell.Calls, Is.Empty);
    }

    [Test]
    public async Task ApplyAsync_WhenTheNodeRefuses_ShouldFailAndNotSetCicustom()
    {
        _Shell.Result = new NodeSshRun(false, "verrouillé", null);

        await Assert.ThrowsAsync<ApiException>(() => Service().ApplyAsync("dc1", 101, Request(Content), _User, CancellationToken.None));
        Assert.That(_Guests.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task ApplyAsync_WhenUserDataIsNull_ShouldDoNothing()
    {
        await Service().ApplyAsync("dc1", 101, Request(null), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Shell.Calls, Is.Empty);
            Assert.That(_Guests.ReceivedCalls(), Is.Empty);
        });
    }

    [Test]
    public async Task ApplyAsync_WhenRemoved_ShouldDropTheWilcoUserPartThenOnlyItsFile()
    {
        await Service("{\"cicustom\":\"user=snip:snippets/wilco-101-user.yaml,vendor=local:snippets/wilco-agent.yaml\"}")
            .ApplyAsync("dc1", 101, Request(""), _User, CancellationToken.None);

        await _Guests.Received(1).ConfigureAsync("dc1", 101, Arg.Is<IReadOnlyDictionary<string, string?>>(v => v["cicustom"] == "vendor=local:snippets/wilco-agent.yaml"),
            AuditActions.CloudInit, Arg.Any<string>(), _User, Arg.Any<CancellationToken>());
        Assert.That(_Shell.Calls.Select(c => (c.Command, c.Argument, c.Input)), Is.EqualTo(new[] { (NodeSshCommand.SnippetUserRemove, "snip:101", (string?)null) }));
    }

    [Test]
    public async Task ApplyAsync_WhenRemovedAndTheUserPartWasSetByHand_ShouldTouchNothing()
    {
        await Service("{\"cicustom\":\"user=snip:snippets/mine.yaml\"}").ApplyAsync("dc1", 101, Request(""), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Shell.Calls, Is.Empty);
            Assert.That(_Guests.ReceivedCalls(), Is.Empty);
        });
    }

    [Test]
    public async Task ApplyAsync_WhenTheStorageChanges_ShouldRemoveTheOldWilcoFileOnly()
    {
        _Inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(
        [
            new StorageSummary { DatacenterId = "dc1", Storage = "snip", Node = "pve1", Content = "snippets", Active = true },
            new StorageSummary { DatacenterId = "dc1", Storage = "cephfs", Node = "pve1", Content = "snippets", Active = true, Shared = true }
        ]);

        await Service("{\"cicustom\":\"user=snip:snippets/wilco-101-user.yaml\"}").ApplyAsync("dc1", 101, Request(Content, "cephfs"), _User, CancellationToken.None);

        Assert.That(_Shell.Calls.Select(c => (c.Command, c.Argument)),
            Is.EqualTo(new[] { (NodeSshCommand.SnippetUser, "cephfs:101"), (NodeSshCommand.SnippetUserRemove, "snip:101") }));
    }

    private const string Cited = "{\"cicustom\":\"user=snip:snippets/wilco-101-user.yaml\"}";
    private const string OneSnapshot = "[{\"name\":\"before\"},{\"name\":\"current\"}]";

    /// <summary>A clone keeps the "cicustom" of its model, a snapshot that of its day: without the file, neither starts any more.</summary>
    [TestCase("102/config", Cited, "clone1 (102)", TestName = "ApplyAsync_WhenAnotherVmRefersToTheFile_ShouldKeepItAndSayIt")]
    [TestCase("102/config?snapshot=before", Cited, "clone1 (102), snapshot before", TestName = "ApplyAsync_WhenASnapshotOfAnotherVmRefersToTheFile_ShouldKeepItAndSayIt")]
    [TestCase("101/config?snapshot=before", Cited, "web1 (101), snapshot before", TestName = "ApplyAsync_WhenItsOwnSnapshotRefersToTheFile_ShouldKeepItAndSayIt")]
    [TestCase("102/config", null, "peut-être", TestName = "ApplyAsync_WhenAnotherVmCannotBeRead_ShouldKeepTheFileAndSayIt")]
    [TestCase("102/config", "{}", null, TestName = "ApplyAsync_WhenNothingElseRefersToTheFile_ShouldRemoveItWithoutAWord")]
    public async Task ApplyAsync_WhenTheFileIsNoLongerThatOfTheVm(string path, string? answer, string? said)
    {
        _Inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Vm(101, "web1"), Vm(102, "clone1")]);
        _Inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(
        [
            new StorageSummary { DatacenterId = "dc1", Storage = "snip", Node = "pve1", Content = "snippets", Active = true },
            new StorageSummary { DatacenterId = "dc1", Storage = "cephfs", Node = "pve1", Content = "snippets", Active = true, Shared = true }
        ]);
        var others = new Dictionary<string, string?>
        {
            ["101/snapshot"] = OneSnapshot, ["102/snapshot"] = OneSnapshot, ["102/config"] = "{}", ["101/config?snapshot=before"] = "{}",
            ["102/config?snapshot=before"] = "{}", [path] = answer
        };

        var removed = await Service(Cited, others).ApplyAsync("dc1", 101, Request(""), _User, CancellationToken.None);
        var moved = await Service(Cited, others).ApplyAsync("dc1", 101, Request(Content, "cephfs"), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(removed, said is null ? Is.Null : Does.Contain(said).And.Contain("snip:snippets/wilco-101-user.yaml"));
            Assert.That(moved, Is.EqualTo(removed));
            Assert.That(_Shell.Calls.Count(c => c.Command == NodeSshCommand.SnippetUserRemove), Is.EqualTo(said is null ? 2 : 0));
        });
    }

    [Test]
    public async Task GetAsync_WhenTheWilcoFileIsCited_ShouldGiveItsStorageAndOnlySnippetStorages()
    {
        var dto = await Service("{\"cicustom\":\"user=snip:snippets/wilco-101-user.yaml\"}").GetAsync("dc1", 101, CancellationToken.None);

        Assert.That((dto.Storage, dto.Foreign, dto.Node, dto.Storages.Count, dto.Storages[0], dto.MaxBytes), Is.EqualTo(("snip", (string?)null, "pve1", 1, "snip", 16 * 1024)));
    }

    // --- Invariant 6: "VM configuration" right ---

    [TestCase(nameof(CloudInitController.GetUserDataAsync))]
    [TestCase(nameof(CloudInitController.SetAsync))]
    public void Controller_WhenUserDataIsReadOrWritten_ShouldNeedConfigureVm(string method)
    {
        var info = typeof(CloudInitController).GetMethod(method)!;

        Assert.Multiple(() =>
        {
            Assert.That(info.GetCustomAttribute<AuthorizeAttribute>()?.Roles, Is.EqualTo(UserRoles.ConfigureVm));
            Assert.That(info.GetCustomAttribute<FunctionAttribute>()?.Function, Is.EqualTo(Capabilities.VmConfig));
        });
    }

    private ProxmoxClient Reader(Func<string, string?> answer)
    {
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new FixedHandler(answer));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        var factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        _Factories.Add(factory);
        return factory.CreateReader(TestData.Datacenter());
    }

    private sealed record ShellCall(string Node, NodeSshCommand Command, string Argument, string? Input, string Details, int VmId);

    private sealed class FakeShell : ICloudInitUserDataShell
    {
        public List<ShellCall> Calls { get; } = [];
        public NodeSshRun Result { get; set; } = new(true, null, null);

        public Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, NodeSshCommand command, AppUser user, string argument, string? input,
            string auditDetails, NodeSshAuditGuest guest, CancellationToken ct)
        {
            Calls.Add(new ShellCall(node, command, argument, input, auditDetails, guest.VmId));
            return Task.FromResult(Result);
        }
    }

    private sealed class FixedHandler(Func<string, string?> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = answer(request.RequestUri!.PathAndQuery.Split("/qemu/")[^1]);
            return Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"data\":{body ?? "null"}}}", Encoding.UTF8), RequestMessage = request
            });
        }
    }
}
