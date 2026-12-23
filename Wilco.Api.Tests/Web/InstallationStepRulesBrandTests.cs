extern alias WilcoWeb;

using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using FirstLaunchForm = WilcoWeb::Wilco.Services.Auth.FirstLaunchForm;
using InstallationStepRules = WilcoWeb::Wilco.Services.Auth.InstallationStepRules;
using InstallationUploads = WilcoWeb::Wilco.Services.Auth.InstallationUploads;

namespace Wilco.Api.Tests.Web;

/// <summary>First launch, Brand screen: a refused logo does not replace the one chosen before; a checked theme radio removes the imported zip.</summary>
[TestFixture]
public sealed class InstallationStepRulesBrandTests
{
    [Test]
    public async Task LogoRefuseGardeLeLogoPrecedent()
    {
        var uploads = new InstallationUploads(TimeProvider.System);
        var before = new FirstLaunchForm { Logo = "AAAA", LogoName = "ancien.png" };
        var file = new FormFileCollection { new FormFile(new MemoryStream([1, 2, 3, 4]), 0, 4, "logoFile", "faux.png") };

        var form = await InstallationStepRules.ReadUploadsAsync(before, new FormCollection([], file), uploads, TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(form.Error("logo"), Is.Not.Null, "le refus est dit");
            Assert.That(form.Logo, Is.EqualTo("AAAA"), "le logo accepté avant reste");
            Assert.That(form.LogoName, Is.EqualTo("ancien.png"), "jamais le nom du fichier refusé");
        });
    }

    [Test]
    public async Task RadioThemePosteRetireLeZipImporte()
    {
        var uploads = new InstallationUploads(TimeProvider.System);
        var zip = uploads.Put([1, 2, 3])!;
        var before = new FirstLaunchForm { SkinZip = zip, SkinZipName = "theme.zip" };
        var posted = new FormCollection(new Dictionary<string, StringValues> { ["skin"] = ThemeTokens.BaseId });

        var form = await InstallationStepRules.ReadUploadsAsync(before, posted, uploads, TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(form.SkinZip, Is.Empty, "thème de base choisi : le zip n'est plus importé");
            Assert.That(form.SkinZipName, Is.Empty);
            Assert.That(uploads.Get(zip), Is.Null, "retiré de la réserve");
        });
    }
}
