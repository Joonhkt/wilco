using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Logs and Loki: nodes read from Loki when it is configured, per-source fallback to direct reading, VMs and containers always
/// direct.</summary>
[TestFixture]
public sealed class LokiLogStoreTests
{
    private const string Answer = """{"status":"success","data":{"result":[{"stream":{"host":"pve1"},"values":[["1762160400000000000","sshd: Connection refused"]]}]}}""";
    private readonly AppUser _User = new("u1", "a@b.c", [], null, "request-1");
    private readonly LogSourceDto _Node = new() { Id = "n|dc1|pve1", Kind = LogSourceKind.Node, DatacenterId = "dc1", DatacenterName = "Labo", Name = "pve1" };
    private IInventoryService _Inventory = null!;
    private IGuestCommandService _Commands = null!;
    private ILokiClient _Loki = null!;
    private LokiLogStore _Store = null!;

    [SetUp]
    public void SetUp()
    {
        _Inventory = Substitute.For<IInventoryService>();
        _Inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.InvalidState("lecture directe"));
        _Commands = Substitute.For<IGuestCommandService>();
        _Commands.ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
            .Returns(new GuestCommandResultDto { Target = "VM 100 a", ExitCode = 0, Output = "" });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        settings.GetText(Arg.Any<SettingDefinition>()).Returns(c => c.Arg<SettingDefinition>().Default);
        var direct = new DirectLogStore(_Inventory, Substitute.For<IProxmoxClientFactory>(), _Commands, Substitute.For<IDockerService>(), settings, TimeProvider.System,
            NullLogger<DirectLogStore>.Instance);
        _Loki = Substitute.For<ILokiClient>();
        _Loki.IsConfigured.Returns(true);
        _Store = new LokiLogStore(direct, _Loki, _Inventory, settings, TimeProvider.System, NullLogger<LokiLogStore>.Instance);
    }

    [Test]
    public async Task ReadAsync_WhenNodeAndLokiAnswers_ShouldReturnLokiLinesWithoutTouchingTheSource()
    {
        _Loki.QueryRangeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Answer);

        var read = await _Store.ReadAsync(_Node, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None, new LogStoreFilter(["refused"], [LogLineLevel.Error], []));

        Assert.Multiple(() =>
        {
            Assert.That(read.Error, Is.Null);
            Assert.That(read.Entries.Single().Level, Is.EqualTo(LogLineLevel.Error));
            _ = _Inventory.DidNotReceiveWithAnyArgs().GetDatacenterAsync(default!, default);
        });
        await _Loki.Received(1).QueryRangeAsync(Arg.Is<string>(q => q.Contains("%7Bhost%3D%22pve1%22%7D") && q.Contains("direction=backward")), Arg.Any<CancellationToken>());
    }

    /// <summary>The label of Loki only holds the name of the machine: two nodes of the same name would answer one for the other.</summary>
    [Test]
    public async Task ReadAsync_WhenAnotherDatacenterHasANodeOfTheSameName_ShouldReadTheSourceDirectly()
    {
        _Loki.QueryRangeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Answer);
        _Inventory.NodeNameElsewhere("dc1", "pve1").Returns(true);

        var read = await _Store.ReadAsync(_Node, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None);

        Assert.That(read.Error, Is.EqualTo("lecture directe"));
        await _Loki.DidNotReceiveWithAnyArgs().QueryRangeAsync(default!, default);
    }

    [TestCaseSource(nameof(Failures))]
    public async Task ReadAsync_WhenLokiFails_ShouldFallBackToTheSourceAndShowItsError(Exception failure)
    {
        _Loki.QueryRangeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(failure);

        var read = await _Store.ReadAsync(_Node, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None);

        Assert.That(read.Error, Is.EqualTo("lecture directe"));
    }

    [Test]
    public async Task ReadAsync_WhenLokiAnswersGarbage_ShouldFallBackToTheSource()
    {
        _Loki.QueryRangeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("<html>");

        var read = await _Store.ReadAsync(_Node, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None);

        Assert.That(read.Error, Is.EqualTo("lecture directe"));
    }

    [Test]
    public async Task ReadAsync_WhenLokiNotConfigured_ShouldReadAtTheSourceWithoutCallingLoki()
    {
        _Loki.IsConfigured.Returns(false);

        var read = await _Store.ReadAsync(_Node, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None);

        Assert.That(read.Error, Is.EqualTo("lecture directe"));
        await _Loki.DidNotReceiveWithAnyArgs().QueryRangeAsync(default!, default);
    }

    [Test]
    public async Task ReadAsync_WhenVmDatacenterIsReadOnly_ShouldFlagTheErrorForArming()
    {
        var vm = new LogSourceDto { Id = "v|dc1|101", Kind = LogSourceKind.Vm, DatacenterId = "dc1", DatacenterName = "Labo", Name = "b" };
        _Commands.ReadErrorsAsync("dc1", 101, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.Locked("lecture seule", "Labo"));

        var read = await _Store.ReadAsync(vm, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(read.Error, Is.EqualTo("lecture seule"));
            Assert.That(read.ReadOnly, Is.True);
        });
    }

    [Test]
    public async Task ReadAsync_WhenVm_ShouldStayDirectEvenWithLoki()
    {
        var vm = new LogSourceDto { Id = "v|dc1|100", Kind = LogSourceKind.Vm, DatacenterId = "dc1", DatacenterName = "Labo", Name = "a" };

        await _Store.ReadAsync(vm, DateTimeOffset.UtcNow.AddHours(-1), _User, CancellationToken.None);

        await _Commands.Received(1).ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        await _Loki.DidNotReceiveWithAnyArgs().QueryRangeAsync(default!, default);
    }

    [Test]
    public async Task ReadAsync_WhenCallerCancels_ShouldNotFallBack()
    {
        using var cts = new CancellationTokenSource();
        _Loki.QueryRangeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException(cts.Token));
        await cts.CancelAsync();

        await Assert.ThatAsync(() => _Store.ReadAsync(_Node, DateTimeOffset.UtcNow.AddHours(-1), _User, cts.Token), Throws.InstanceOf<OperationCanceledException>());
        await _Inventory.DidNotReceiveWithAnyArgs().GetDatacenterAsync(default!, default);
    }

    private static IEnumerable<TestCaseData> Failures()
    {
        yield return new TestCaseData(new HttpRequestException("Loki a répondu 500")).SetName("ReadAsync_WhenLokiReturnsAnError_ShouldFallBack");
        yield return new TestCaseData(new TimeoutException("Loki n'a pas répondu à temps")).SetName("ReadAsync_WhenLokiIsSlow_ShouldFallBack");
        yield return new TestCaseData(new InvalidOperationException("Réponse trop grosse")).SetName("ReadAsync_WhenLokiAnswerIsTooBig_ShouldFallBack");
    }
}

/// <summary>Loki test from Settings: unreachable address reported in the interface language.</summary>
public sealed class LokiClientTests
{
    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (127.0.0.1:9)");
    }

    [Test]
    public async Task Test_WhenLokiRefusesTheConnection_ShouldSayUnreachableInTheInterfaceLanguage()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(Arg.Any<SettingDefinition>()).Returns(c => c.Arg<SettingDefinition>().Default);
        settings.GetText(LokiSettings.Url).Returns("http://127.0.0.1:9");
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new RefusingHandler()));
        var client = new LokiClient(http, settings, Substitute.For<ILokiCredentialStore>());

        var error = await client.TestAsync(CancellationToken.None);

        Assert.That(error, Is.EqualTo("Loki injoignable (Connection refused (127.0.0.1:9))"));
    }
}
