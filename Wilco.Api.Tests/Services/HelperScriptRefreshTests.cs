using Microsoft.Extensions.Logging;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Rereading of the Helper-Scripts catalog: an unreadable configured address (outside validated input: old value, old import)
///     gives a single warning line without a stack trace, and the kept catalog remains served (the reread answers "failed").
/// </summary>
[TestFixture]
public sealed class HelperScriptRefreshTests
{
    [Test]
    public async Task Refresh_WhenTheSourceThrowsAnInvalidAddressError_ShouldLogOneWarningWithoutStackAndKeepTheCatalog()
    {
        var logger = new CapturingLogger();
        var catalog = new HelperScriptCatalogService(Substitute.For<Microsoft.EntityFrameworkCore.IDbContextFactory<Wilco.Api.Data.WilcoDbContext>>(), new BrokenSource(),
            Substitute.For<ISettingsService>(), TimeProvider.System, logger);

        var ok = await catalog.RefreshAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.False);
            Assert.That(logger.Entries, Has.Count.EqualTo(1));
            Assert.That(logger.Entries[0].Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(logger.Entries[0].HasException, Is.False, "une ligne, pas de pile");
        });
    }

    private sealed class BrokenSource : IHelperScriptSource
    {
        public Task<string> PageAsync(int page, CancellationToken ct) => throw new InvalidOperationException("An invalid request URI was provided.");
    }

    private sealed class CapturingLogger : ILogger<HelperScriptCatalogService>
    {
        public List<(LogLevel Level, bool HasException)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception is not null));
    }
}
