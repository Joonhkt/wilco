using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Wilco.Api.Diagnostics;
using Wilco.Api.Exceptions;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class RequestTimingStatusTests
{
    [Test]
    public async Task InvokeAsync_WhenTheRequestEndsInAnApiException_ShouldLogTheStatusTheHandlerWillAnswer()
    {
        var logger = new Lines();
        var middleware = new RequestTimingMiddleware(_ => throw new ApiException("PROXMOX_UNREACHABLE", "down", StatusCodes.Status503ServiceUnavailable),
            new RequestTimings(), CatalogSettings.With((PerformanceSettings.RequestTimingLog, "true")), logger);

        await Task.Run(() => Assert.ThrowsAsync<ApiException>(() => middleware.InvokeAsync(new DefaultHttpContext { Request = { Method = "POST" } })));

        Assert.That(logger.Items.Single(), Does.Contain("503").And.Not.Contain(" 200 "));
    }

    private sealed class Lines : ILogger<RequestTimingMiddleware>
    {
        public List<string> Items { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Items.Add(formatter(state, exception));
    }
}
