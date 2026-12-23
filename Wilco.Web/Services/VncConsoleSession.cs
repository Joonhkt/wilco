using Entities.Services;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;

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
    ///     before the connection: the screen must be visible for noVNC.
    /// </summary>
    public async Task ConnectAsync(ElementReference screen, string sessionId, string password, Action render)
    {
        await LoadAsync();
        _Self ??= DotNetObjectReference.Create(this);
        State = ConsoleState.Connecting;
        render();
        Handle = await _Module!.InvokeAsync<int>("connect", screen, sessionId, password, _Self, Handle);
    }

    [JSInvokable]
    public Task OnConsoleStatus(string status, string detail) => dispatch(() =>
    {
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

    /// <summary>
    ///     "Type": the clipboard text is sent as keystrokes into the screen, without Enter at the end. False: clipboard empty or
    ///     unreadable (browser refusal, application over HTTP).
    /// </summary>
    public async Task<bool> TypeClipboardAsync()
    {
        if (_Module is null)
            return false;
        var keys = ConsoleTypingRules.Keysyms(await _Module.InvokeAsync<string?>("readClipboard"));
        if (keys.Count == 0)
            return false;
        await _Module.InvokeVoidAsync("typeKeys", Handle, keys);
        return true;
    }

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
        Leaving = true;
        if (_Module is not null)
            await _Module.TryVoidAsync("disconnect", Handle);
        State = ConsoleState.Disconnected;
    }

    /// <summary>Attempt abandoned (automatic console: another mode takes over): session cut silently, the screen is free.</summary>
    public async Task AbandonAsync()
    {
        Leaving = true;
        if (_Module is not null)
            await _Module.TryVoidAsync("disconnect", Handle);
        State = ConsoleState.Idle;
    }

    public async ValueTask DisposeAsync()
    {
        Leaving = true;
        try
        {
            if (_Module is not null)
            {
                await _Module.InvokeVoidAsync("disconnect", Handle);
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
