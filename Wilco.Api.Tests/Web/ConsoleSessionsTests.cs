extern alias WilcoWeb;

using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Console and terminal of a VM, browser side: a console left while the browser is still opening it does not stay open in the page,
///     whichever of the two answers first.
/// </summary>
[TestFixture]
public sealed class ConsoleSessionsTests
{
    private Browser _Js = null!;
    private Script _Module = null!;

    [SetUp]
    public void SetUp()
    {
        _Module = new Script();
        _Js = new Browser { Import = Task.FromResult<IJSObjectReference>(_Module) };
    }

    [TearDown]
    public async Task TearDown() => await _Module.DisposeAsync();

    /// <summary>Browser whose script import answers when the test decides.</summary>
    private sealed class Browser : IJSRuntime
    {
        public required Task<IJSObjectReference> Import { get; set; }

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => (TValue)(object)await Import;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }

    /// <summary>Script of the console: notes its calls; "connect" answers when the test decides.</summary>
    private sealed class Script : IJSObjectReference
    {
        public Task<int> Connect { get; set; } = Task.FromResult(7);
        public List<string> Calls { get; } = [];
        public Dictionary<string, Queue<object>> Answers { get; } = [];
        public int Disposed { get; private set; }

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            ObjectDisposedException.ThrowIf(Disposed > 0, this);
            Calls.Add(identifier == "disconnect" ? $"disconnect {args![0]}" : identifier);
            if (Answers.GetValueOrDefault(identifier)?.TryDequeue(out var answer) == true)
                return answer is Task<object> later ? (TValue)await later : (TValue)answer;
            return identifier == "connect" ? (TValue)(object)await Connect : default!;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync()
        {
            Disposed++;
            return ValueTask.CompletedTask;
        }
    }

    private static Task Dispatch(Action change)
    {
        change();
        return Task.CompletedTask;
    }

    private int Cuts(int handle) => _Module.Calls.Count(c => c == $"disconnect {handle}");

    [Test]
    public async Task VncConnect_WhenTheTabIsLeftBeforeTheBrowserAnswers_ShouldCutTheLateSession()
    {
        var opened = new TaskCompletionSource<int>();
        _Module.Connect = opened.Task;
        var console = new VncConsoleSession(_Js, Dispatch);
        var connecting = console.ConnectAsync(default, "s1", "secret", () => { });

        await console.DisposeAsync();
        opened.SetResult(7);
        await connecting;

        Assert.Multiple(() =>
        {
            Assert.That(Cuts(7), Is.EqualTo(1), "la session arrivée après le départ est coupée");
            Assert.That(_Module.Disposed, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task VncConnect_WhenDisconnectedBeforeTheBrowserAnswers_ShouldCutTheLateSession()
    {
        var opened = new TaskCompletionSource<int>();
        _Module.Connect = opened.Task;
        await using var console = new VncConsoleSession(_Js, Dispatch);
        var connecting = console.ConnectAsync(default, "s1", "secret", () => { });

        await console.DisconnectAsync();
        opened.SetResult(7);
        await connecting;

        Assert.Multiple(() =>
        {
            Assert.That(Cuts(7), Is.EqualTo(1));
            Assert.That(console.State, Is.EqualTo(ConsoleState.Disconnected));
        });
    }

    [Test]
    public async Task VncConnect_WhenLeftWhileTheScriptLoads_ShouldNotOpenAnything()
    {
        var loaded = new TaskCompletionSource<IJSObjectReference>();
        _Js.Import = loaded.Task;
        var console = new VncConsoleSession(_Js, Dispatch);
        var connecting = console.ConnectAsync(default, "s1", "secret", () => { });

        await console.DisposeAsync();
        loaded.SetResult(_Module);
        await connecting;

        Assert.That(_Module.Calls, Does.Not.Contain("connect"));
    }

    [Test]
    public async Task VncConnect_WhenTheBrowserAnswersInTime_ShouldKeepTheSessionUntilTheEnd()
    {
        var console = new VncConsoleSession(_Js, Dispatch);

        await console.ConnectAsync(default, "s1", "secret", () => { });
        Assert.That(Cuts(7), Is.Zero);
        await console.DisposeAsync();

        Assert.That(Cuts(7), Is.EqualTo(1));
    }

    private async Task<(VncConsoleSession Console, ToastService Toasts, List<string> Said)> ConsoleOnAsync(ConsoleKeyboard keyboard)
    {
        var console = new VncConsoleSession(_Js, Dispatch);
        await console.ConnectAsync(default, "s1", "secret", () => { }, keyboard);
        var toasts = new ToastService();
        List<string> said = [];
        toasts.OnShow += toast => said.Add(toast.Message);
        return (console, toasts, said);
    }

    private static readonly MouseEventArgs _Click = new() { Detail = 1 };

    private static VncConsoleSession.ClipboardReading Given(string state, string? text = null) => new(state, text);

    [Test]
    public async Task Paste_WhenTheBrowserAsksThenRefuses_ShouldSayEachStepAndTypeOnce()
    {
        var (console, toasts, said) = await ConsoleOnAsync(new ConsoleKeyboard { Layout = "fr", Windows = false });
        await using var _ = console;
        _Module.Answers["readClipboard"] = new Queue<object>([Given("waiting"), Given("refused")]);
        _Module.Answers["waitPaste"] = new Queue<object>([Given("text", "Abc")]);
        _Module.Answers["typeKeys"] = new Queue<object>([true]);

        await console.TypeClipboardAsync(toasts, _Click);

        Assert.That(said, Is.EqualTo(new[]
        {
            "Cliquez sur « Coller », proposé par le navigateur.", "Le navigateur ne donne pas le texte copié : faites Ctrl+V.", "Collé pour un clavier fr"
        }));
        Assert.That(_Module.Calls.Count(c => c == "typeKeys"), Is.EqualTo(1));
    }

    [Test]
    public async Task Paste_WhenACharacterHasNoKey_ShouldTypeNothingAndNotRepeatTheText()
    {
        var (console, toasts, said) = await ConsoleOnAsync(new ConsoleKeyboard { Layout = "fr", Windows = false });
        await using var _ = console;
        _Module.Answers["readClipboard"] = new Queue<object>([Given("text", "motdepasseÉ")]);

        await console.TypeClipboardAsync(toasts, _Click);

        Assert.That(_Module.Calls, Does.Not.Contain("typeKeys").And.Contain("focus"));
        Assert.That(said, Is.EqualTo(new[] { "Rien n'a été collé : pas de touche sûre sur un clavier fr pour É" }));
    }

    [Test]
    public async Task Paste_WhenTheSessionIsCutOnTheWay_ShouldSayThatAPartMayBeTyped()
    {
        var (console, toasts, said) = await ConsoleOnAsync(new ConsoleKeyboard { Layout = "fr", Windows = false });
        await using var _ = console;
        _Module.Answers["readClipboard"] = new Queue<object>([Given("text", "abc")]);
        _Module.Answers["typeKeys"] = new Queue<object>([false]);

        await console.TypeClipboardAsync(toasts, _Click);

        Assert.That(said, Is.EqualTo(new[] { "Collage interrompu : une partie du texte a pu être tapée." }));
        Assert.That(console.PasteHint, Does.EndWith("pour un clavier fr"));
    }

    [Test]
    public async Task Paste_WhenDoubleClicked_ShouldTypeTheTextOnce()
    {
        var (console, toasts, _) = await ConsoleOnAsync(new ConsoleKeyboard { ByKeysym = true });
        await using var session = console;
        _Module.Answers["readClipboard"] = new Queue<object>([Given("text", "abc"), Given("text", "abc")]);

        await console.TypeClipboardAsync(toasts, _Click);
        await console.TypeClipboardAsync(toasts, new MouseEventArgs { Detail = 2 });

        Assert.That(_Module.Calls.Count(c => c == "typeKeys"), Is.EqualTo(1));
    }

    [TestCase("disconnected")]
    [TestCase("left")]
    public async Task Paste_WhenTheConsoleClosesWhileTheBrowserAsks_ShouldGiveUpInSilence(string how)
    {
        var (console, toasts, said) = await ConsoleOnAsync(new ConsoleKeyboard { ByKeysym = true });
        var asked = new TaskCompletionSource<object>();
        _Module.Answers["readClipboard"] = new Queue<object>([asked.Task]);

        var paste = console.TypeClipboardAsync(toasts, _Click);
        if (how == "left")
            await console.DisposeAsync();
        else
            await console.OnConsoleStatus(how, "");
        asked.SetResult(Given("refused"));
        await paste;

        Assert.That(said, Is.Empty);
        Assert.That(_Module.Calls, Does.Not.Contain("waitPaste").And.Not.Contain("typeKeys"));
    }

    [Test]
    public async Task Paste_WhenClickedAgainWhileTheBrowserAsks_ShouldTypeTheTextOnce()
    {
        var (console, toasts, _) = await ConsoleOnAsync(new ConsoleKeyboard { ByKeysym = true });
        await using var session = console;
        var asked = new TaskCompletionSource<object>();
        _Module.Answers["readClipboard"] = new Queue<object>([asked.Task, Given("text", "abc")]);
        _Module.Answers["typeKeys"] = new Queue<object>([true, true]);

        var first = console.TypeClipboardAsync(toasts, _Click);
        await console.TypeClipboardAsync(toasts, _Click);
        asked.SetResult(Given("text", "abc"));
        await first;

        Assert.That(_Module.Calls.Count(c => c == "typeKeys"), Is.EqualTo(1));
    }

    [Test]
    public async Task TerminalConnect_WhenLeftWhileTheScriptLoads_ShouldNotOpenAnything()
    {
        var loaded = new TaskCompletionSource<IJSObjectReference>();
        _Js.Import = loaded.Task;
        var terminal = new TerminalConsoleSession(_Js, Dispatch);
        var connecting = terminal.ConnectAsync(new ElementReference("e1"), "s1", () => { });

        await terminal.DisposeAsync();
        loaded.SetResult(_Module);
        await connecting;

        Assert.That(_Module.Calls, Does.Not.Contain("open"));
    }

    [Test]
    public void TerminalScript_WhenTheElementHasLeftThePage_ShouldCloseItsSession()
    {
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "docker-terminal.js")).ReplaceLineEndings("\n");
        var open = script[script.IndexOf("export async function open(", StringComparison.Ordinal)..];
        var close = script[script.IndexOf("export function close(", StringComparison.Ordinal)..];
        close = close[..close.IndexOf("\n}\n", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("if (!element.isConnected)"), "les sessions sont retrouvées par leur élément sorti de la page");
            Assert.That(close.IndexOf("closeDetached();", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(close.IndexOf("opening.set(element", StringComparison.Ordinal)),
                "l'élément reçu est null quand il a quitté la page : le balayage passe d'abord");
            Assert.That(close, Does.Contain("if (!element) {"));
            Assert.That(open, Does.Contain("if (opening.get(element) !== turn) {").And.Contain("if (!element.isConnected) {"), "page quittée pendant le chargement : rien n'est ouvert");
        });
    }
}
