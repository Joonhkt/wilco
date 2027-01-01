using Entities.Models;
using Entities.Services;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>State of the VNC console of a VM, browser side.</summary>
public enum ConsoleState
{
    Idle,
    Connecting,
    Connected,
    Disconnected,
    Failed
}

/// <summary>
///     VNC console of a VM in the browser (noVNC, <c>js/vnc-console.js</c>), common to the Console tab of the VM page and to the console
///     window: connection to a session already opened by the API (vncproxy), state callbacks, Ctrl+Alt+Del, full screen, closing.
///     <paramref name="dispatch" /> passes each browser callback to the component (its InvokeAsync, then its render).
/// </summary>
public sealed class VncConsoleSession(IJSRuntime js, Func<Action, Task> dispatch) : IAsyncDisposable
{
    private IJSObjectReference? _Module;
    private DotNetObjectReference<VncConsoleSession>? _Self;

    // Each opening and each closing takes a number: a marker that arrives for an opening left since is that of a session to cut.
    private readonly RequestSequence _Openings = new();
    private int _Connecting;
    private bool _Disposed;

    // "Paste": the latest click counts; nothing else is typed while a text is on its way.
    private readonly RequestSequence _Pastes = new();
    private bool _Typing;
    private ConsoleKeyboard? _Keyboard;

    public ConsoleState State { get; private set; }

    /// <summary>Marker of this console's connection in the script (0: none); each call passes it again.</summary>
    private int Handle { get; set; }

    /// <summary>Closing reason sent by the API (maximum duration, rights removed) or reason for the failure.</summary>
    public string? Reason { get; private set; }

    /// <summary>Intended close (tab left, "Disconnect"): <see cref="Interrupted" /> is not called.</summary>
    public bool Leaving { get; private set; }

    /// <summary>Console cut by the API with a reason, apart from an intended close (the component signals it).</summary>
    public Action<string>? Interrupted { get; init; }

    /// <summary>
    ///     Each browser callback ("connected", "failed", "disconnected"…) after the state update: the automatic console
    ///     reads from it whether the mode held (first frame) or not.
    /// </summary>
    public event Action<string, string>? Observed;

    /// <summary>
    ///     Loads noVNC in advance: to be called before opening the Proxmox session (vncproxy), which only waits for the connection for a few seconds;
    ///     without this, the first console of the page wasted that time loading the scripts ("connection timed out").
    /// </summary>
    public async Task LoadAsync() => _Module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/vnc-console.js");

    /// <summary>Before opening a session: reason cleared, intended close forgotten.</summary>
    public void Prepare()
    {
        Leaving = false;
        Reason = null;
    }

    /// <summary>The API did not open a session.</summary>
    public void Fail() => State = ConsoleState.Failed;

    /// <summary>
    ///     Plugs the screen into the session opened by the API. <paramref name="render" /> is called once the "connecting" state is set,
    ///     before the connection: the screen must be visible for noVNC. <paramref name="keyboard" />: what "Paste" types on.
    /// </summary>
    public async Task ConnectAsync(ElementReference screen, string sessionId, string password, Action render, ConsoleKeyboard? keyboard = null)
    {
        var opening = _Openings.Next();
        await LoadAsync();
        // Left during the loading of the scripts: nothing is opened.
        if (!_Openings.IsCurrent(opening))
            return;
        _Self ??= DotNetObjectReference.Create(this);
        State = ConsoleState.Connecting;
        render();
        var module = _Module!;
        _Connecting++;
        try
        {
            var handle = await module.InvokeAsync<int>("connect", screen, sessionId, password, _Self, Handle);
            if (_Openings.IsCurrent(opening))
                (Handle, _Keyboard) = (handle, keyboard);
            else
                await module.TryVoidAsync("disconnect", handle);
        }
        finally
        {
            _Connecting--;
            if (_Disposed && _Connecting == 0)
                await ReleaseAsync(module);
        }
    }

    private static async Task ReleaseAsync(IJSObjectReference module)
    {
        try
        {
            await module.DisposeAsync();
        }
        catch (Exception ex) when (SafeJs.Ignorable(ex))
        {
            // Circuit closed: the browser has already released it.
        }
    }

    [JSInvokable]
    public Task OnConsoleStatus(string status, string detail) => dispatch(() =>
    {
        // Session over: a paste still waiting for the browser is given up.
        if (status is not ("connected" or "name"))
            _Pastes.Next();
        switch (status)
        {
            case "connected":
                State = ConsoleState.Connected;
                break;
            case "name":
                break;
            case "disconnected":
                State = ConsoleState.Disconnected;
                Reason = string.IsNullOrEmpty(detail) ? null : WebSocketRelay.ReasonText(detail);
                if (Reason is not null && !Leaving)
                    Interrupted?.Invoke(Reason);
                break;
            default:
                State = ConsoleState.Failed;
                Reason = string.IsNullOrEmpty(detail) ? Reason : WebSocketRelay.ReasonText(detail);
                break;
        }

        Observed?.Invoke(status, detail);
    });

    public async Task CtrlAltDelAsync()
    {
        if (_Module is not null)
            await _Module.TryVoidAsync("ctrlAltDel", Handle);
    }

    /// <summary>Sends Ctrl+Alt+F<paramref name="n" /> (1 to 6) to the VM.</summary>
    public async Task CtrlAltFnAsync(int n)
    {
        if (_Module is not null)
            await _Module.TryVoidAsync("ctrlAltFn", Handle, n);
    }

    /// <summary>What "Paste" does, with the keyboard it types for: known before the click.</summary>
    public string PasteHint => _Keyboard?.Layout is { } layout
        ? T("Coller dans la VM le dernier texte copié (sans Entrée), pour un clavier {0}", layout)
        : T("Coller dans la VM le dernier texte copié (sans Entrée)");

    /// <summary>Clipboard given by the script: "text", "waiting" (the browser is still asking), "refused", "empty" or "long".</summary>
    internal sealed record ClipboardReading(string State, string? Text = null)
    {
        /// <summary>The text may be a password: never shown.</summary>
        public override string ToString() => $"{nameof(ClipboardReading)} {{ State = {State} }}";
    }

    /// <summary>
    ///     "Paste": the last copied text is pressed key by key into the screen, without Enter at the end. The browser is still asking: the
    ///     person is told to click its own button; it refuses (or cannot, application over HTTP): Ctrl+V, which needs no permission. All or
    ///     nothing: a character without a key on the keyboard of the VM, and nothing is typed. The messages never repeat the text.
    /// </summary>
    internal async Task TypeClipboardAsync(IToastService toasts, MouseEventArgs click)
    {
        // Second click of a double click: the text would be typed twice.
        if (_Module is null || _Typing || click.Detail > 1)
            return;
        try
        {
            await PasteAsync(_Module, toasts);
        }
        catch (Exception ex) when (SafeJs.Ignorable(ex))
        {
            // Console closed on the way: nothing more to type, nor to say.
        }
    }

    private async Task PasteAsync(IJSObjectReference module, IToastService toasts)
    {
        // Another click, or another session, replaces this wait: a text is typed once, and in the screen it was asked for.
        var (turn, handle, keyboard) = (_Pastes.Next(), Handle, _Keyboard);
        var read = await module.InvokeAsync<ClipboardReading>("readClipboard", 1500);
        if (read.State == "waiting" && _Pastes.IsCurrent(turn))
        {
            toasts.ShowInfo(T("Cliquez sur « Coller », proposé par le navigateur."));
            read = await module.InvokeAsync<ClipboardReading>("readClipboard", 45000);
        }

        if (read.State == "refused" && _Pastes.IsCurrent(turn))
        {
            toasts.ShowWarning(T("Le navigateur ne donne pas le texte copié : faites Ctrl+V."));
            read = await module.InvokeAsync<ClipboardReading>("waitPaste", handle);
        }

        if (!_Pastes.IsCurrent(turn) || handle != Handle)
            return;
        if (read.State is "empty" or "long")
            toasts.ShowWarning(read.State == "empty" ? T("Rien n'a été collé : aucun texte copié.") : T("Rien n'a été collé : texte trop long (4 000 caractères au plus)."));
        else if (read is { State: "text", Text: { } text })
            await TypeAsync(module, ConsoleTypingRules.Plan(text, keyboard), handle, keyboard, toasts);
    }

    private async Task TypeAsync(IJSObjectReference module, ConsoleTypingPlan plan, int handle, ConsoleKeyboard? keyboard, IToastService toasts)
    {
        if (Refusal(plan, keyboard) is { } refusal)
        {
            toasts.ShowWarning(refusal);
            await module.InvokeVoidAsync("focus", handle);
            return;
        }

        if (plan.Keys.Count == 0)
        {
            toasts.ShowWarning(T("Rien n'a été collé : aucun texte copié."));
            await module.InvokeVoidAsync("focus", handle);
            return;
        }

        var done = false;
        _Typing = true;
        try
        {
            // A long text follows the pace of the VM (60 ms at most per key). False: the session was cut on the way.
            done = await module.InvokeAsync<bool>("typeKeys", TimeSpan.FromSeconds(30 + plan.Keys.Count * 0.1), handle, plan.Keys);
            if (done && keyboard?.Layout is { } layout)
                toasts.ShowSuccess(T("Collé pour un clavier {0}", layout));
        }
        finally
        {
            _Typing = false;
            if (!done)
                toasts.ShowWarning(T("Collage interrompu : une partie du texte a pu être tapée."));
        }
    }

    private static string? Refusal(ConsoleTypingPlan plan, ConsoleKeyboard? keyboard) => plan.Refusal switch
    {
        ConsoleTypingRefusal.UnreadLayout => T("Rien n'a été collé : le clavier de la VM n'a pas pu être lu."),
        ConsoleTypingRefusal.UnknownLayout => T("Rien n'a été collé : le clavier {0} n'est pas pris en charge.", keyboard?.Layout),
        ConsoleTypingRefusal.MissingKeys => T("Rien n'a été collé : pas de touche sûre sur un clavier {0} pour {1}", keyboard?.Layout, string.Join(' ', plan.Missing)),
        _ => null
    };

    /// <summary>"Capture": the screen as PNG, downloaded as <paramref name="fileName" />. False: nothing to capture.</summary>
    public async Task<bool> CaptureAsync(string fileName) =>
        _Module is not null && await _Module.InvokeAsync<bool>("capture", Handle, fileName);

    public async Task FullscreenAsync(ElementReference frame)
    {
        _Module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/vnc-console.js");
        await _Module.InvokeVoidAsync("fullscreen", frame);
    }

    /// <summary>"Disconnect": intended close.</summary>
    public async Task DisconnectAsync()
    {
        _Openings.Next();
        _Pastes.Next();
        Leaving = true;
        if (_Module is not null)
            await _Module.TryVoidAsync("disconnect", Handle);
        State = ConsoleState.Disconnected;
    }

    /// <summary>Attempt abandoned (automatic console: another mode takes over): session cut silently, the screen is free.</summary>
    public async Task AbandonAsync()
    {
        _Openings.Next();
        _Pastes.Next();
        Leaving = true;
        if (_Module is not null)
            await _Module.TryVoidAsync("disconnect", Handle);
        State = ConsoleState.Idle;
    }

    public async ValueTask DisposeAsync()
    {
        _Openings.Next();
        _Pastes.Next();
        (_Disposed, Leaving) = (true, true);
        try
        {
            if (_Module is not null)
            {
                await _Module.InvokeVoidAsync("disconnect", Handle);
                // Connection still being opened: it cuts its session first, then releases the script (ConnectAsync).
                if (_Connecting == 0)
                    await _Module.DisposeAsync();
            }
        }
        catch (Exception ex) when (SafeJs.Ignorable(ex))
        {
            // Window or circuit closed: the browser has already cut the console.
        }
        finally
        {
            // .NET reference always given back, even if the browser answered with an error.
            _Self?.Dispose();
        }
    }
}
