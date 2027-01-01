using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using Entities.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     Forbidden to tokens, fully closed: an API token (even "Permissions: write") writes nothing about accounts, roles,
///     groups, assignments or admin removals (temporary password included); a person's session is required; reads stay open. Otherwise the
///     token creates a local account, gives it a role, reads its password, and that account arms on its own in production without the token's
///     arming request.
/// </summary>
[TestFixture]
public sealed class AccountsNotByTokenTests
{
    /// <summary>All the writes of the Permissions page (all closed to tokens), named one by one.</summary>
    private static readonly string[] _HumanOnly =
    [
        nameof(RightsController.CreateUserAsync), nameof(RightsController.UpdateUserAsync), nameof(RightsController.ResetPasswordAsync),
        nameof(RightsController.DeleteUserAsync),
        nameof(RightsController.CreateGroupAsync), nameof(RightsController.UpdateGroupAsync), nameof(RightsController.SetMembersAsync),
        nameof(RightsController.DeleteGroupAsync),
        nameof(RightsController.CreateRoleAsync), nameof(RightsController.UpdateRoleAsync), nameof(RightsController.ResetRoleAsync),
        nameof(RightsController.DeleteRoleAsync), nameof(RightsController.SetRoleNotificationsAsync),
        nameof(RightsController.GrantAsync), nameof(RightsController.RevokeAsync),
        nameof(RightsController.ConfirmAdminRevocationAsync), nameof(RightsController.RefuseAdminRevocationAsync),
        nameof(RightsController.CancelAdminRevocationAsync), nameof(RightsController.GetAdminRevocationLinkAsync),
        nameof(RightsController.ConfirmAdminRevocationLinkAsync), nameof(RightsController.RefuseAdminRevocationLinkAsync),
        nameof(RightsController.AccessRequestCodeAsync)
    ];

    private static IEnumerable<string> Reads =>
        ApiTokenScopeMap.Actions(typeof(RightsController)).Where(m => !ApiTokenScopeMap.IsWrite(m)).Select(m => m.Name);

    private static IEnumerable<string> HumanOnly => _HumanOnly;

    [TestCase(nameof(ConnexionRightsController.LinkAsync))]
    [TestCase(nameof(ConnexionRightsController.UpdateAsync))]
    public void LinkedGroup_WhenCalledByAnApiToken_ShouldBeRefused(string action) =>
        Assert.That(Run(typeof(ConnexionRightsController).GetMethod(action)!, PersonalTokenAuthenticationHandler.SchemeName)?.StatusCode,
            Is.EqualTo(StatusCodes.Status403Forbidden), "un groupe relié donne un rôle");

    [Test]
    public void PlaceLink_WhenCalledByAnApiToken_ShouldBeRefused() =>
        Assert.That(Run(typeof(ModulePlaceLinksController).GetMethod(nameof(ModulePlaceLinksController.LinkAsync))!, PersonalTokenAuthenticationHandler.SchemeName)?.StatusCode,
            Is.EqualTo(StatusCodes.Status403Forbidden));

    /// <summary>
    ///     Sign-in methods: a break-glass account is Infra admin and its password comes back in the response; a changed
    ///     provider or directory decides who gets in. Every write is closed to tokens, reads stay open.
    /// </summary>
    private static IEnumerable<string> SignInWrites =>
        ApiTokenScopeMap.Actions(typeof(SignInMethodsController)).Where(ApiTokenScopeMap.IsWrite).Select(m => m.Name);

    [TestCaseSource(nameof(SignInWrites))]
    public void SignInMethod_WhenWrittenByAnApiToken_ShouldBeRefusedWithTheAccountsMessage(string action)
    {
        var method = typeof(SignInMethodsController).GetMethod(action)!;

        Assert.Multiple(() =>
        {
            Assert.That(Run(method, PersonalTokenAuthenticationHandler.SchemeName)?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden), "geste ouvert à un jeton d'API");
            Assert.That(Run(method, PersonalTokenAuthenticationHandler.SchemeName)?.Message,
                Is.EqualTo(Messages.ResourceManager.GetString("Error_ApiToken_NoAccounts", CultureInfo.CurrentUICulture)));
            Assert.That(Run(method, "Cookies"), Is.Null, "une session de personne passe");
        });
    }

    [Test]
    public void SignInMethods_ShouldCloseBreakGlassAndStayReadable() =>
        Assert.Multiple(() =>
        {
            Assert.That(SignInWrites, Is.SupersetOf(new[]
            {
                nameof(SignInMethodsController.CreateBreakGlassAsync), nameof(SignInMethodsController.RenewBreakGlassAsync),
                nameof(SignInMethodsController.DeleteBreakGlassAsync), nameof(SignInMethodsController.AddAsync), nameof(SignInMethodsController.UpdateAsync),
                nameof(SignInMethodsController.DeleteAsync), nameof(SignInMethodsController.SetDirectoryAsync), nameof(SignInMethodsController.DeleteDirectoryAsync)
            }));
            Assert.That(Run(typeof(SignInMethodsController).GetMethod(nameof(SignInMethodsController.GetAsync))!, PersonalTokenAuthenticationHandler.SchemeName), Is.Null);
        });

    [TestCase(nameof(ClientDirectoryGroupsController.LinkAsync))]
    [TestCase(nameof(ClientDirectoryGroupsController.UpdateAsync))]
    [TestCase(nameof(ClientDirectoryGroupsController.UnlinkAsync))]
    public void ClientGroup_WhenWrittenByAnApiToken_ShouldBeRefused(string action) =>
        Assert.Multiple(() =>
        {
            Assert.That(Run(typeof(ClientDirectoryGroupsController).GetMethod(action)!, PersonalTokenAuthenticationHandler.SchemeName)?.StatusCode,
                Is.EqualTo(StatusCodes.Status403Forbidden), "un groupe relié donne un rôle du portail");
            Assert.That(Run(typeof(ClientDirectoryGroupsController).GetMethod(action)!, "Cookies"), Is.Null);
        });

    /// <summary>A key would slip in an SSH key ticked by default in New VM, Clone and Lab, left there after its revocation.</summary>
    /// <remarks><c>api/labo/keys</c> calls the same AddKeyAsync/DeleteKeyAsync, closed the same way.</remarks>
    [TestCase(typeof(MySshKeysController), nameof(MySshKeysController.AddAsync))]
    [TestCase(typeof(MySshKeysController), nameof(MySshKeysController.DeleteAsync))]
    [TestCase(typeof(LaboController), nameof(LaboController.AddKeyAsync))]
    [TestCase(typeof(LaboController), nameof(LaboController.DeleteKeyAsync))]
    public void MySshKey_WhenWrittenByAnApiToken_ShouldBeRefused(Type controller, string action) =>
        Assert.Multiple(() =>
        {
            Assert.That(Run(controller.GetMethod(action)!, PersonalTokenAuthenticationHandler.SchemeName)?.Message,
                Is.EqualTo(Messages.ResourceManager.GetString("Error_ApiToken_NoSshKey", CultureInfo.CurrentUICulture)));
            Assert.That(Run(controller.GetMethod(action)!, "Cookies"), Is.Null);
        });

    [TestCase(nameof(ClientDirectoryGroupsController.ListAsync))]
    [TestCase(nameof(ClientDirectoryGroupsController.SearchAsync))]
    [TestCase(nameof(ClientDirectoryGroupsController.PreviewAsync))]
    public void ClientGroup_WhenReadByAnApiToken_ShouldStayOpen(string action) =>
        Assert.That(Run(typeof(ClientDirectoryGroupsController).GetMethod(action)!, PersonalTokenAuthenticationHandler.SchemeName), Is.Null);

    [TestCaseSource(nameof(HumanOnly))]
    public void Action_WhenCalledByAnApiToken_ShouldBeRefusedWithTheAccountsMessage(string action)
    {
        var refusal = Run(action, PersonalTokenAuthenticationHandler.SchemeName);

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Is.Not.Null, "geste ouvert à un jeton d'API");
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Is.EqualTo(Messages.ResourceManager.GetString("Error_ApiToken_NoAccounts", CultureInfo.CurrentUICulture)));
        });
    }

    [TestCaseSource(nameof(HumanOnly))]
    public void Action_WhenCalledFromAPersonSession_ShouldPass(string action) =>
        Assert.That(Run(action, "Cookies"), Is.Null);

    [TestCaseSource(nameof(Reads))]
    public void Read_WhenCalledByAnApiToken_ShouldStayOpen(string action) =>
        Assert.That(Run(action, PersonalTokenAuthenticationHandler.SchemeName), Is.Null);

    [Test]
    public void Writes_ShouldAllBeNamedHere() =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopeMap.Actions(typeof(RightsController)).Where(ApiTokenScopeMap.IsWrite).Select(m => m.Name), Is.EquivalentTo(_HumanOnly));
            Assert.That(Reads.Count(), Is.GreaterThanOrEqualTo(5), "lectures de la page Droits");
        });

    [Test]
    public void ArmingRefusal_WhenNoMessageGiven_ShouldKeepItsOwnMessage()
    {
        var refusal = Run(typeof(TokenArmingController).GetMethods().First(m => m.GetCustomAttribute<NotByTokenAttribute>() is not null),
            PersonalTokenAuthenticationHandler.SchemeName);

        Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_ApiToken_NoArming));
    }

    [Test]
    public void AccountsMessage_ShouldExistInFrenchAndEnglish() =>
        Assert.Multiple(() =>
        {
            Assert.That(Messages.ResourceManager.GetString("Error_ApiToken_NoAccounts", CultureInfo.GetCultureInfo("fr")),
                Is.EqualTo("Une clé ne gère pas les comptes, les rôles ni les mots de passe : passez par l'interface."));
            Assert.That(Messages.ResourceManager.GetString("Error_ApiToken_NoAccounts", CultureInfo.GetCultureInfo("en")),
                Is.EqualTo("A key does not manage accounts, roles or passwords: use the interface."));
        });

    private static ApiException? Run(string action, string scheme) =>
        Run(typeof(RightsController).GetMethod(action, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMethodException(nameof(RightsController), action), scheme);

    /// <summary>Action filters of the method and of its controller, run on a request authenticated by <paramref name="scheme" />.</summary>
    internal static ApiException? Run(MethodInfo method, string scheme)
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], scheme)) };
        var descriptor = new ControllerActionDescriptor { MethodInfo = method, ControllerTypeInfo = method.DeclaringType!.GetTypeInfo() };
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), descriptor), [], new Dictionary<string, object?>(), null!);
        var filters = method.GetCustomAttributes(true).Concat(method.DeclaringType!.GetCustomAttributes(true)).OfType<IActionFilter>();
        try
        {
            foreach (var filter in filters)
                filter.OnActionExecuting(context);
        }
        catch (ApiException e)
        {
            return e;
        }

        return null;
    }
}
