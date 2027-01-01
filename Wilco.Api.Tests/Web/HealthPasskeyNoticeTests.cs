extern alias WilcoWeb;

using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WilcoWeb::Wilco.Pages.Health;

namespace Wilco.Api.Tests.Web;

/// <summary>Invitation to arm production by passkey, on the Health page: shown while the code is in use, with the one next step.</summary>
[TestFixture]
public sealed class HealthPasskeyNoticeTests
{
    [TestCase(false, true, "/settings?p=securite.zone.passkey-adresse")]
    [TestCase(true, true, "/account#passkeys")]
    [TestCase(true, false, "/settings?p=securite.zone.armement-passkey")]
    public async Task Notice_WhenProductionIsArmedWithACode_ShouldGiveTheOneNextStep(bool available, bool needsAnchor, string link)
    {
        var html = await RenderAsync(new PasskeysDto { LastRemovable = true, Available = available, NeedsAnchor = needsAnchor });

        Assert.That(System.Text.RegularExpressions.Regex.Matches(html, "href=\"([^\"]+)\"").Select(m => m.Groups[1].Value), Is.EqualTo(new[] { link }));
        Assert.That(html, Does.Contain("La production s'arme avec un code.").And.Contain("bi-fingerprint"));
    }

    [Test]
    public async Task Notice_WhenUnknownOrAlreadyArmedByPasskey_ShouldShowNothing()
    {
        Assert.That((await RenderAsync(null)).Trim(), Is.Empty);
        Assert.That((await RenderAsync(new PasskeysDto { Available = true, NeedsAnchor = true })).Trim(), Is.Empty);
    }

    private static async Task<string> RenderAsync(PasskeysDto? passkeys)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return System.Net.WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<HealthPasskeyNotice>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Passkeys"] = passkeys }))).ToHtmlString()));
    }
}
