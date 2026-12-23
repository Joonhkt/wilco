using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Settings › Security, emergency account: the Delete button of the last account was greyed out, its reason
///     only in the tooltip (which Firefox does not show on a greyed-out button): the click did nothing. The button stays clickable and
///     the refusal is shown, with its reason.
/// </summary>
[TestFixture]
public sealed partial class SignInCardMarkupTests
{
    [Test]
    public void BreakGlassDeleteButton_WhenLastAccount_ShouldStayClickableAndShowTheRefusal()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Settings", "SignInCard.razor"));
        var button = DeleteButton().Match(markup);
        var handler = markup[markup.IndexOf("private async Task DeleteBreakGlassAsync", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(button.Success, Is.True, "bouton Supprimer d'un compte de secours introuvable");
            Assert.That(button.Value, Does.Not.Contain("disabled"), "jamais grisé : le clic doit répondre");
            Assert.That(handler, Does.Contain("BreakGlassRules.DeleteRefusal").And.Contain("_Toasts.ShowWarning(refusal)"),
                "le dernier : la raison du refus affichée, sans confirmation");
        });
    }

    [Test]
    public void EntraProviderRow_ShouldShowTheSecretExpiryChipAndReplaceSecretButtonOnlyForEntra()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Settings", "SignInProvidersCard.razor"));
        var replace = markup[(markup.IndexOf("SignInProviderKind.Entra)", markup.IndexOf("provider.FromConfiguration)", StringComparison.Ordinal), StringComparison.Ordinal))..];
        replace = replace[..replace.IndexOf("</button>", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(replace, Does.Contain("_SecretDialog!.OpenAsync(provider)").And.Contain("bi-key"), "« Remplacer le secret » : petite icône, ouvre sa fenêtre");
            Assert.That(markup, Does.Contain("@SecretChip(provider)").And.Contain("SecretExpiryState.Soon or SecretExpiryState.Expired"),
                "pastille orange à l'approche de la date, rouge une fois passée");
            Assert.That(markup, Does.Contain("DisplayFormat.Date(expires)"), "la date saisie s'affiche");
        });
    }

    [Test]
    public void ProviderStatus_WhenSecretExpired_ShouldSayExpiredNotWorks()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Settings", "SignInProvidersCard.razor"));
        var status = markup[markup.IndexOf("RenderFragment StatusOf(", StringComparison.Ordinal)..];
        status = status[..status.IndexOf("};", StringComparison.Ordinal)];

        Assert.That(status.IndexOf("SecretExpiryState.Expired", StringComparison.Ordinal), Is.InRange(status.IndexOf("Enabled: false", StringComparison.Ordinal), status.IndexOf("Status(provider.LastTestOk)", StringComparison.Ordinal)),
            "secret expiré : « Expiré » avant le résultat du dernier test (« Marche »)");
    }

    [GeneratedRegex(@"<button[^<]*?act-red[^<]*?DeleteBreakGlassAsync[^<]*?>", RegexOptions.Singleline)]
    private static partial Regex DeleteButton();
}
