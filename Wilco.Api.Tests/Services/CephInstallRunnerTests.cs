using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Terminal session of "pveceph install" (CephInstallRunner.RunSessionAsync), with a WebSocket double and a clock that advances
///     at each read: successful end, authentication refusal, silence, maximum duration, closing without "successfully"; any stop
///     turns the step into a manual action with the command to run.
/// </summary>
[TestFixture]
public sealed class CephInstallRunnerTests
{
    private ISettingsService _Settings = null!;

    [SetUp]
    public void SetUp()
    {
        _Settings = CatalogSettings.With((CephSettings.Repository, CephSettings.RepositoryNoSubscription));
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("RunSessionAsync_WhenTheInstallationLastsTooLong_ShouldStopAtTheMaximumOfTheSettings", RunSessionAsync_WhenTheInstallationLastsTooLong_ShouldStopAtTheMaximumOfTheSettings),
            ("RunSessionAsync_WhenPvecephSaysInstalledSuccessfully_ShouldEndTheStep", RunSessionAsync_WhenPvecephSaysInstalledSuccessfully_ShouldEndTheStep),
            ("RunSessionAsync_WhenTheAuthenticationIsRefused_ShouldAskForAManualInstallation", RunSessionAsync_WhenTheAuthenticationIsRefused_ShouldAskForAManualInstallation),
            ("RunSessionAsync_WhenTheConsoleStaysSilent_ShouldStopAfterTheSilenceOfTheSettings", RunSessionAsync_WhenTheConsoleStaysSilent_ShouldStopAfterTheSilenceOfTheSettings),
            ("RunSessionAsync_WhenTheSessionClosesWithoutSuccess_ShouldAskForAManualInstallation", RunSessionAsync_WhenTheSessionClosesWithoutSuccess_ShouldAskForAManualInstallation));

        async Task RunSessionAsync_WhenTheInstallationLastsTooLong_ShouldStopAtTheMaximumOfTheSettings()
        {
            _Settings.GetInteger(MaintenanceSettings.ConsoleSilenceSeconds).Returns(3600);
            _Settings.GetInteger(CephSettings.InstallMinutes).Returns(1);
            var socket = new ScriptedSocket("OKGet:1 http://download.proxmox.com/debian/ceph-squid trixie/no-subscription amd64 ceph-base\r\n") { KeepOpen = true };

            var manual = (await Assert.ThrowsAsync<JobManualActionRequiredException>(() =>
                Runner(new SteppingTime(TimeSpan.FromSeconds(61))).RunSessionAsync(socket, TestData.Datacenter(), "pve-node-01", Session(), Context().Context,
                    CancellationToken.None)))!;

            Assert.Multiple(() =>
            {
                Assert.That(manual.Action.Instruction, Does.Contain("trop longue").And.Contain("1 min"));
                Assert.That(manual.Action.Context, Does.Contain("ceph-base"), "la sortie qui a précédé l'arrêt est jointe");
            });
        }

        async Task RunSessionAsync_WhenPvecephSaysInstalledSuccessfully_ShouldEndTheStep()
        {
            var socket = new ScriptedSocket("OK", "Setting up ceph-osd (19.2.3-pve1) ...\r\n", "installed ceph squid successfully!\r\n");
            var (context, output, messages) = Context();

            var upid = await Runner(TimeProvider.System).RunSessionAsync(socket, TestData.Datacenter(), "pve-node-01", Session(), context, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(upid, Is.Null);
                Assert.That(output, Has.Member("installed ceph squid successfully!"));
                Assert.That(messages.Last(), Does.Contain("installé").And.Contain("pve-node-01"));
                Assert.That(socket.Sent[0], Is.EqualTo("root@pam:ticket\n"), "authentification « utilisateur:ticket »");
            });
        }

        async Task RunSessionAsync_WhenTheAuthenticationIsRefused_ShouldAskForAManualInstallation()
        {
            var socket = new ScriptedSocket("permission denied - invalid PVE ticket");

            var manual = (await Assert.ThrowsAsync<JobManualActionRequiredException>(() =>
                Runner(TimeProvider.System).RunSessionAsync(socket, TestData.Datacenter(), "pve-node-01", Session(), Context().Context, CancellationToken.None)))!;

            Assert.Multiple(() =>
            {
                Assert.That(manual.Action.Instruction, Does.Contain("refusé").And.Contain("pve-node-01"));
                Assert.That(manual.Action.Command, Is.EqualTo("pveceph install --repository no-subscription"));
                Assert.That(manual.Action.CanSkip, Is.False);
            });
        }

        async Task RunSessionAsync_WhenTheConsoleStaysSilent_ShouldStopAfterTheSilenceOfTheSettings()
        {
            _Settings.GetInteger(MaintenanceSettings.ConsoleSilenceSeconds).Returns(60);
            var socket = new ScriptedSocket("OK") { KeepOpen = true };

            var manual = (await Assert.ThrowsAsync<JobManualActionRequiredException>(() =>
                Runner(new SteppingTime(TimeSpan.FromSeconds(61))).RunSessionAsync(socket, TestData.Datacenter(), "pve-node-01", Session(), Context().Context,
                    CancellationToken.None)))!;

            Assert.That(manual.Action.Instruction, Does.Contain("muet").And.Contain("60 s"));
        }

        async Task RunSessionAsync_WhenTheSessionClosesWithoutSuccess_ShouldAskForAManualInstallation()
        {
            var socket = new ScriptedSocket("OK", "Reading package lists... Done\r\n");

            var manual = (await Assert.ThrowsAsync<JobManualActionRequiredException>(() =>
                Runner(TimeProvider.System).RunSessionAsync(socket, TestData.Datacenter(), "pve-node-01", Session(), Context().Context, CancellationToken.None)))!;

            Assert.That(manual.Action.Instruction, Does.Contain("fermé avant la fin"));
        }
    }

    private CephInstallRunner Runner(TimeProvider time) => new(Substitute.For<IProxmoxClientFactory>(),
        Substitute.For<IAuditService>(), _Settings, time, NullLogger<CephInstallRunner>.Instance);

    private static PveVncProxy Session() => new() { Ticket = "ticket", User = "root@pam", Port = 5900 };

    private static (JobStepContext Context, List<string> Output, List<string> Messages) Context()
    {
        var output = new List<string>();
        var messages = new List<string>();
        var context = new JobStepContext("job1", 0, message =>
        {
            messages.Add(message);
            return Task.CompletedTask;
        }, lines =>
        {
            output.AddRange(lines);
            return Task.CompletedTask;
        });
        return (context, output, messages);
    }

    /// <summary>Clock that advances one step at each read; its timers fire immediately (terminal waits without any real delay).</summary>
    private sealed class SteppingTime(TimeSpan step) : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _Now += step;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
    }

    /// <summary>Terminal scripted in advance: one message per receive, then the close (or silence if <see cref="KeepOpen" />).</summary>
    private sealed class ScriptedSocket : WebSocket
    {
        private readonly Channel<string> _Incoming = Channel.CreateUnbounded<string>();
        private WebSocketState _State = WebSocketState.Open;

        public ScriptedSocket(params string[] messages)
        {
            foreach (var message in messages)
                _Incoming.Writer.TryWrite(message);
        }

        /// <summary>Nothing after the script: the session stays open and silent.</summary>
        public bool KeepOpen { get; init; }

        public List<string> Sent { get; } = [];

        public override WebSocketCloseStatus? CloseStatus => _State == WebSocketState.Open ? null : WebSocketCloseStatus.NormalClosure;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _State;
        public override string? SubProtocol => null;

        public override void Abort() => _State = WebSocketState.Aborted;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _State = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _State = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose() => _State = WebSocketState.Closed;

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (!_Incoming.Reader.TryRead(out var message))
            {
                if (!KeepOpen)
                    return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, null);
                message = await _Incoming.Reader.ReadAsync(cancellationToken);
            }

            var bytes = Encoding.UTF8.GetBytes(message);
            bytes.CopyTo(buffer.Array!, buffer.Offset);
            return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Binary, true);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Sent.Add(Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count));
            return Task.CompletedTask;
        }
    }
}
