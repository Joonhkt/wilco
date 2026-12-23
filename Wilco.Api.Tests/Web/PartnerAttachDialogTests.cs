extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Clients;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>"Attach clients" rendered for real: a failed reading of the partners never makes a client "without partner".</summary>
[TestFixture]
public sealed class PartnerAttachDialogTests
{
    private static readonly PartnerDto _Partner = new() { Code = "p1", Name = "Delta", Clients = [] };

    private static async Task<ComponentHarness<PartnerAttachDialog>> OpenAsync(IProxmoxApiClient api)
    {
        var services = new ServiceCollection().AddSingleton(api).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton(new PublicSettingsState(api)).BuildServiceProvider();
        var dialog = await ComponentHarness<PartnerAttachDialog>.CreateAsync(services);
        await dialog.InvokeAsync("ShowAsync", _Partner);
        return dialog;
    }

    [Test]
    public async Task Open_WhenPartnersReadFails_ShouldShowErrorAndBlockAttach()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetClientRegistryAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ClientDto>>.Ok([new ClientDto { Code = "acme", Name = "Acme", DatacenterId = "dc1", Pool = "acme" }]));
        api.GetPartnersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<PartnerDto>>.Fail("UNAVAILABLE", "Partenaires illisibles."));

        await using var dialog = await OpenAsync(api);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<ErrorDetail>("_Error")?.Message, Is.EqualTo("Partenaires illisibles."));
            Assert.That(dialog.Field<bool>("_Loaded"), Is.False, "le bouton « Rattacher » reste grisé");
            Assert.That(dialog.Html, Does.Not.Contain("pa-intro").And.Not.Contain("sans partenaire"), "aucun faux compte ni mention « sans partenaire »");
        });
    }

    [Test]
    public async Task Open_WhenBothReadsWork_ShouldBeLoadedWithoutError()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetClientRegistryAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ClientDto>>.Ok([new ClientDto { Code = "acme", Name = "Acme", DatacenterId = "dc1", Pool = "acme" }]));
        api.GetPartnersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<PartnerDto>>.Ok([_Partner]));

        await using var dialog = await OpenAsync(api);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<ErrorDetail>("_Error"), Is.Null);
            Assert.That(dialog.Field<bool>("_Loaded"), Is.True);
        });
    }
}
