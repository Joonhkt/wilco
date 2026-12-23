using System.Net.Http.Json;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.TableauDeBord;

/// <summary>
///     Wall cards with a list (failed backups, failed tasks, certificates): the content grows with the data, the block height does not;
///     only the lines that fit remain (wall-fit.js), then an "and N others" line; nothing ever overflows.
/// </summary>
[TestFixture]
public sealed class MursListeQuiTientTests : Support.E2EPageTest
{
    private static readonly HttpClient _Http = new() { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/") };

    [TestCase(1400, 900)]
    [TestCase(390, 800)]
    public async Task Mur_WhenAListGrowsPastItsBlock_ShouldKeepWhatFitsThenAndNOthers(int width, int height)
    {
        var name = "dl-" + Guid.NewGuid().ToString("N")[..8];
        var kinds = new[] { "FailedBackups", "FailedTasks", "Certificates" };
        var blocks = kinds.Select((kind, i) => new { kind, x = i * 4, y = 0, w = 4, h = 2, page = 0 }).ToArray();
        using var created = await _Http.PostAsJsonAsync("api/walls", new { name, title = "Mur " + name, refreshSeconds = (int?)null, forceDark = false, blocks });
        created.EnsureSuccessStatusCode();
        try
        {
            await Page.SetViewportSizeAsync(width, height);
            await GotoAsync("/wall/" + name);
            foreach (var kind in kinds)
                await Expect(Page.Locator(".wall-block-" + kind.ToLowerInvariant() + " .wall-card")).ToBeVisibleAsync(new() { Timeout = 30000 });
            await Page.WaitForTimeoutAsync(1500);

            // The list of the test data may fit; we make it grow as the data would (cloned lines), then the script counts again.
            var report = await Page.EvaluateAsync<string[]>("""
                () => {
                    const cards = [...document.querySelectorAll('.wall-block-failedbackups .wall-card, .wall-block-failedtasks .wall-card, .wall-block-certificates .wall-card')];
                    return cards.map(card => {
                        const row = card.querySelector('[data-wall-item]');
                        const more = card.querySelector('[data-wall-more]');
                        if (!row || !more) return 'sans ligne';
                        for (let i = 0; i < 12; i++) card.insertBefore(row.cloneNode(true), more);
                        window.wallFit.run();
                        const items = [...card.querySelectorAll('[data-wall-item]')];
                        const visible = items.filter(i => !i.hidden);
                        const box = card.getBoundingClientRect();
                        const inside = visible.every(i => i.getBoundingClientRect().bottom <= box.bottom + 1);
                        return [visible.length, items.length, more.hidden ? 'cachee' : more.textContent.trim(), inside, card.scrollHeight <= card.clientHeight + 1].join('|');
                    });
                }
                """);
            TestContext.Out.WriteLine($"{width}x{height} : " + string.Join(" ; ", report));
            Assert.Multiple(() =>
            {
                Assert.That(report, Has.Length.EqualTo(3));
                foreach (var line in report)
                {
                    var parts = line.Split('|');
                    Assert.That(parts, Has.Length.EqualTo(5), "chaque carte a au moins une ligne : " + line);
                    var visible = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                    var total = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                    Assert.That(visible, Is.LessThan(total), "des lignes ne tiennent pas : " + line);
                    Assert.That(parts[2], Does.Match($"^et {total - visible} autres?$"), "ligne « et N autres » : " + line);
                    Assert.That((parts[3], parts[4]), Is.EqualTo(("true", "true")), "rien ne dépasse la carte : " + line);
                }
            });
            var more = Page.Locator(".wall-block-failedbackups [data-wall-more]");
            Directory.CreateDirectory(Path.Combine(TestContext.CurrentContext.WorkDirectory, "e2e-captures"));
            await Page.ScreenshotAsync(new() { Path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "e2e-captures", $"mur-liste-{width}.png") });
            await Expect(more).ToBeVisibleAsync();
        }
        finally
        {
            await _Http.DeleteAsync("api/walls/" + name);
        }
    }
}
