using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Arming of an MCP key by a 4-digit code asked of the person in the client ("4-digit code" card): fake
///     MCP client that declares elicitation, fake sending of the code (the mail), fake Proxmox. Right code: the tool acts under the approval;
///     wrong codes, expired code, client without elicitation: the request link, nothing armed; the code appears nowhere.
/// </summary>
[TestFixture]
public sealed partial class McpArmingCodeIntegrationTests
{
    private readonly FakeSender _Sender = new();
    private readonly SkewedClock _Clock = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Production = null!;
    private string _Token = null!;
    private readonly HashSet<int> _Used = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            [global::Entities.Settings.SecuritySettings.RateLimitStrict.Key] = "5000",
            [global::Entities.Settings.ApiTokenSettings.McpPerIpPerMinute.Key] = "5000"
        }, extraServices: services =>
        {
            services.AddSingleton<IMcpArmingCodeSender>(_Sender);
            services.AddSingleton(sp => new McpArmingCodes(sp.GetRequiredService<ISettingsService>(), _Clock));
        });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        await ArmingApproval.AddPasskeyAsync(_Factory);
        _Production = await ApiFactory.CreateDatacenterAsync(_Client);
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "claude-code", Scope = ApiTokenScopes.WriteAll });
        _Token = (await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [SetUp]
    public async Task SetUp()
    {
        // Each test starts without a pending request: otherwise the tool would find the request (and its code) of the previous test.
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.TokenArmingRequests.Where(r => r.State == TokenArmingState.Pending)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.State, TokenArmingState.Expired));
        _Sender.Sent.Clear();
        _Sender.Ready = true;
        _Clock.Skew = TimeSpan.Zero;
        // Codes and wrong attempts of the key (in memory): each test starts again without those of the previous test.
        var codes = _Factory.Services.GetRequiredService<McpArmingCodes>();
        foreach (var field in new[] { "_Pending", "_Barred", "_Failures" })
            ((System.Collections.IDictionary)typeof(McpArmingCodes).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(codes)!).Clear();
    }

    [TestCase(null, TestName = "CodeRight_WhenTheClientAsksThePerson_ShouldActOnceUnderTheGrant(MRTR)")]
    [TestCase("2025-11-25", TestName = "CodeRight_WhenTheClientAsksThePerson_ShouldActOnceUnderTheGrant(session)")]
    public async Task CodeRight_WhenTheClientAsksThePerson_ShouldActOnceUnderTheGrant(string? protocol)
    {
        var asked = new List<string>();
        await using var mcp = await ConnectAsync(question =>
        {
            asked.Add(question?.Message ?? "");
            return Accept(_Sender.Last);
        }, protocol);
        var vm = await TakeAsync("stopped");

        var started = await mcp.CallToolAsync("start_guest", Vm(vm.VmId));
        var request = await LastRequestAsync();

        var audit = await AuditAsync();
        var code = _Sender.Sent.First().Code;
        Assert.Multiple(() =>
        {
            Assert.That(Text(started), Does.Contain("lancé"), "bon code : l'outil agit");
            Assert.That(started.IsError, Is.Not.True);
            Assert.That(asked[0], Does.Contain(vm.Name).And.Contain(_Production.Name).And.Contain("claude-code"), "la question dit le geste, la VM, le datacenter");
            Assert.That(ArmingApproval.Shows(asked[0], code), Is.False, "le code ne passe jamais par le client");
            Assert.That(_Sender.Sent.First().What, Does.Contain(vm.Name).And.Contain(_Production.Name));
            Assert.That(request.Gestures, Is.EqualTo("start"));
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Granted));
            Assert.That(audit.Any(a => a.Action == AuditActions.TokenArmingGrant && a.Success && a.OperationNumber == request.OperationNumber
                                       && a.DetailParts!.Contains(nameof(Messages.AuditText_TokenArm_GrantedByCode), StringComparison.Ordinal)), Is.True,
                "accord audité sous le n° de la demande, « par code dans Claude Code »");
            Assert.That(ArmingApproval.Shows(Text(started), code), Is.False);
            Assert.That(audit.Where(a => a.Timestamp > request.CreatedAt.AddSeconds(-5)).Any(a => ArmingApproval.Shows(a.Details + a.DetailParts, code)), Is.False,
                "jamais le code dans l'audit");
            Assert.That(asked, Has.Count.EqualTo(1), "une question, un code");
            Assert.That(request.UsedAt, Is.Not.Null, "accord servi, une seule fois");
        });
    }

    [Test]
    public async Task CodeWrong_WhenTypedThreeTimes_ShouldRefuseAuditAndGrantNothing()
    {
        var questions = 0;
        await using var mcp = await ConnectAsync(_ =>
        {
            questions++;
            return Accept(Wrong(_Sender.Last));
        });
        var vm = await UntouchedAsync();

        var refused = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));
        var request = await LastRequestAsync();
        var again = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));

        var audit = (await AuditAsync()).Where(a => a.OperationNumber == request.OperationNumber && a.Action == AuditActions.TokenArmingGrant).ToList();
        var code = _Sender.Sent.First().Code;
        Assert.Multiple(() =>
        {
            Assert.That(questions, Is.EqualTo(3), "3 essais (réglage par défaut), pas un de plus, même au rappel de l'outil");
            Assert.That(_Sender.Sent, Has.Count.EqualTo(1), "aucun nouveau code pour cette demande");
            Assert.That(refused, Does.StartWith("Trop de codes faux").And.Contain($"demande n° {request.Id}"), "refus, puis le lien qui reste");
            Assert.That(again, Does.StartWith("Rien n'est fait"));
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Pending), "rien d'accordé");
            Assert.That(audit.Count(a => !a.Success), Is.EqualTo(3), "chaque code faux audité");
            Assert.That(audit.Any(a => a.Success), Is.False);
            Assert.That(audit.Any(a => ArmingApproval.Shows(a.Details + a.DetailParts, code)), Is.False, "jamais le code");
        });
    }

    [Test]
    public async Task CodeWrong_WhenTheKeyRanOutOfTries_ShouldAskNoNewCodeEvenForAnotherGesture()
    {
        var questions = 0;
        await using var mcp = await ConnectAsync(_ =>
        {
            questions++;
            return Accept(Wrong(_Sender.Last));
        });
        var vm = await UntouchedAsync();

        await mcp.CallToolAsync("start_guest", Vm(vm.VmId));
        // Another action: another arming request, still for the same key.
        var again = Text(await mcp.CallToolAsync("stop_guest", Vm(vm.VmId)));

        Assert.Multiple(() =>
        {
            Assert.That(questions, Is.EqualTo(3), "3 essais pour la clé, pas 3 de plus pour une autre demande");
            Assert.That(_Sender.Sent, Has.Count.EqualTo(1), "aucun nouveau code pour cette clé");
            Assert.That(again, Does.StartWith("Rien n'est fait"), "le lien de la demande reste");
        });
    }

    [Test]
    public async Task CodeExpired_WhenTypedTooLate_ShouldFallBackToTheLink()
    {
        await using var mcp = await ConnectAsync(_ =>
        {
            _Clock.Skew = TimeSpan.FromMinutes(10);
            return Accept(_Sender.Last);
        });
        var vm = await UntouchedAsync();

        var text = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));
        var request = await LastRequestAsync();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Code échu").And.Contain($"/arming/{_Production.Id}/{request.Id}"), "retour au lien");
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Pending));
        });
    }

    [Test]
    public async Task NoElicitation_WhenTheClientCannotAsk_ShouldKeepTheLinkFlowUnchanged()
    {
        await using var mcp = await ConnectAsync(null);
        var vm = await UntouchedAsync();

        var text = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));
        var request = await LastRequestAsync();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(_Sender.Sent, Is.Empty, "aucun code envoyé");
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Pending));
        });
    }

    /// <summary>A production armed by passkey is approved on its page, signed: no code is sent nor asked, even when the client can ask the person.</summary>
    [TestCase(null, TestName = "StartGuest_WhenTheClientCouldAskACode_ShouldOnlyGiveTheLinkWhenArmedByPasskey(MRTR)")]
    [TestCase("2025-11-25", TestName = "StartGuest_WhenTheClientCouldAskACode_ShouldOnlyGiveTheLinkWhenArmedByPasskey(session)")]
    public async Task StartGuest_WhenTheClientCouldAskACode_ShouldOnlyGiveTheLinkWhenArmedByPasskey(string? protocol)
    {
        var asked = 0;
        await using var mcp = await ConnectAsync(_ =>
        {
            asked++;
            return Accept(_Sender.Last);
        }, protocol);
        var vm = await UntouchedAsync();

        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, true);
        string text;
        try
        {
            text = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }

        var request = await LastRequestAsync();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(asked, Is.Zero, "aucune question");
            Assert.That(_Sender.Sent, Is.Empty, "aucun code envoyé");
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Pending));
        });
    }

    /// <summary>Another VM took the number since the request: no code is taken for it, nor a click.</summary>
    [Test]
    public async Task CodeRight_WhenTheVmBehindTheNumberChanged_ShouldGrantNothing()
    {
        var vm = await UntouchedAsync();
        await using var mcp = await ConnectAsync(_ =>
        {
            using var db = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContext();
            db.TokenArmingRequests.Where(r => r.State == TokenArmingState.Pending).ExecuteUpdate(set => set.SetProperty(r => r.VmNames, "avant"));
            return Accept(_Sender.Last);
        });

        var text = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));
        TokenArmingRequestRow request;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            request = await db.TokenArmingRequests.AsNoTracking().SingleAsync(r => r.VmNames == "avant");
        var click = await ArmingApproval.PostAsync(_Client, $"/api/datacenters/{_Production.Id}/arming-requests/{request.Id}/grant", null);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("lancé"));
            Assert.That(click.Error?.Message, Is.EqualTo(Messages.Error_TokenArming_Changed));
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Pending));
        });
    }

    [Test]
    public async Task NoMail_WhenTheCodeCannotBeSent_ShouldKeepTheLinkFlow()
    {
        _Sender.Ready = false;
        var questions = 0;
        await using var mcp = await ConnectAsync(_ =>
        {
            questions++;
            return Accept("0000");
        });
        var vm = await UntouchedAsync();

        var text = Text(await mcp.CallToolAsync("start_guest", Vm(vm.VmId)));

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Rien n'est fait"));
            Assert.That(questions, Is.Zero, "pas de question sans code parti");
        });
    }

    [Test]
    public async Task ForeignState_WhenTheClientSendsAnotherKeysQuestion_ShouldGrantNothing()
    {
        await using var mcp = await ConnectAsync(_ => Accept(_Sender.Last));
        var vm = await UntouchedAsync();
        // A client that replays an invented state (or that of another key) with a code: nothing is granted, the link remains.
        var forged = await mcp.CallToolAsync(new CallToolRequestParams
        {
            Name = "start_guest",
            Arguments = Vm(vm.VmId).ToDictionary(a => a.Key, a => JsonSerializer.SerializeToElement(a.Value)),
            RequestState = McpArmingCodeRules.State(Guid.NewGuid().ToString("N")),
            InputResponses = new Dictionary<string, InputResponse>
            {
                [McpArmingCodeRules.InputKey] = InputResponse.FromElicitResult(Accept("1234"))
            }
        });
        var request = await LastRequestAsync();

        Assert.Multiple(() =>
        {
            Assert.That(Text(forged), Does.StartWith("Rien n'est fait"));
            Assert.That(request.State, Is.EqualTo(TokenArmingState.Pending));
            Assert.That(_Sender.Sent, Is.Empty, "un état présent ne lance jamais de nouvelle question : pas de boucle");
        });
    }

    private static ElicitResult Accept(string code) =>
        new() { Action = "accept", Content = new Dictionary<string, JsonElement> { [McpArmingCodeRules.CodeField] = JsonSerializer.SerializeToElement(code) } };

    private static string Wrong(string code) => new([.. code.Select(c => (char)('0' + (c - '0' + 1) % 10))]);

    private async Task<McpClient> ConnectAsync(Func<ElicitRequestParams?, ElicitResult>? answer, string? protocol = null)
    {
        var http = _Factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + _Token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        var options = new McpClientOptions { ProtocolVersion = protocol };
        if (answer is not null)
        {
            options.Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability { Form = new FormElicitationCapability() } };
            options.Handlers = new McpClientHandlers { ElicitationHandler = (question, _) => ValueTask.FromResult(answer(question)) };
        }

        return await McpClient.CreateAsync(transport, options);
    }

    private Dictionary<string, object?> Vm(int vmId) => new() { ["datacenter"] = _Production.Id, ["vmId"] = vmId };

    private async Task<GuestSummary> TakeAsync(string status)
    {
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Production.Id}&refresh=true", ApiFactory.Json))!.Data!;
        var vm = dashboard.Guests.Where(g => g.Type == GuestType.Qemu && !g.IsTemplate && g.Lock is null && !g.HaManaged() && g.Status == status)
            .OrderBy(g => g.VmId).First(g => !_Used.Contains(g.VmId));
        _Used.Add(vm.VmId);
        return vm;
    }

    /// <summary>Stopped VM shared by the tests with no action done: nothing is ever started on it.</summary>
    private async Task<GuestSummary> UntouchedAsync() => _Untouched ??= await TakeAsync("stopped");

    private GuestSummary? _Untouched;

    private async Task<TokenArmingRequestRow> LastRequestAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.TokenArmingRequests.AsNoTracking().Where(r => r.DatacenterId == _Production.Id).OrderByDescending(r => r.Id).FirstAsync();
    }

    private async Task<List<AuditEntryRow>> AuditAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id).Take(500).ToListAsync();
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    /// <summary>Fake sending of the code (the mail): keeps what was sent, or refuses like a mail service not configured.</summary>
    private sealed class FakeSender : IMcpArmingCodeSender
    {
        public ConcurrentQueue<(string Code, string What)> Sent { get; } = new();
        public bool Ready { get; set; } = true;
        public string Last => Sent.Last().Code;

        public Task<bool> SendAsync(AppUser owner, string code, string what, int seconds, CancellationToken ct)
        {
            if (!Ready)
                return Task.FromResult(false);
            Sent.Enqueue((code, what));
            return Task.FromResult(true);
        }
    }

    /// <summary>Clock of the code store, moved forward by a test so that a code expires without waiting.</summary>
    private sealed class SkewedClock : TimeProvider
    {
        public TimeSpan Skew { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Skew;
    }
}
