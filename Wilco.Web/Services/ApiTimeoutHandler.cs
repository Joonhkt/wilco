namespace Wilco.Services;

/// <summary>
///     Timeout of the calls to the API: 5 minutes, except for a request carrying another one (<see cref="Timeout" />, ISO upload). The HTTP
///     client has no timeout of its own anymore: a single global timeout would cut a long upload. The response body is read under the same
///     timeout (an API that goes silent after its headers does not block the screen), except for a streamed relayed download (<see cref="Streamed" />).
/// </summary>
internal sealed class ApiTimeoutHandler : DelegatingHandler
{
    internal static readonly HttpRequestOptionsKey<TimeSpan> Timeout = new("wilco.timeout");

    /// <summary>Response streamed to the browser: never buffered here, reading it follows the browser's call.</summary>
    internal static readonly HttpRequestOptionsKey<bool> Streamed = new("wilco.streamed");

    private static readonly TimeSpan _Default = TimeSpan.FromMinutes(5);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(request.Options.TryGetValue(Timeout, out var timeout) ? timeout : _Default);
        try
        {
            var response = await base.SendAsync(request, deadline.Token);
            if (request.Options.TryGetValue(Streamed, out var streamed) && streamed)
                return response;
            try
            {
                await response.Content.LoadIntoBufferAsync(deadline.Token);
            }
            catch
            {
                response.Dispose();
                throw;
            }

            return response;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TaskCanceledException(Entities.Localization.Text.T("Délai de l'appel à l'API dépassé."), ex);
        }
    }
}
