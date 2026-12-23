namespace Wilco.Api.Auth;

/// <summary>
///     Current HTTP request, and only as long as it lives. A job or background task started during a request inherits its context
///     (ExecutionContext): at the end of the request, the server returns the context (IFeatureCollection disposed) sometimes just before
///     clearing it from the accessor; reading <c>Request</c>, <c>User</c> or <c>Items</c> then throws ObjectDisposedException and stops the job
///     "with an unexpected error". A context already returned is therefore read as "no request" (background process), as just after it is cleared.
/// </summary>
internal sealed class LiveHttpContextAccessor : IHttpContextAccessor
{
    private readonly HttpContextAccessor _Inner = new();

    public HttpContext? HttpContext
    {
        get => IsLive(_Inner.HttpContext) ? _Inner.HttpContext : null;
        set => _Inner.HttpContext = value;
    }

    /// <summary>Does the context still serve a request (its features have not been returned)?</summary>
    internal static bool IsLive(HttpContext? context)
    {
        if (context is null)
            return false;
        try
        {
            _ = context.Features.Revision;
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}

/// <summary>Shared reads of the current request, tolerant of its end.</summary>
internal static class LiveHttpContext
{
    /// <summary>
    ///     Value read on the current request; without a request, or request returned between the accessor check and the read
    ///     (ObjectDisposedException): the default value, as without a request.
    /// </summary>
    internal static T? ReadLive<T>(this IHttpContextAccessor? http, Func<HttpContext, T?> read)
    {
        if (http?.HttpContext is not { } context)
            return default;
        try
        {
            return read(context);
        }
        catch (ObjectDisposedException)
        {
            return default;
        }
    }
}
