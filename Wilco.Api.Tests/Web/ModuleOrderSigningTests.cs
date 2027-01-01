extern alias WilcoWeb;

using System.Net;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using ApiAuthorizationMessageHandler = WilcoWeb::Wilco.Services.ApiAuthorizationMessageHandler;
using ConfirmDialogRequest = WilcoWeb::Wilco.Services.ConfirmDialogRequest;
using DialogService = WilcoWeb::Wilco.Services.DialogService;
using IApiTokenProvider = WilcoWeb::Wilco.Services.Auth.IApiTokenProvider;
using IDialogService = WilcoWeb::Wilco.Services.IDialogService;
using ModuleOrderSigner = WilcoWeb::Wilco.Services.ModuleOrderSigner;
using ProxmoxApiClient = WilcoWeb::Wilco.Services.ProxmoxApiClient;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Web;

/// <summary>An order to a module that has to be signed: any page shows it in the same window, then sends its request again, once.</summary>
[TestFixture]
public sealed class ModuleOrderSigningTests
{
    private readonly List<ConfirmDialogRequest> _Shown = [];
    private readonly List<string?> _Proofs = [];
    private readonly DialogService _Dialogs = new();
    private Func<string?, string> _Answer = null!;
    private string _Passkey = "";
    private ServiceProvider _Services = null!;
    private ProxmoxApiClient _Client = null!;

    [SetUp]
    public void SetUp()
    {
        _Shown.Clear();
        _Proofs.Clear();
        _Passkey = """{"ok":true,"response":"signed"}""";
        _Answer = proof => proof is null ? Refusal(ToSign("one step", "another")) : """{"success":true,"data":null}""";
        _Dialogs.OnConfirmRequested += _Shown.Add;
        _Services = new ServiceCollection().AddSingleton<IDialogService>(_Dialogs).AddSingleton<IJSRuntime>(new Browser(this)).AddScoped<ModuleOrderSigner>().BuildServiceProvider();
        var tokens = Substitute.For<IApiTokenProvider>();
        tokens.GetTokenAsync().Returns("token");
        var handler = new ApiAuthorizationMessageHandler(tokens, Substitute.For<IHttpContextAccessor>(), NullLogger<ApiAuthorizationMessageHandler>.Instance)
        {
            InnerHandler = new Api(this)
        };
        _Client = new ProxmoxApiClient(new HttpClient(handler),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build(), new ViewAsState(), _Services);
    }

    [TearDown]
    public void TearDown()
    {
        _Dialogs.OnConfirmRequested -= _Shown.Add;
        _Services.Dispose();
    }

    [Test]
    public async Task Send_WhenItHasToBeSigned_ShouldShowItsStepsThenSendItAgainWithTheProof()
    {
        var sent = _Client.GetPartnerAsync("p");
        Assert.That(_Shown.Select(w => (w.Message, w.Icon)), Is.EqualTo(new[] { ("one step\nanother", "bi-fingerprint") }));
        Assert.That(_Proofs, Has.Count.EqualTo(1), "nothing before the answer");
        _Dialogs.SetConfirmResult(true);

        Assert.That((await sent).Success, Is.True);
        Assert.That(_Proofs, Has.Count.EqualTo(2));
        Assert.That(JsonSerializer.Deserialize<ModuleProofDto>(_Proofs[1]!), Is.EqualTo(new ModuleProofDto { ChallengeId = "challenge-1", Response = "signed" }));

        // The proof was for that request alone.
        _Answer = _ => """{"success":true,"data":null}""";
        await _Client.GetPartnerAsync("p");
        Assert.That(_Proofs[2], Is.Null);
    }

    [TestCase(false, """{"ok":true,"response":"signed"}""")]
    [TestCase(true, """{"ok":false,"error":"NotAllowedError"}""")]
    public async Task Send_WhenThePersonGivesUp_ShouldGiveTheRefusalAndSendNothingMore(bool isConfirmed, string passkey)
    {
        _Passkey = passkey;
        var sent = _Client.GetPartnerAsync("p");
        _Dialogs.SetConfirmResult(isConfirmed);

        Assert.That((await sent).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
        Assert.That((_Shown.Count, _Proofs.Count), Is.EqualTo((1, 1)));
    }

    [Test]
    public async Task Send_WhenItIsStillRefusedOnceSigned_ShouldNotAskAgain()
    {
        _Answer = _ => Refusal(ToSign("one step"));
        var sent = _Client.GetPartnerAsync("p");
        _Dialogs.SetConfirmResult(true);

        Assert.That((await sent).Error?.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired));
        Assert.That((_Shown.Count, _Proofs.Count), Is.EqualTo((1, 2)));
    }

    // Signed by its own page, or with nothing to show.
    [TestCase("module-remove m1")]
    [TestCase("")]
    [TestCase(null)]
    [TestCase("{}")]
    [TestCase("null")]
    [TestCase("7")]
    public async Task Send_WhenThePasskeyIsAskedForAnythingElse_ShouldLeaveItToThePage(string? context)
    {
        _Answer = _ => Refusal(context);

        Assert.That((await _Client.GetPartnerAsync("p")).Error?.Context, Is.EqualTo(context));
        Assert.That((_Shown.Count, _Proofs.Count), Is.EqualTo((0, 1)));
    }

    // A window that replaces another one answers "no" for it.
    [Test]
    public async Task Send_WhenTwoRequestsHaveToBeSigned_ShouldAskOneAfterTheOther()
    {
        var both = new[] { _Client.GetPartnerAsync("p"), _Client.GetPartnerAsync("q") };
        for (var i = 1; i <= 2; i++)
        {
            Assert.That(() => _Shown.Count, Is.EqualTo(i).After(5000, 5));
            _Dialogs.SetConfirmResult(true);
        }

        Assert.That((await Task.WhenAll(both)).Select(a => a.Success), Is.All.True);
        Assert.That(_Proofs, Has.Count.EqualTo(4));
    }

    private static string ToSign(params string[] steps) =>
        JsonSerializer.Serialize(new ModuleToSignDto { Challenge = new PasskeyChallengeDto { ChallengeId = "challenge-1", Options = "{}" }, Steps = steps });

    private static string Refusal(string? context) => JsonSerializer.Serialize(
        ApiResponse<object>.Fail(new ErrorDetail { Code = ApiErrorCodes.PasskeySignatureRequired, Message = "to sign", Context = context }), JsonSerializerOptions.Web);

    /// <summary>Its passkey answers at once.</summary>
    private sealed class Browser(ModuleOrderSigningTests test) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(identifier == "passkeyHelper.get" ? (TValue)(object)test._Passkey : default!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }

    /// <summary>Keeps the proof of each request that arrives.</summary>
    private sealed class Api(ModuleOrderSigningTests test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var proof = request.Headers.TryGetValues(ApiHeaders.ModuleProof, out var values) ? values.Single() : null;
            test._Proofs.Add(proof);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(test._Answer(proof), Encoding.UTF8, "application/json") });
        }
    }
}
