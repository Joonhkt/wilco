using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.ReverseProxy;

/// <summary>Certificates page on the local stack: check of a file in "Import a certificate" (nothing is imported), detail of a line.</summary>
[TestFixture]
public sealed class CertificatesTests : Support.E2EPageTest
{
    private string _Folder = "";

    [OneTimeSetUp]
    public void CreateFiles()
    {
        _Folder = Directory.CreateTempSubdirectory("wilco-e2e-crt-").FullName;
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=expire.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        using var expired = request.CreateSelfSigned(now.AddDays(-400), now.AddDays(-30));
        File.WriteAllText(Path.Combine(_Folder, "expire.pem"), expired.ExportCertificatePem());
        File.WriteAllText(Path.Combine(_Folder, "expire.key"), rsa.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(_Folder, "gros.pem"), new string('A', 300 * 1024));
    }

    [OneTimeTearDown]
    public void DeleteFiles() => Directory.Delete(_Folder, recursive: true);

    private async Task<ILocator> OpenPemImportAsync()
    {
        await GotoAsync("/certificates");
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Importer un certificat" }).First, dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "PEM et clé" }).ClickAsync();
        // Two file fields: the PEM format is shown (otherwise the file would go to the PFX field, cleared when the format changes).
        await Expect(dialog.Locator("input[type=file]")).ToHaveCountAsync(2);
        return dialog;
    }

    [Test]
    public async Task Import_WhenTheCertificateIsExpired_ShouldSayExpiredSinceOnALineBelowTheTitle()
    {
        var dialog = await OpenPemImportAsync();
        var files = dialog.Locator("input[type=file]");
        await files.Nth(0).SetInputFilesAsync(Path.Combine(_Folder, "expire.pem"));
        await files.Nth(1).SetInputFilesAsync(Path.Combine(_Folder, "expire.key"));

        var alert = dialog.Locator(".alert");
        await Expect(alert).ToContainTextAsync(new Regex("expiré depuis 3[01] jours"));
        await Expect(alert).Not.ToContainTextAsync("(-");
        var title = await alert.Locator("b").BoundingBoxAsync();
        var detail = await alert.Locator("small").BoundingBoxAsync();
        Assert.That(detail!.Y, Is.GreaterThanOrEqualTo(title!.Y + title.Height - 1), "détail sous le titre, pas collé à sa suite");
    }

    [Test]
    public async Task Import_WhenTheCertificateIsTooBigAndTheKeyIsPickedAfter_ShouldKeepSayingTooBig()
    {
        var dialog = await OpenPemImportAsync();
        var files = dialog.Locator("input[type=file]");
        await files.Nth(0).SetInputFilesAsync(Path.Combine(_Folder, "gros.pem"));
        await Expect(dialog.Locator(".alert")).ToContainTextAsync("Fichier trop gros");

        await files.Nth(1).SetInputFilesAsync(Path.Combine(_Folder, "expire.key"));

        await Expect(dialog.Locator(".alert")).ToContainTextAsync("Fichier trop gros");
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Importer", Exact = true })).ToBeDisabledAsync();
    }

    [Test]
    public async Task Row_WhenExpanded_ShouldKeepTheColumnWidths()
    {
        await GotoAsync("/certificates");
        var row = Page.Locator("tr.crt-row").First;
        await Expect(row).ToBeVisibleAsync(new() { Timeout = 30_000 });
        var type = Page.GetByRole(AriaRole.Columnheader, new() { Name = "Type", Exact = true });
        var before = await type.BoundingBoxAsync();

        await ClickUntilVisibleAsync(row, Page.Locator("tr.crt-detail"));
        var after = await type.BoundingBoxAsync();

        Assert.Multiple(() =>
        {
            Assert.That(after!.X, Is.EqualTo(before!.X).Within(1), "colonne Type au même endroit");
            Assert.That(after.Width, Is.EqualTo(before.Width).Within(1));
        });
    }
}
