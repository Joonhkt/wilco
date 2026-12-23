using Microsoft.JSInterop;

namespace Wilco.Services;

/// <summary>
///     Calls to the browser whose failure must not break the page: closing circuit, server-side rendering
///     without a browser, missing or failing script, page left. Only for "comfort" calls (focus, scrolling, theme, measurement):
///     a call whose result decides what follows (passkey, clipboard) keeps its own errors.
/// </summary>
internal static class SafeJs
{
    /// <summary>Errors of a browser call that a page can ignore.</summary>
    public static bool Ignorable(Exception exception) =>
        exception is JSDisconnectedException or JSException or TaskCanceledException or ObjectDisposedException or InvalidOperationException;

    /// <summary>Call without a result; false if it could not be made.</summary>
    public static async Task<bool> TryVoidAsync(this IJSRuntime js, string identifier, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(js);
        try
        {
            await js.InvokeVoidAsync(identifier, args);
            return true;
        }
        catch (Exception ex) when (Ignorable(ex))
        {
            return false;
        }
    }

    /// <summary>Call with a result; <paramref name="fallback" /> if it could not be made.</summary>
    public static async Task<T> TryAsync<T>(this IJSRuntime js, T fallback, string identifier, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(js);
        try
        {
            return await js.InvokeAsync<T>(identifier, args);
        }
        catch (Exception ex) when (Ignorable(ex))
        {
            return fallback;
        }
    }

    /// <summary>Call without a result of an imported module; false if it could not be made.</summary>
    public static async Task<bool> TryVoidAsync(this IJSObjectReference module, string identifier, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(module);
        try
        {
            await module.InvokeVoidAsync(identifier, args);
            return true;
        }
        catch (Exception ex) when (Ignorable(ex))
        {
            return false;
        }
    }

    /// <summary>Call with a result of an imported module; <paramref name="fallback" /> if it could not be made.</summary>
    public static async Task<T> TryAsync<T>(this IJSObjectReference module, T fallback, string identifier, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(module);
        try
        {
            return await module.InvokeAsync<T>(identifier, args);
        }
        catch (Exception ex) when (Ignorable(ex))
        {
            return fallback;
        }
    }
}
