extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components;

namespace Wilco.Api.Tests.Web;

/// <summary>Choice lists rendered for real: the fixed texts passed by the pages (label, "All…", placeholder value) read in the person's language.</summary>
[TestFixture]
public sealed class SelectLabelsEnglishTests
{
    private static IServiceProvider Services() => new ServiceCollection()
        .AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton(new PublicSettingsState(Substitute.For<IProxmoxApiClient>())).BuildServiceProvider();

    private static readonly IReadOnlyList<SelectOption<string>> _Nodes = [new("pve1", "pve1"), new("pve2", "pve2")];

    [Test]
    public async Task MultiSelect_WhenEnglishUi_ShouldTranslateLabelAndAllLabel()
    {
        using var _ = new CultureScope("en-GB");
        await using var none = await ComponentHarness<MultiSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object> { ["Label"] = "Nœud", ["AllLabel"] = "Tous les nœuds", ["Options"] = _Nodes });
        await using var one = await ComponentHarness<MultiSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object>
            {
                ["Label"] = "Nœud", ["AllLabel"] = "Tous les nœuds", ["Options"] = _Nodes, ["Selected"] = (IReadOnlySet<string>)new HashSet<string> { "pve1" }
            });

        Assert.Multiple(() =>
        {
            Assert.That(none.Html, Does.Contain("All nodes").And.Not.Contain("Tous les nœuds"), "bouton sans filtre");
            Assert.That(one.Html, Does.Contain("Node: pve1").And.Not.Contain("Nœud"), "bouton avec un filtre");
        });
    }

    [Test]
    public async Task MultiSelect_WhenEnglishUi_ShouldTranslateTheAriaLabel()
    {
        using var _ = new CultureScope("en-GB");
        await using var list = await ComponentHarness<MultiSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object> { ["Label"] = "Gestes", ["AriaLabel"] = "Gestes du mandat", ["AllLabel"] = "Aucun geste", ["Options"] = _Nodes });

        Assert.That(list.Html, Does.Contain("aria-label=\"Actions of the mandate\"").And.Contain("No action").And.Not.Contain("Gestes du mandat"));
    }

    [Test]
    public async Task MultiSelect_WhenFrenchUi_ShouldKeepTheTextsAsGiven()
    {
        using var _ = new CultureScope("fr-FR");
        await using var list = await ComponentHarness<MultiSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object> { ["Label"] = "Nœud", ["AllLabel"] = "Tous les nœuds", ["Options"] = _Nodes });

        Assert.That(list.Html, Does.Contain("Tous les nœuds"));
    }

    [Test]
    public async Task MultiSelect_WhenTheTextIsAlreadyTranslated_ShouldKeepItAsIs()
    {
        using var _ = new CultureScope("en-GB");
        await using var list = await ComponentHarness<MultiSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object> { ["Label"] = "Server", ["AllLabel"] = "All servers", ["Options"] = _Nodes });

        Assert.That(list.Html, Does.Contain("All servers"));
    }

    [Test]
    public async Task SingleSelect_WhenEnglishUi_ShouldTranslateThePlaceholder()
    {
        using var _ = new CultureScope("en-GB");
        await using var list = await ComponentHarness<SingleSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object> { ["Placeholder"] = "Choisir un datacenter", ["Value"] = "", ["Options"] = _Nodes });

        Assert.That(list.Html, Does.Contain("Choose a datacenter").And.Not.Contain("Choisir un datacenter"));
    }

    [Test]
    public async Task SingleSelect_WhenEnglishUi_ShouldTranslateLabelAndAriaLabel()
    {
        using var _ = new CultureScope("en-GB");
        await using var list = await ComponentHarness<SingleSelect<string>>.CreateAsync(Services(),
            new Dictionary<string, object> { ["Label"] = "Nœud", ["AriaLabel"] = "Datacenter", ["Value"] = "pve1", ["Options"] = _Nodes });

        Assert.That(list.Html, Does.Contain("Node: pve1").And.Not.Contain("Nœud"));
    }
}
