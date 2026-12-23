using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Wilco.E2E.Tests.Support;

/// <summary>
/// Base of the end-to-end tests: a headless Chromium against the local stack (variable <c>WILCO_E2E_URL</c>,
/// http://localhost:5222 by default). Stack absent: the tests are skipped, never failed.
/// Selectors: <c>GetByRole</c>, <c>GetByLabel</c>, <c>GetByTestId</c> first, never CSS classes.
/// </summary>
[Category("E2E")]
[Category("Slow")]
public abstract class E2EPageTest
{
    private static readonly TimeSpan StackTimeout = TimeSpan.FromSeconds(5);

    private IPlaywright? _Playwright;
    private IBrowser? _Browser;
    private IBrowserContext? _Context;
    private readonly List<string> _ConsoleErrors = [];

    protected string BaseUrl { get; private set; } = "";

    protected IPage Page { get; private set; } = null!;

    /// <summary>Console messages of type "error" (favicon excluded) received since the page was opened.</summary>
    protected IReadOnlyList<string> ConsoleErrors => _ConsoleErrors;

    [OneTimeSetUp]
    public async Task StartBrowserAsync()
    {
        BaseUrl = (Environment.GetEnvironmentVariable("WILCO_E2E_URL") ?? "http://localhost:5222").TrimEnd('/');
        using (var http = new HttpClient { Timeout = StackTimeout })
        {
            try
            {
                using var response = await http.GetAsync(BaseUrl);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Assert.Ignore($"pile locale absente : {BaseUrl} ne répond pas ({ex.GetType().Name}).");
            }
        }

        _Playwright = await Playwright.CreateAsync();
        _Browser = await _Playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        _Context = await _Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1400, Height = 900 },
            Locale = "fr-FR",
            BaseURL = BaseUrl,
        });
    }

    [OneTimeTearDown]
    public async Task StopBrowserAsync()
    {
        if (_Context is not null) await _Context.CloseAsync();
        if (_Browser is not null) await _Browser.CloseAsync();
        _Playwright?.Dispose();
    }

    [SetUp]
    public async Task OpenPageAsync()
    {
        _ConsoleErrors.Clear();
        Page = await _Context!.NewPageAsync();
        Page.Console += (_, message) =>
        {
            if (message.Type == "error" && !IsIgnored(message))
            {
                _ConsoleErrors.Add(message.Text);
            }
        };
    }

    // Ignored: the favicon. The SignalR WebSocket connects (the local stack puts its origin in Security:WebSocketOrigins):
    // a WebSocket error counts.
    private static bool IsIgnored(IConsoleMessage message) =>
        message.Text.Contains("favicon", StringComparison.OrdinalIgnoreCase)
        || message.Location.Contains("favicon", StringComparison.OrdinalIgnoreCase);

    [TearDown]
    public async Task CloseAndCaptureAsync()
    {
        if (Page is null) return;
        if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed)
        {
            var folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "e2e-captures");
            Directory.CreateDirectory(folder);
            var name = Regex.Replace(TestContext.CurrentContext.Test.Name, @"[^\w.-]+", "_");
            var file = Path.Combine(folder, name + ".png");
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = file, FullPage = true });
            TestContext.AddTestAttachment(file);
        }

        await Page.CloseAsync();
    }

    /// <summary>
    ///     Clicks until <paramref name="expected" /> is seen: the page arrives prerendered, and a click before Blazor has taken over
    ///     has no effect.
    /// </summary>
    protected static async Task ClickUntilVisibleAsync(ILocator target, ILocator expected)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await target.ClickAsync();
            try
            {
                await expected.WaitForAsync(new() { Timeout = 2000 });
                return;
            }
            catch (TimeoutException)
            {
            }
        }

        await Assertions.Expect(expected).ToBeVisibleAsync();
    }

    /// <summary>Opens a page and waits for Blazor to be interactive (page loaded, then <c>data-interactive</c> marker rendered by Routes.razor
    ///     at the first interactive render only, no reconnection in progress; the network is never "idle": the application polls continuously).</summary>
    protected async Task GotoAsync(string path)
    {
        await Page.GotoAsync(BaseUrl + path, new PageGotoOptions { WaitUntil = WaitUntilState.Load });
        await WaitInteractiveAsync();
    }

    /// <summary>
    ///     Waits for the first interactive render of the opened page (once per load): before that, the prerendered page is visible but
    ///     a click has no effect (failures on a cold start of the stack, when the circuit takes several seconds to connect).
    /// </summary>
    protected async Task WaitInteractiveAsync() =>
        await Page.WaitForFunctionAsync(
            "() => document.querySelector('[data-interactive]') !== null && !document.querySelector('#components-reconnect-modal.components-reconnect-show, #components-reconnect-modal.components-reconnect-failed')",
            null, new PageWaitForFunctionOptions { Timeout = 60_000 });
}
