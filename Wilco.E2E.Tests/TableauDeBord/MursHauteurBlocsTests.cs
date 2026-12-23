using System.Net.Http.Json;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.TableauDeBord;

/// <summary>Status cards of the wall (failed backups, failed tasks, certificates): each keeps its minimum height, nothing is clipped.</summary>
[TestFixture]
public sealed class MursHauteurBlocsTests : Support.E2EPageTest
{
    private static readonly HttpClient _Http = new() { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/") };

    [TestCase(1400, 900, false)]
    [TestCase(1400, 900, true)]
    [TestCase(1920, 1080, false)]
    [TestCase(1920, 1080, true)]
    [TestCase(767, 900, false)]
    [TestCase(767, 900, true)]
    [TestCase(390, 800, false)]
    [TestCase(390, 800, true)]
    public async Task Mur_WhenStatusCardsAreOnTheWall_ShouldNotCutOrOverflowAnyOfThem(int width, int height, bool dark) =>
        await AssertNoCutAsync(width, height, dark, 4);

    /// <summary>Narrow blocks (3 columns out of 16): the lines wrap without cutting the datacenter name letter by letter.</summary>
    [TestCase(1400, 900, false)]
    [TestCase(1400, 900, true)]
    public async Task Mur_WhenStatusCardsAreNarrow_ShouldNotCutOrOverflowAnyOfThem(int width, int height, bool dark) =>
        await AssertNoCutAsync(width, height, dark, 3);

    private async Task AssertNoCutAsync(int width, int height, bool dark, int columns)
    {
        var name = "dj-" + Guid.NewGuid().ToString("N")[..8];
        var kinds = new[] { "FailedBackups", "FailedTasks", "Certificates" };
        var blocks = kinds.Select((kind, i) => new { kind, x = i * columns, y = 0, w = columns, h = 2, page = 0 }).ToArray();
        using var created = await _Http.PostAsJsonAsync("api/walls", new { name, title = "Mur " + name, refreshSeconds = (int?)null, forceDark = dark, blocks });
        created.EnsureSuccessStatusCode();
        try
        {
            await Page.SetViewportSizeAsync(width, height);
            await GotoAsync("/wall/" + name);
            foreach (var kind in kinds)
            {
                var block = Page.Locator(".wall-block-" + kind.ToLowerInvariant());
                await Expect(block).ToBeVisibleAsync(new() { Timeout = 30000 });
                await Expect(block.Locator(".wall-card")).ToBeVisibleAsync();
            }

            // One second for the readings to arrive (lines, "+N") before measuring.
            await Page.WaitForTimeoutAsync(1500);
            var sizes = await Page.EvaluateAsync<double[][]>("""
                () => [...document.querySelectorAll('.wall-block-failedbackups, .wall-block-failedtasks, .wall-block-certificates')]
                    .map(b => { const c = b.querySelector('.wall-card'); return [b.scrollHeight, b.clientHeight, c.scrollHeight, c.clientHeight, b.getBoundingClientRect().height]; })
                """);
            var tags = await Page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.wall-row > .wall-muted')].map(e => e.getBoundingClientRect().height / parseFloat(getComputedStyle(e).lineHeight || '20') )");
            TestContext.Out.WriteLine($"{width}x{height} dark={dark} : " + string.Join(" | ", sizes.Select(s => string.Join("/", s.Select(v => Math.Round(v))))));
            Assert.Multiple(() =>
            {
                Assert.That(tags, Is.All.LessThan(2.5), "nom du datacenter : jamais une lettre par ligne");
                Assert.That(sizes, Has.Length.EqualTo(3));
                foreach (var s in sizes)
                {
                    Assert.That(s[0], Is.LessThanOrEqualTo(s[1] + 1), "bloc : contenu plus haut que le bloc");
                    Assert.That(s[2], Is.LessThanOrEqualTo(s[3] + 1), "carte : contenu plus haut que la carte");
                }
            });
            Directory.CreateDirectory(Path.Combine(TestContext.CurrentContext.WorkDirectory, "e2e-captures"));
            await Page.ScreenshotAsync(new() { Path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "e2e-captures", $"mur-dj-{width}-{columns}-{(dark ? "sombre" : "clair")}.png") });
        }
        finally
        {
            await _Http.DeleteAsync("api/walls/" + name);
        }
    }
}
