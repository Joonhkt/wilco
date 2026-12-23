extern alias WilcoWeb;

using System.Text.RegularExpressions;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Account;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     My account › Passkeys rendered for real (HtmlRenderer): the bin follows the connector's rule, the last active passkey cannot be
///     removed, a pending passkey can always be removed.
/// </summary>
[TestFixture]
public sealed partial class MyPasskeysBlockRenderTests
{
    [Test]
    public async Task RemoveButton_WhenOneActiveAndOnePending_ShouldLockOnlyTheActiveOne()
    {
        var html = await RenderAsync(Passkey("a", "Clé du poste", pending: false), Passkey("b", "Clé en attente", pending: true));

        Assert.Multiple(() =>
        {
            Assert.That(RemoveDisabled(html, "Clé du poste"), Is.True, "la seule passkey active : le connecteur refuserait son retrait");
            Assert.That(RemoveDisabled(html, "Clé en attente"), Is.False, "une passkey en attente se retire");
        });
    }

    [Test]
    public async Task RemoveButton_WhenTheOnlyPasskeyIsPending_ShouldStayEnabled()
    {
        var html = await RenderAsync(Passkey("b", "Clé en attente", pending: true));

        Assert.That(RemoveDisabled(html, "Clé en attente"), Is.False);
    }

    [Test]
    public async Task RemoveButton_WhenTwoActive_ShouldBeEnabledOnBoth()
    {
        var html = await RenderAsync(Passkey("a", "Clé A", pending: false), Passkey("c", "Clé C", pending: false));

        Assert.Multiple(() =>
        {
            Assert.That(RemoveDisabled(html, "Clé A"), Is.False);
            Assert.That(RemoveDisabled(html, "Clé C"), Is.False);
        });
    }

    private static PasskeyDto Passkey(string id, string name, bool pending) =>
        new() { Id = id, Name = name, Pending = pending, AddedAt = DateTimeOffset.UnixEpoch };

    private static async Task<string> RenderAsync(params PasskeyDto[] items)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto { Items = items, Available = true }));
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton<IDialogService>(new DialogService()).AddSingleton<NavigationManager>(new TestNavigation())
            .BuildServiceProvider();
        await using var harness = await ComponentHarness<MyPasskeysBlock>.CreateAsync(services);
        return harness.Html;
    }

    /// <summary>True if the "Remove <paramref name="name" />" bin is greyed out.</summary>
    private static bool RemoveDisabled(string html, string name)
    {
        var button = RemoveButtons().Matches(html).Select(m => m.Value).Single(b => b.Contains($"aria-label=\"Retirer {name}\"", StringComparison.Ordinal));
        return DisabledAttribute().IsMatch(button);
    }

    [GeneratedRegex("<button[^>]*aria-label=\"Retirer [^\"]*\"[^>]*>")]
    private static partial Regex RemoveButtons();

    [GeneratedRegex(@"\sdisabled(\s|>|=)")]
    private static partial Regex DisabledAttribute();

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/account");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
