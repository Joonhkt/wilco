extern alias WilcoWeb;

using System.Security.Claims;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Account;
using WilcoWeb::Wilco.Pages.Rights;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Permissions rendered for real (HtmlRenderer), failed API readings: the error banner, never "No local account" or "None
///     yet" as if the list had been read empty, and a failed re-read keeps the list already shown.
/// </summary>
[TestFixture]
public sealed class RightsReadFailureRenderTests
{
    private static readonly ErrorDetail Down = new() { Code = ApiErrorCodes.DatabaseUnavailable, Message = "API injoignable" };

    [Test]
    public async Task People_WhenTheFirstReadFails_ShouldNotSayThereIsNoLocalAccount()
    {
        var api = Api(fail: true);
        await using var page = await RenderPageAsync(api);

        await page.InvokeAsync("LoadAsync");

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain("API injoignable"), "bandeau d'erreur");
            Assert.That(page.Html, Does.Not.Contain("Aucun compte local"), "liste non lue, pas « aucun compte »");
            Assert.That(page.Html, Does.Not.Contain("Aucun groupe."), "groupes non lus, pas « aucun groupe »");
        });
    }

    [Test]
    public async Task People_WhenARereadFails_ShouldKeepThePeopleAlreadyShown()
    {
        var api = Api(fail: false);
        await using var page = await RenderPageAsync(api);
        await page.InvokeAsync("LoadAsync");
        Fail(api);

        await page.InvokeAsync("LoadAsync");

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain("API injoignable"), "bandeau d'erreur");
            Assert.That(page.Html, Does.Contain("Camille Durand"), "la personne lue avant reste");
            Assert.That(page.Html, Does.Not.Contain("Aucun compte local"));
        });
    }

    [Test]
    public async Task People_WhenTheReadSucceedsEmpty_ShouldSayThereIsNoLocalAccount()
    {
        var api = Api(fail: false, users: []);
        await using var page = await RenderPageAsync(api);

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Html, Does.Contain("Aucun compte local"));
    }

    [Test]
    public async Task RolesTab_WhenTheRolesWereNotRead_ShouldNotSayThereIsNoCustomRole()
    {
        var html = await RenderRolesAsync([]);

        Assert.That(html, Does.Not.Contain("Aucun pour l'instant"));
    }

    [Test]
    public async Task RolesTab_WhenOnlyBuiltInRoles_ShouldSayThereIsNoCustomRoleYet()
    {
        var html = await RenderRolesAsync([new RoleDto { Id = "readers", Name = "Lecture infra", BuiltIn = true }]);

        Assert.That(html, Does.Contain("Aucun pour l'instant"));
    }

    [TestCase("tokens")]
    public async Task Tab_WhenTheApiIsDownAndTheTabShowsItsOwnBanner_ShouldShowTheErrorOnce(string tab)
    {
        var api = Api(fail: true);
        await using var page = await RenderPageAsync(api);
        page.Instance.GetType().GetProperty("Tab")!.SetValue(page.Instance, tab);

        await page.InvokeAsync("LoadAsync");
        await Task.Delay(300); // the tab reads the API on its own
        await page.RenderAsync();

        Assert.That(Regex.Count(page.Html, "API injoignable"), Is.EqualTo(1), "un seul bandeau d'erreur : " + tab);
    }

    [Test]
    public async Task PasswordForm_WhenTheTwoEntriesDiffer_ShouldSayItOnce()
    {
        var services = new ServiceCollection().AddSingleton(Substitute.For<IProxmoxApiClient>()).AddSingleton(Substitute.For<IJSRuntime>()).AddLogging()
            .BuildServiceProvider();
        await using var form = await ComponentHarness<PasswordChangeForm>.CreateAsync(services, new Dictionary<string, object> { ["Login"] = "cdurand" });
        form.SetField("_Current", "Ancien-mot-de-passe-1");
        form.SetField("_New", "Nouveau-mot-de-passe-2");
        form.SetField("_Confirm", "Autre-mot-de-passe-3");

        await form.InvokeAsync("SubmitAsync");

        Assert.That(Regex.Count(form.Html, "Les deux saisies du nouveau mot de passe diffèrent"), Is.EqualTo(1));
    }

    private static IProxmoxApiClient Api(bool fail, IReadOnlyList<UserDto>? users = null)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        if (fail)
        {
            Fail(api);
            return api;
        }
        api.GetUsersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<UserDto>>.Ok(
            users ?? [new UserDto { Id = "u1", Login = "cdurand", DisplayName = "Camille Durand" }]));
        api.GetGroupsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<GroupDto>>.Ok([]));
        api.GetAssignmentsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<AssignmentDto>>.Ok([]));
        api.GetRolesAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<RoleDto>>.Ok([]));
        api.GetRightsDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterRef>>.Ok([]));
        api.GetRightsClientsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ClientChoiceDto>>.Ok([]));
        api.GetExternalPeopleAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ExternalPersonDto>>.Ok([]));
        api.GetAdminRevocationsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<AdminRevocationDto>>.Ok([]));
        api.GetObjectGroupsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ObjectGroupDto>>.Ok([]));
        api.GetAllTokensAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<List<ApiTokenAdminDto>>.Ok([]));
        return api;
    }

    private static void Fail(IProxmoxApiClient api)
    {
        api.GetUsersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<UserDto>>.Fail(Down));
        api.GetGroupsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<GroupDto>>.Fail(Down));
        api.GetAssignmentsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<AssignmentDto>>.Fail(Down));
        api.GetRolesAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<RoleDto>>.Fail(Down));
        api.GetRightsDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterRef>>.Fail(Down));
        api.GetRightsClientsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ClientChoiceDto>>.Fail(Down));
        api.GetExternalPeopleAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ExternalPersonDto>>.Fail(Down));
        api.GetAdminRevocationsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<AdminRevocationDto>>.Fail(Down));
        api.GetObjectGroupsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ObjectGroupDto>>.Fail(Down));
        api.GetAllTokensAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<List<ApiTokenAdminDto>>.Fail(Down));
    }

    private static async Task<ComponentHarness<RightsPage>> RenderPageAsync(IProxmoxApiClient api)
    {
        var auth = Substitute.For<AuthenticationStateProvider>();
        auth.GetAuthenticationStateAsync().Returns(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "local:admin"), new Claim(ClaimTypes.Role, UserRoles.DevOps)], "test"))));
        var viewAs = new ViewAsState();
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton<IDialogService>(new DialogService()).AddSingleton(viewAs).AddSingleton(new AccessState(api, viewAs))
            .AddSingleton(auth).AddSingleton<NavigationManager>(new TestNavigation()).AddSingleton(new PublicSettingsState(api))
            .AddLogging().BuildServiceProvider();
        return await ComponentHarness<RightsPage>.CreateAsync(services);
    }

    private static async Task<string> RenderRolesAsync(IReadOnlyList<RoleDto> roles)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton<IDialogService>(new DialogService()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton(new AccessState(api, new ViewAsState())).AddSingleton(Substitute.For<IJSRuntime>()).AddLogging().BuildServiceProvider();
        await using var tab = await ComponentHarness<RolesTab>.CreateAsync(services, new Dictionary<string, object> { ["Roles"] = roles });
        return tab.Html;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/rights");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
