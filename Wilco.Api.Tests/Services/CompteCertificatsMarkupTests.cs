using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>My account and Certificates: what the markup guarantees, checked on the .razor sources.</summary>
[TestFixture]
public sealed class CompteCertificatsMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CertificatesPage_WhenAProxyCarriesHttps_ShouldNotInventAWilcoRow", CertificatesPage_WhenAProxyCarriesHttps_ShouldNotInventAWilcoRow),
            ("ApiTokensBlock_Actions_ShouldClearThePreviousErrorFirst", ApiTokensBlock_Actions_ShouldClearThePreviousErrorFirst),
            ("CertificateImportDialog_WhenFileIsTooBigOrVolumeRefuses_ShouldShowTheReasonInsteadOfBreakingTheCircuit", CertificateImportDialog_WhenFileIsTooBigOrVolumeRefuses_ShouldShowTheReasonInsteadOfBreakingTheCircuit),
            ("ApiTokensBlock_LegacyTokenAndCreatedBanner_ShouldFollowTheRightsPicker", ApiTokensBlock_LegacyTokenAndCreatedBanner_ShouldFollowTheRightsPicker),
            ("RightsApiTokensTab_WhenATokenHasNoScope_ShouldStartOnTheSavableWriteAll", RightsApiTokensTab_WhenATokenHasNoScope_ShouldStartOnTheSavableWriteAll),
            ("AcmeActivateDialog_DnsPlaceholder_ShouldBeAProxmoxApiIdentifier", AcmeActivateDialog_DnsPlaceholder_ShouldBeAProxmoxApiIdentifier));

        void CertificatesPage_WhenAProxyCarriesHttps_ShouldNotInventAWilcoRow()
        {
            var page = Read("Certificats", "CertificatesPage.razor");

            Assert.Multiple(() =>
            {
                Assert.That(page, Does.Contain("private CertificateEntryDto? Wilco(CertificatesOverviewDto overview)"));
                Assert.That(page[page.IndexOf("private CertificateEntryDto? Wilco(", StringComparison.Ordinal)..], Does.Contain("return null;"), "HTTPS porté par un proxy : pas de ligne Wilco inventée");
                Assert.That(page, Does.Not.Contain("HTTPS par un proxy devant"));
            });
        }

        void ApiTokensBlock_Actions_ShouldClearThePreviousErrorFirst()
        {
            var block = Read("Account", "ApiTokensBlock.razor");

            Assert.Multiple(() =>
            {
                foreach (var method in new[] { "SaveScopeAsync", "RenewAsync", "RevokeAsync" })
                    Assert.That(Body(block, method), Does.Contain("_Error = null;"), method + " remet l'erreur à zéro");
                Assert.That(block, Does.Contain("private void Cancel() => (_Editing, _Error) = (null, null);"), "Annuler aussi");
            });
        }

        void CertificateImportDialog_WhenFileIsTooBigOrVolumeRefuses_ShouldShowTheReasonInsteadOfBreakingTheCircuit()
        {
            var dialog = Read("Certificats", "CertificateImportDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(Body(dialog, "ReadAsync"), Does.Contain("catch (IOException)").And.Contain("ErrorTooBig"), "fichier trop gros");
                Assert.That(Body(dialog, "ImportWilcoAsync"), Does.Contain("catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)").And.Contain("ErrorWrite"),
                    "volume plein ou en lecture seule");
            });
        }

        void ApiTokensBlock_LegacyTokenAndCreatedBanner_ShouldFollowTheRightsPicker()
        {
            var block = Read("Account", "ApiTokensBlock.razor");

            Assert.Multiple(() =>
            {
                Assert.That(Body(block, "Edit"), Does.Contain("token.Scope ?? ApiTokenScopes.WriteAll"), "jeton d'avant : le choix montré est le choix enregistrable");
                Assert.That(Body(block, "SaveScopeAsync"), Does.Contain("_Created = created with { Info = updated }"), "le bandeau suit les nouveaux droits");
            });
        }

        void RightsApiTokensTab_WhenATokenHasNoScope_ShouldStartOnTheSavableWriteAll()
        {
            var tab = Read("Rights", "ApiTokensTab.razor");

            Assert.That(Body(tab, "Edit"), Does.Contain("token.Scope ?? ApiTokenScopes.WriteAll"), "page Droits : jeton d'avant enregistrable comme dans Mon compte");
        }

        void AcmeActivateDialog_DnsPlaceholder_ShouldBeAProxmoxApiIdentifier()
        {
            var dialog = Read("Certificats", "AcmeActivateDialog.razor");

            Assert.That(dialog, Does.Contain(@"placeholder=""cf""").And.Not.Contain(@"placeholder=""cloudflare"""), "exemple de fournisseur DNS : l'identifiant de l'API Proxmox (cf)");
        }
    }

    /// <summary>Body (up to the next method) of the first method with this name.</summary>
    private static string Body(string source, string method)
    {
        var start = Regex.Match(source, @"(?m)^    (private|public|protected)[^\n]* " + method + @"\(");
        Assert.That(start.Success, Is.True, $"méthode « {method} » introuvable");
        var next = Regex.Match(source[(start.Index + start.Length)..], @"(?m)^    (private|public|protected) ");
        return next.Success ? source.Substring(start.Index, start.Length + next.Index) : source[start.Index..];
    }

    private static string Read(string folder, string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", folder, file));
}
