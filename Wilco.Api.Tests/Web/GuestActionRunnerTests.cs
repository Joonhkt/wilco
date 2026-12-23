extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Front-end action runner: where a refusal goes (window or toast), what is followed in My tasks, the "queue it next" question for a busy
///     VM (never from a window: one window per action), and nothing sent without arming.
/// </summary>
[TestFixture]
public sealed class GuestActionRunnerTests
{
    private DialogService _Dialogs = null!;
    private List<ToastMessage> _Toasts = null!;
    private List<ConfirmDialogRequest> _Asked = null!;
    private HubService _Hub = null!;
    private ArmingGate _Gate = null!;
    private GuestActionRunner _Runner = null!;
    private bool _Answer;
    private int _Calls;

    [SetUp]
    public void SetUp()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var toasts = new ToastService();
        _Toasts = [];
        toasts.OnShow += _Toasts.Add;
        _Dialogs = new DialogService();
        _Asked = [];
        _Answer = true;
        _Dialogs.OnConfirmRequested += request =>
        {
            _Asked.Add(request);
            _Dialogs.SetConfirmResult(_Answer);
        };
        _Hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        _Gate = new ArmingGate();
        _Runner = new GuestActionRunner(_Dialogs, toasts, _Hub, new AccessState(api, new ViewAsState()), _Gate);
        _Calls = 0;
    }

    [TearDown]
    public async Task TearDownAsync() => await _Hub.DisposeAsync();

    private Func<Task<ApiResponse<OperationResult>>> Answers(params ApiResponse<OperationResult>[] responses) =>
        () => Task.FromResult(responses[Math.Min(_Calls++, responses.Length - 1)]);

    private static ApiResponse<OperationResult> Done() => ApiResponse<OperationResult>.Ok(new OperationResult());

    private static ApiResponse<OperationResult> Refused() => ApiResponse<OperationResult>.Fail("VALIDATION", "Nom déjà pris");

    private static ApiResponse<OperationResult> Busy() => ApiResponse<OperationResult>.Fail(ApiErrorCodes.GuestBusy, "app-demo1 exécute déjà une sauvegarde.");

    private static ApiResponse<OperationResult> Tracked() => ApiResponse<OperationResult>.Ok(new OperationResult
    {
        Task = new TaskDto { Upid = "UPID:pve-demo1:1", DatacenterId = "labo", DatacenterName = "Labo", Node = "pve-demo1" }
    });

    [Test]
    public async Task RunInFormAsync_WhenTheApiRefuses_ShouldToastWithoutAnyQuestion()
    {
        var result = await _Runner.RunInFormAsync(Answers(Busy()), "Redémarrer");

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Null);
            Assert.That(_Calls, Is.EqualTo(1), "jamais relancé depuis une fenêtre");
            Assert.That(_Asked, Is.Empty, "une seule fenêtre par action");
            Assert.That(_Toasts.Select(t => (t.Type, t.Error?.Code)), Is.EqualTo(new[] { (ToastType.Error, (string?)ApiErrorCodes.GuestBusy) }));
        });
    }

    [Test]
    public async Task RunLaboAsync_WhenTheRefusalIsFinal_ShouldToastWithoutRetry()
    {
        var target = new OperationTarget(new DatacenterRef("labo", "Labo", DatacenterProtection.Test), "environnement « x »", Labo: true);
        var confirm = new ConfirmDialogRequest("Prolonger x ?", "", "Prolonger");

        await _Runner.RunLaboAsync(confirm, target, () => Task.FromResult(ApiResponse<LaboEnvironmentDto>.Fail(ApiErrorCodes.InvalidState, "Durée maximale atteinte")), "Prolonger x");
        await _Runner.RunLaboAsync(confirm, target, () => Task.FromResult(ApiResponse<LaboEnvironmentDto>.Fail(ApiErrorCodes.GuestBusy, "occupée")), "Prolonger x");

        Assert.Multiple(() =>
        {
            Assert.That(_Toasts[0].Retry is null, Is.True, "refus définitif : rejouer donnerait le même refus");
            Assert.That(_Toasts[1].Retry is not null, Is.True, "autre échec : Réessayer reste offert");
        });
    }

    [Test]
    public async Task RunLaboAsync_WhenWithoutWindowAndClickedTwice_ShouldSendOnce()
    {
        var target = new OperationTarget(new DatacenterRef("labo", "Labo", DatacenterProtection.Test), "environnement « x »", Labo: true);
        var gate = new TaskCompletionSource<ApiResponse<LaboEnvironmentDto>>();
        var sent = 0;
        Task<ApiResponse<LaboEnvironmentDto>> Call()
        {
            sent++;
            return gate.Task;
        }

        var first = _Runner.RunLaboAsync(null, target, Call, "Prendre un snapshot");
        var second = await _Runner.RunLaboAsync(null, target, Call, "Prendre un snapshot");
        gate.SetResult(ApiResponse<LaboEnvironmentDto>.Ok(new LaboEnvironmentDto { Id = "e1", Name = "x" }));
        await first;

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Null);
            Assert.That(sent, Is.EqualTo(1), "le double clic ne renvoie pas le geste");
        });
    }

    [Test]
    public async Task RunInFormAsync_WhenTheFormTakesTheError_ShouldKeepItInTheWindow()
    {
        ErrorDetail? shown = null;
        string? busy = null;

        var refused = await _Runner.RunInFormAsync(Answers(Refused()), "Renommer", "Renommé", error => shown = error);
        var refusedPlain = await _Runner.RunInFormAsync(Answers(Refused()), "Renommer", error => shown = error);
        var occupied = await _Runner.RunInFormAsync(Answers(Busy()), "Renommer", message => busy = message);
        var occupiedBoth = await _Runner.RunInFormAsync(Answers(Busy()), "Renommer", message => busy += " (2)", error => shown = null);

        Assert.Multiple(() =>
        {
            Assert.That((refused, refusedPlain, occupied, occupiedBoth), Is.EqualTo(((OperationResult?)null, (OperationResult?)null, (OperationResult?)null, (OperationResult?)null)));
            Assert.That(shown?.Message, Is.EqualTo("Nom déjà pris"));
            Assert.That(busy, Is.EqualTo("app-demo1 exécute déjà une sauvegarde. (2)"));
            Assert.That(_Toasts, Is.Empty, "un toast serait sous la fenêtre");
            Assert.That(_Asked, Is.Empty);
        });
    }

    [Test]
    public async Task RunInFormAsync_WhenBusyIsHandledButTheRefusalIsAnother_ShouldToastOrGiveItToTheForm()
    {
        ErrorDetail? shown = null;
        var busyCalls = 0;

        await _Runner.RunInFormAsync(Answers(Refused()), "Renommer", (string _) => busyCalls++);
        var toasted = _Toasts.Count;
        await _Runner.RunInFormAsync(Answers(Refused()), "Renommer", _ => busyCalls++, error => shown = error);

        Assert.Multiple(() =>
        {
            Assert.That((busyCalls, toasted, _Toasts.Count), Is.EqualTo((0, 1, 1)));
            Assert.That(shown?.Message, Is.EqualTo("Nom déjà pris"));
        });
    }

    [Test]
    public async Task RunInFormAsync_WhenItWorks_ShouldSayDoneOrFollowTheTask()
    {
        var done = await _Runner.RunInFormAsync(Answers(Done()), "Renommer", "Renommé", _ => Assert.Fail("aucun refus"));
        var busyAware = await _Runner.RunInFormAsync(Answers(Done()), "Renommer", (string _) => Assert.Fail("pas occupée"));
        var tracked = await _Runner.RunInFormAsync(Answers(Tracked()), "Redémarrer", _ => Assert.Fail("pas occupée"), _ => Assert.Fail("aucun refus"));

        Assert.Multiple(() =>
        {
            Assert.That((done, busyAware, tracked?.Task?.Upid), Is.EqualTo((new OperationResult(), new OperationResult(), "UPID:pve-demo1:1")));
            Assert.That(_Calls, Is.EqualTo(3), "un seul appel par geste");
            Assert.That(_Toasts.Select(t => (t.Type, t.Message)),
                Is.EqualTo(new[] { (ToastType.Success, "Renommé"), (ToastType.Success, _Toasts[^1].Message) }), "tâche suivie : aucun toast");
            Assert.That(_Hub.Tasks.Select(t => t.Upid), Is.EqualTo(new[] { "UPID:pve-demo1:1" }));
            Assert.That(_Hub.Launches, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RunInFormAsync_WhenArmingIsRefused_ShouldSendNothing()
    {
        _Gate.Add(new WrongCode());

        var result = await _Runner.RunInFormAsync(Answers(Done()), "Renommer", "Renommé", _ => Assert.Fail("rien d'envoyé"));
        var queued = await _Runner.RunQueuedInFormAsync(Answers(Done()), "Renommer");

        Assert.That((result, queued, _Calls, _Toasts.Count), Is.EqualTo(((OperationResult?)null, (OperationResult?)null, 0, 0)));
    }

    [Test]
    public async Task RunAsync_WhenTheGuestIsBusy_ShouldAskThenSendAgainWithTheConsent()
    {
        var consents = new List<bool>();
        var answers = Answers(Busy(), Tracked());
        Task<ApiResponse<OperationResult>> Call()
        {
            consents.Add(QueueConsent.Granted);
            return answers();
        }

        var result = await _Runner.RunAsync(new ConfirmDialogRequest("Redémarrer app-demo1", "", "Redémarrer"), Call, "Redémarrer");

        Assert.Multiple(() =>
        {
            Assert.That(result?.Task?.Upid, Is.EqualTo("UPID:pve-demo1:1"));
            Assert.That(_Asked, Has.Count.EqualTo(2), "la confirmation, puis « à la suite ? »");
            Assert.That(consents, Is.EqualTo(new[] { false, true }));
            Assert.That(QueueConsent.Granted, Is.False, "accord rendu après l'appel");
            Assert.That(_Toasts, Is.Empty);
        });
    }

    [Test]
    public async Task RunAsync_WhenTheConfirmationIsCancelled_ShouldSendNothing()
    {
        _Answer = false;

        var result = await _Runner.RunAsync(new ConfirmDialogRequest("Redémarrer app-demo1", "", "Redémarrer"), Answers(Done()), "Redémarrer");

        Assert.That((result, _Calls, _Toasts.Count), Is.EqualTo(((OperationResult?)null, 0, 0)));
    }

    // "Retry" after a failure goes back through the action's window (target, arming), never a direct replay of a write.

    [Test]
    public async Task RunAsync_WhenTheApiRefuses_ShouldOfferARetryThatReopensTheSameConfirmation()
    {
        var confirm = new ConfirmDialogRequest("Redémarrer app-demo1", "", "Redémarrer");
        await _Runner.RunAsync(confirm, Answers(Refused(), Done()), "Redémarrer");
        var failed = _Toasts.Single();

        await failed.Retry!();

        Assert.Multiple(() =>
        {
            Assert.That(failed.Type, Is.EqualTo(ToastType.Error));
            Assert.That(_Asked, Is.EqualTo(new[] { confirm, confirm }), "la même fenêtre rouverte, armement redemandé");
            Assert.That(_Calls, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task RunAsync_WhenTheRetriedConfirmationIsCancelled_ShouldSendNothing()
    {
        await _Runner.RunAsync(new ConfirmDialogRequest("Redémarrer app-demo1", "", "Redémarrer"), Answers(Refused(), Done()), "Redémarrer");
        _Answer = false;

        await _Toasts.Single().Retry!();

        Assert.That((_Asked.Count, _Calls, _Toasts.Count), Is.EqualTo((2, 1, 1)), "fenêtre refermée : rien d'envoyé");
    }

    [Test]
    public async Task RunAsync_WhenTheRetryFailsAgain_ShouldOfferAnotherRetry()
    {
        await _Runner.RunAsync(new ConfirmDialogRequest("Redémarrer app-demo1", "", "Redémarrer"), Answers(Refused()), "Redémarrer");

        await _Toasts[0].Retry!();

        Assert.That(_Toasts.Select(t => t.Retry is not null), Is.EqualTo(new[] { true, true }));
    }

    [Test]
    public async Task RunInFormAsync_WhenTheApiRefuses_ShouldOfferNoRetry()
    {
        await _Runner.RunInFormAsync(Answers(Refused()), "Renommer");

        Assert.That(_Toasts.Single().Retry is null, Is.True, "la fenêtre est encore ouverte : on réessaie depuis elle");
    }

    [Test]
    public async Task RunNowAsync_WhenTheApiRefuses_ShouldOfferNoRetry()
    {
        await _Runner.RunNowAsync(Answers(Refused()), "Démarrer");

        Assert.That(_Toasts.Single().Retry is null, Is.True, "geste sans fenêtre : jamais de rejeu direct d'une écriture");
    }

    [Test]
    public async Task RunBulkAsync_WhenOnlySomeTargetsFail_ShouldOfferNoRetry()
    {
        var calls = 0;
        var partial = ApiResponse<BulkPowerResult>.Ok(new BulkPowerResult
        {
            Items = [new BulkPowerItemResult { Name = "app-demo1", Success = true }, new BulkPowerItemResult { Name = "app-demo2", Error = ErrorDetail.FromMessage("verrouillée") }]
        });

        await _Runner.RunBulkAsync(new ConfirmDialogRequest("Démarrer 2 VM", "", "Démarrer"), () => { calls++; return Task.FromResult(partial); }, "Démarrer",
            i => i.Name ?? "");

        Assert.That((_Toasts.Single().Retry, calls), Is.EqualTo(((Func<Task>?)null, 1)), "les réussies ne repartent pas");
    }

    [Test]
    public async Task RunBulkAsync_WhenTheWholeActionIsRefused_ShouldRetryThroughTheConfirmation()
    {
        var calls = 0;
        var confirm = new ConfirmDialogRequest("Démarrer 2 VM", "", "Démarrer");
        await _Runner.RunBulkAsync(confirm, () =>
        {
            calls++;
            return Task.FromResult(ApiResponse<BulkPowerResult>.Fail("VALIDATION", "Datacenter verrouillé"));
        }, "Démarrer", i => i.Name ?? "");

        await _Toasts.Single().Retry!();

        Assert.That((_Asked.Count, calls), Is.EqualTo((2, 2)));
    }

    /// <summary>Target whose typed code is refused (wrong, expired).</summary>
    private sealed class WrongCode : IArmableTarget
    {
        public ArmingPhase Phase => ArmingPhase.Code;

        public Task<bool> ArmPendingAsync() => Task.FromResult(false);

        public void CancelArming()
        {
        }

        public Task<bool> InActingFormAsync() => Task.FromResult(true);
    }

    [Test]
    public async Task MiseEnFileGardeDelaiEtArretForce()
    {
        // First window: 45 s timeout and forced stop; the "queue it next" question does not erase them.
        _Dialogs.OnConfirmRequested += request =>
        {
            if (request.Title == "Éteindre")
                _Dialogs.SetConfirmResult(true, "web-01", new ShutdownOptions(45, true));
        };
        var seen = new List<(string, ShutdownOptions?)>();
        var answers = Answers(Busy(), Done());
        Task<ApiResponse<OperationResult>> Call()
        {
            seen.Add((_Dialogs.Typed, _Dialogs.Shutdown));
            return answers();
        }

        await _Runner.RunAsync(new ConfirmDialogRequest("Éteindre", "", "Éteindre", ShutdownChoice: true), Call, "Éteindre web-01");

        Assert.Multiple(() =>
        {
            Assert.That(seen, Has.Count.EqualTo(2));
            Assert.That(seen[1].Item2, Is.EqualTo(new ShutdownOptions(45, true)));
            Assert.That(seen[1].Item1, Is.EqualTo("web-01"));
        });
    }
}
