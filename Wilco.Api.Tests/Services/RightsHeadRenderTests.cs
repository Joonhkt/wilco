using System.Reflection;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wilco.Api.Tests.Services;

/// <summary>Common header of the "Check rights" dialogs (token, host): ring, verdict and counters, as the two dialogs showed them.</summary>
[TestFixture]
public sealed class RightsHeadRenderTests
{
    [Test]
    public async Task Render_WhenEveryFunctionIsGranted_ShouldShowTheFullVerdictWithoutCounters()
    {
        var html = await RenderAsync(100, [TokenRightState.Granted, TokenRightState.Granted], withExtras: true);

        Assert.That(html, Does.Contain("tr-ring tr-ok").And.Contain("100 %").And.Contain("peut tout faire").And.Contain("root@pam!wilco"));
        Assert.That(html, Does.Contain("à côté du nom"), "le propre de la fenêtre reste à côté du nom");
        Assert.That(html, Does.Not.Contain("tr-chips").And.Not.Contain("après les compteurs"), "aucun compteur quand tout est permis");
    }

    [Test]
    public async Task Render_WhenFunctionsAreMissing_ShouldCountEachStateAndKeepTheExtraChip()
    {
        TokenRightState[] states =
        [
            TokenRightState.Granted, TokenRightState.Missing, TokenRightState.Missing, TokenRightState.Partial, TokenRightState.Unverified
        ];

        var html = await RenderAsync(20, states, withExtras: true);

        Assert.That(html, Does.Contain("tr-ring tr-bad").And.Contain("peut faire 1 fonction sur 5"));
        Assert.That(html, Does.Contain("2 impossibles").And.Contain("1 partielle").And.Contain("1 non vérifiée").And.Contain("après les compteurs"));
    }

    [Test]
    public async Task Render_WhenNothingIsGranted_ShouldDrawNoArcAndWhenHalfShouldBeOrange()
    {
        var none = await RenderAsync(0, [TokenRightState.Missing], withExtras: false);
        var half = await RenderAsync(50, [TokenRightState.Granted, TokenRightState.Missing], withExtras: false);

        Assert.That(none, Does.Not.Contain("tr-ring-fill"), "0 % : pas d'arc");
        Assert.That(half, Does.Contain("tr-ring tr-warn").And.Contain("tr-ring-fill"));
    }

    private static async Task<string> RenderAsync(int percent, TokenRightState[] states, bool withExtras)
    {
        var type = Assembly.Load("Wilco.Web").GetTypes().Single(t => t.Name == "RightsHead");
        var parameters = new Dictionary<string, object?>
        {
            ["Percent"] = percent,
            ["Subject"] = "root@pam!wilco",
            ["CheckedAt"] = DateTimeOffset.UtcNow,
            ["Granted"] = states.Count(s => s == TokenRightState.Granted),
            ["Total"] = states.Length,
            ["States"] = states.AsEnumerable()
        };
        if (withExtras)
        {
            parameters["SubjectExtra"] = (RenderFragment)(b => b.AddContent(0, "à côté du nom"));
            parameters["ChipsExtra"] = (RenderFragment)(b => b.AddContent(0, "après les compteurs"));
        }

        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            System.Net.WebUtility.HtmlDecode((await renderer.RenderComponentAsync(type, ParameterView.FromDictionary(parameters))).ToHtmlString()));
    }
}
