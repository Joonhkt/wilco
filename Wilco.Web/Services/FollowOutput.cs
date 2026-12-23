using Microsoft.JSInterop;

namespace Wilco.Services;

/// <summary>
///     Automatic following of live output: the areas with the <c>follow-output</c> class scroll to the bottom after a render, unless the
///     person has scrolled up to read (see <c>wwwroot/js/follow-output.js</c>). To be called from <c>OnAfterRenderAsync</c>.
/// </summary>
public static class FollowOutput
{
    public static async Task StickAsync(IJSRuntime js)
    {
        try
        {
            await js.InvokeVoidAsync("followOutput.stickAll");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Circuit closed or pre-rendering: nothing to scroll.
        }
    }
}
