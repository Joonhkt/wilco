using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Wilco.Services;

/// <summary>
///     Terminal of a VM or a container in the browser (xterm.js, <c>js/docker-terminal.js</c>): the other mode of the automatic
///     console. Connection to a session already opened by the API (termproxy), on /console/ws/{session}; same states as
///     <see cref="VncConsoleSession" />. <paramref name="dispatch" /> passes each browser callback to the component.
/// </summary>
public sealed class TerminalConsoleSession(IJSRuntime js, Func<Action, Task> dispatch) : IAsyncDisposable
{
    private const string Relay = "console/ws";

    private IJSObjectReference? _Module;
    private DotNetObjectReference<TerminalConsoleSession>? _Self;
    private ElementReference? _Element;

    // Each opening and each closing takes a number: left during the loading of the script, nothing is opened.
    private readonly RequestSequence _Openings = new();

    public ConsoleState State { get; private set; }

    /// <summary>Closing reason sent by the API (maximum duration, rights removed) or reason for the failure.</summary>
    public string? Reason { get; private set; }

    /// <summary>Intended close (tab left, "Disconnect", other mode): <see cref="Interrupted" /> is not called.</summary>
    public bool Leaving { get; private set; }

    /// <summary>The WebSocket is open (the relay has reached Proxmox), even if no byte has arrived yet: a serial port can be silent.</summary>
    public bool SocketOpen { get; private set; }

    /// <summary>Terminal cut by the API with a reason, apart from an intended close (the component signals it).</summary>
    public Action<string>? Interrupted { get; init; }

    /// <summary>Each browser callback ("connected", "ready", "closed") after the state update.</summary>
    public event Action<string, string>? Observed;

    /// <summary>xterm.js loaded in advance, before opening the Proxmox session (termproxy), which only waits for the connection for a few seconds.</summary>
    public async Task LoadAsync()
    {
        _Module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/docker-terminal.js");
        await _Module.InvokeVoidAsync("preload");
    }

    /// <summary>Before opening a session: reason cleared, intended close forgotten.</summary>
    public void Prepare()
    {
        Leaving = false;
        SocketOpen = false;
        Reason = null;
    }

    /// <summary>The API did not open a session.</summary>
    public void Fail() => State = ConsoleState.Failed;

    /// <summary>The terminal holds without having displayed anything (silent serial port, end of the delay): it is connected.</summary>
    public void Settle() => State = ConsoleState.Connected;

    /// <summary>
    ///     Plugs the screen into the session opened by the API; <paramref name="render" /> is called once the "connecting" state is set;
    ///     <paramref name="prefill" />: ready terminal, command written at the first display, without Enter.
    /// </summary>
    public async Task ConnectAsync(ElementReference element, string sessionId, Action render, string? prefill = null)
    {
        var opening = _Openings.Next();
        await LoadAsync();
        if (!_Openings.IsCurrent(opening))
            return;
        _Self ??= DotNetObjectReference.Create(this);
        _Element = element;
        State = ConsoleState.Connecting;
        render();
        await _Module!.InvokeVoidAsync("open", element, sessionId, true, _Self, Relay, Entities.Services.AiCommandRules.CanType(prefill) ? prefill : null);
    }

    [JSInvokable]
    public Task OnTerminalStatus(string status, string reason) => dispatch(() =>
    {
        if (Leaving)
            return;
        switch (status)
        {
            case "connected":
                SocketOpen = true;
                break;
            case "ready":
                State = ConsoleState.Connected;
                break;
            default:
                // Closed before the first byte: refusal; after: end of the session.
                SocketOpen = false;
                var opened = State == ConsoleState.Connected;
                State = opened ? ConsoleState.Disconnected : ConsoleState.Failed;
                Reason = string.IsNullOrEmpty(reason) ? null : WebSocketRelay.ReasonText(reason);
                if (opened && Reason is not null)
                    Interrupted?.Invoke(Reason);
                break;
        }

        Observed?.Invoke(status, reason);
    });

    /// <summary>"Paste the command": text typed into the open terminal, never followed by Enter; false if it cannot be typed as is.</summary>
    public async Task<bool> TypeAsync(string command)
    {
        if (_Module is null || _Element is not { } element || State != ConsoleState.Connected || !Entities.Services.AiCommandRules.CanType(command))
            return false;
        return await _Module.TryAsync(false, "type", element, command);
    }

    public async Task FullscreenAsync(ElementReference frame)
    {
        if (_Module is null || _Element is not { } element)
            return;
        await _Module.TryVoidAsync("fullscreen", frame);
        await _Module.TryVoidAsync("focus", element);
    }

    /// <summary>"Disconnect": intended close.</summary>
    public async Task DisconnectAsync()
    {
        await AbandonAsync();
        State = ConsoleState.Disconnected;
    }

    /// <summary>Attempt abandoned (automatic console: another mode takes over): terminal closed silently.</summary>
    public async Task AbandonAsync()
    {
        _Openings.Next();
        Leaving = true;
        SocketOpen = false;
        if (_Module is not null && _Element is { } element)
            await _Module.TryVoidAsync("close", element, true);
        State = ConsoleState.Idle;
    }

    public async ValueTask DisposeAsync()
    {
        _Openings.Next();
        Leaving = true;
        try
        {
            if (_Module is not null)
            {
                if (_Element is { } element)
                    await _Module.InvokeVoidAsync("close", element, true);
                await _Module.DisposeAsync();
            }
        }
        catch (Exception ex) when (SafeJs.Ignorable(ex))
        {
            // Window or circuit closed: the browser has already cut the terminal.
        }
        finally
        {
            // .NET reference always given back, even if the browser answered with an error.
            _Self?.Dispose();
        }
    }
}
