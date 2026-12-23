extern alias WilcoWeb;

using System.Reflection;
using Microsoft.AspNetCore.Components;
using DialogBusyScope = WilcoWeb::Wilco.Services.DialogBusyScope;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Wait of a window that stays open: the large loading indicator only appears after the delay (nothing below it, no
///     flicker), disappears when the wait ends, and every shared window carries it (DetailDialog, ArmedDialog, ConfirmDialog).
/// </summary>
[TestFixture]
public sealed class DialogBusyScopeTests
{
    [Test]
    public void Set_WhenTheWaitEndsBeforeTheDelay_ShouldNeverShowTheLoader()
    {
        var time = new ManualTime();
        using var scope = new DialogBusyScope(time);
        var changes = 0;
        scope.Changed += () => changes++;
        var owner = new object();

        scope.Set(owner, true);
        Assert.That(scope.Slow, Is.False, "sous le délai : rien");
        scope.Set(owner, false);
        time.FireAll();

        Assert.That((scope.Slow, changes), Is.EqualTo((false, 0)), "attente finie à temps : aucun affichage, aucun rendu demandé");
    }

    [Test]
    public void Set_WhenTheWaitOutlastsTheDelay_ShouldShowTheLoaderThenHideItAtTheEnd()
    {
        var time = new ManualTime();
        using var scope = new DialogBusyScope(time);
        var changes = 0;
        scope.Changed += () => changes++;
        var owner = new object();

        scope.Set(owner, true, "Purge en cours");
        Assert.That(time.Delays, Is.EqualTo(new[] { DialogBusyScope.SlowAfter, DialogBusyScope.TooLongAfter }), "deux minuteurs, des délais nommés (1 s puis 5 s)");
        Assert.That((DialogBusyScope.SlowAfter, DialogBusyScope.TooLongAfter), Is.EqualTo((TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5))));
        time.Fire(0);
        Assert.Multiple(() =>
        {
            Assert.That(scope.Slow, Is.True);
            Assert.That(scope.Message, Is.EqualTo("Purge en cours"));
        });
        scope.Set(owner, false);

        Assert.That((scope.Slow, scope.TooLong, scope.Message, changes), Is.EqualTo((false, false, (string?)null, 2)));
    }

    [Test]
    public void Set_WhenTheWaitOutlastsTheSecondDelay_ShouldFlagTheWaitAsTooLongThenClearItAtTheEnd()
    {
        var time = new ManualTime();
        using var scope = new DialogBusyScope(time);
        var changes = 0;
        scope.Changed += () => changes++;
        var owner = new object();

        scope.Set(owner, true);
        time.Fire(0);
        Assert.That((scope.Slow, scope.TooLong), Is.EqualTo((true, false)), "à 1 s : l'indicateur, pas encore le message");
        time.Fire(1);
        Assert.That((scope.Slow, scope.TooLong, changes), Is.EqualTo((true, true, 2)), "à 5 s : le message « plus longtemps que prévu »");
        scope.Set(owner, false);

        Assert.That((scope.Slow, scope.TooLong, changes), Is.EqualTo((false, false, 3)));
    }

    [Test]
    public void Set_WhenTheWaitEndsBetweenTheTwoDelays_ShouldNeverFlagItAsTooLong()
    {
        var time = new ManualTime();
        using var scope = new DialogBusyScope(time);
        var owner = new object();

        scope.Set(owner, true);
        time.Fire(0);
        scope.Set(owner, false);
        scope.Set(owner, true);
        time.Fire(1);

        Assert.That(scope.TooLong, Is.False, "le minuteur de 5 s d'une attente finie est mort, la nouvelle n'a pas 5 s");
    }

    [Test]
    public void Set_WhenSeveralOwnersWait_ShouldStayShownUntilTheLastOneEnds()
    {
        var time = new ManualTime();
        using var scope = new DialogBusyScope(time);
        object first = new(), second = new();

        scope.Set(first, true);
        scope.Set(second, true);
        Assert.That(time.Delays, Has.Count.EqualTo(2), "les deux délais partent au premier seulement");
        time.FireAll();
        scope.Set(first, false);
        Assert.That(scope.Slow, Is.True, "le second attend encore");
        scope.Set(second, false);

        Assert.That(scope.Slow, Is.False);
    }

    [Test]
    public void Set_WhenAnOldTimerFiresAfterTheWaitRestarted_ShouldNotShowEarly()
    {
        var time = new ManualTime();
        using var scope = new DialogBusyScope(time);
        var owner = new object();

        scope.Set(owner, true);
        scope.Set(owner, false);
        scope.Set(owner, true);
        time.Fire(0);

        Assert.That(scope.Slow, Is.False, "le minuteur de l'attente finie est mort : l'attente en cours n'a pas encore 1 s");
        time.Fire(2);
        Assert.That(scope.Slow, Is.True);
    }

    [Test]
    public void Dispose_WhenTheTimerIsPending_ShouldCancelIt()
    {
        var time = new ManualTime();
        var scope = new DialogBusyScope(time);
        scope.Set(new object(), true);

        scope.Dispose();
        time.FireAll();

        Assert.That(scope.Slow, Is.False);
    }

    [Test]
    public async Task ArmedSubmit_WhenClicked_ShouldMarkItsDialogBusyUntilTheActionEnds()
    {
        using var scope = new DialogBusyScope(new ManualTime());
        var type = Assembly.Load("Wilco.Web").GetTypes().Single(t => t.Name == "ArmedSubmit");
        var button = Activator.CreateInstance(type)!;
        var gate = new TaskCompletionSource();
        type.GetProperty("OnClick")!.SetValue(button, new EventCallback(null, () => gate.Task));
        type.GetProperty("BusyScope")!.SetValue(button, scope);
        var click = type.GetMethod("ClickAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var running = (Task)click.Invoke(button, null)!;
        var busyWhileRunning = scope.Waiting;
        gate.SetResult();
        await running;

        Assert.That((busyWhileRunning, scope.Waiting), Is.EqualTo((true, false)), "occupée pendant l'action, libre après");
    }

    [TestCase("DetailDialog.razor")]
    [TestCase("ArmedDialog.razor")]
    [TestCase("ConfirmDialog.razor")]
    public void SharedDialog_WhenRendered_ShouldCarryTheBusyScopeAndShowTheOverlayInItsBody(string file)
    {
        var markup = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Dialog", file));
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("<DialogBusyOverlay Scope=\"_BusyScope\""), "le grand chargement est dans le corps de la fenêtre");
            Assert.That(markup.Contains("<CascadingValue Value=\"_BusyScope\" IsFixed=\"true\">", StringComparison.Ordinal), Is.EqualTo(file != "ConfirmDialog.razor"),
                "les boutons du pied (ArmedSubmit) déclarent leur attente ; ConfirmDialog déclare la sienne lui-même");
            Assert.That(markup, Does.Contain("_BusyScope.Dispose()"), "minuteur libéré avec la fenêtre");
        });
    }

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Wilco.slnx")))
            root = root.Parent;
        Assert.That(root, Is.Not.Null);
        return root!.FullName;
    }

    /// <summary>Manual clock: timers only fire through <see cref="Fire(int)" />.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _Timers = [];

        public List<TimeSpan> Delays { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            var timer = new ManualTimer(callback, state);
            _Timers.Add(timer);
            return timer;
        }

        public void Fire(int index) => _Timers[index].Fire();

        public void FireAll()
        {
            foreach (var timer in _Timers.ToList())
                timer.Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        private bool _Disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period) => !_Disposed;

        public void Fire()
        {
            if (!_Disposed)
                callback(state);
        }

        public void Dispose() => _Disposed = true;

        public ValueTask DisposeAsync()
        {
            _Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
