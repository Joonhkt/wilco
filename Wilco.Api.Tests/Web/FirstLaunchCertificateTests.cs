extern alias WilcoWeb;

using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using FirstLaunchEndpoints = WilcoWeb::Wilco.Services.Auth.FirstLaunchEndpoints;
using FirstLaunchForm = WilcoWeb::Wilco.Services.Auth.FirstLaunchForm;
using InstallationStepRules = WilcoWeb::Wilco.Services.Auth.InstallationStepRules;
using InstallationUploads = WilcoWeb::Wilco.Services.Auth.InstallationUploads;
using LocalAuthentication = WilcoWeb::Wilco.Services.Auth.LocalAuthentication;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     First launch: a visitor without the installation code places no served certificate in the TLS folder, and does not
///     fill the reserve; a full reserve is said on screen instead of silently losing the file.
/// </summary>
[TestFixture]
public sealed class FirstLaunchCertificateTests
{
    private string _Directory = "";

    [SetUp]
    public void SetUp() => _Directory = Directory.CreateTempSubdirectory("wilco-tls-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Directory, recursive: true);

    private IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Tls:Directory"] = _Directory }).Build();

    private static (FirstLaunchForm Form, InstallationUploads Uploads) Form()
    {
        var uploads = new InstallationUploads(TimeProvider.System);
        return (new FirstLaunchForm { CertPfx = uploads.Put([1, 2, 3])!, CertPass = uploads.PutText("mot-de-passe-du-pfx")! }, uploads);
    }

    [Test]
    public void SessionClaims_WhenTheFirstAccountIsTheBreakGlassOne_ShouldMarkItsSession()
    {
        static bool Marked(EffectiveAccessDto? access) => FirstLaunchEndpoints
            .SessionClaims("user:1", new FirstLaunchResultDto { UserId = "1", Login = "secours" }, access, DateTimeOffset.UnixEpoch)
            .Any(c => c.Type == LocalAuthentication.BreakGlassClaim && c.Value == "1");
        Assert.Multiple(() =>
        {
            Assert.That(Marked(new EffectiveAccessDto { PrincipalId = "user:1", BreakGlass = true }), Is.True);
            Assert.That(Marked(null), Is.True, "droits non lus : durée la plus courte");
            Assert.That(Marked(new EffectiveAccessDto { PrincipalId = "user:1" }), Is.False);
        });
    }

    [Test]
    public void StoreCertificate_WhenTheCodeIsNotYetAccepted_ShouldNotWriteTheServedFiles()
    {
        var (form, uploads) = Form();

        var pending = InstallationStepRules.StoreCertificate(form, uploads, Configuration(), NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(pending, Is.Not.Null);
            Assert.That(File.Exists(Path.Combine(_Directory, InstallationStepRules.ProvidedCertificate)), Is.False, "fourni.pfx seulement après le code accepté");
            Assert.That(File.Exists(Path.Combine(_Directory, InstallationStepRules.ProvidedPassword)), Is.False);
        });
    }

    [Test]
    public void DiscardCertificate_WhenTheInstallationIsRefused_ShouldLeaveNothingInTheFolder()
    {
        var (form, uploads) = Form();
        var pending = InstallationStepRules.StoreCertificate(form, uploads, Configuration(), NullLogger.Instance)!;

        InstallationStepRules.DiscardCertificate(pending, NullLogger.Instance);

        Assert.That(Directory.GetFiles(_Directory), Is.Empty);
    }

    [Test]
    public void CommitCertificate_WhenTheInstallationIsAccepted_ShouldServeBothFilesReadableByTheOwnerOnly()
    {
        var (form, uploads) = Form();
        var pending = InstallationStepRules.StoreCertificate(form, uploads, Configuration(), NullLogger.Instance)!;

        var committed = InstallationStepRules.CommitCertificate(pending, NullLogger.Instance);

        var pfx = Path.Combine(_Directory, InstallationStepRules.ProvidedCertificate);
        var password = Path.Combine(_Directory, InstallationStepRules.ProvidedPassword);
        Assert.Multiple(() =>
        {
            Assert.That(committed, Is.True);
            Assert.That(File.ReadAllBytes(pfx), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(File.ReadAllText(password), Is.EqualTo("mot-de-passe-du-pfx"));
            Assert.That(Directory.GetFiles(_Directory).Select(Path.GetFileName), Is.EquivalentTo(new[] { InstallationStepRules.ProvidedCertificate, InstallationStepRules.ProvidedPassword }),
                "plus de fichier d'attente");
            if (!OperatingSystem.IsWindows())
            {
                Assert.That(File.GetUnixFileMode(pfx), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                Assert.That(File.GetUnixFileMode(password), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            }
        });
    }

    [Test]
    public void Keeps_WhenAFileOrASecretIsPosted_ShouldAskForTheCodeFirst()
    {
        static FormCollection Posted(string field, string value) => new(new Dictionary<string, StringValues> { [field] = value, ["step"] = "Summary" });
        var file = new FormFileCollection { new FormFile(new MemoryStream([1]), 0, 1, "certFile", "a.pfx") };

        Assert.Multiple(() =>
        {
            Assert.That(InstallationStepRules.Keeps(new FormCollection(new Dictionary<string, StringValues> { ["step"] = "Address" }, file)), Is.True, "fichier");
            Assert.That(InstallationStepRules.Keeps(Posted("secret", "s")), Is.True);
            Assert.That(InstallationStepRules.Keeps(Posted("dirPwd", "s")), Is.True);
            Assert.That(InstallationStepRules.Keeps(Posted("pw", "s")), Is.True);
            Assert.That(InstallationStepRules.Keeps(Posted("name", "wilco")), Is.False, "un champ ordinaire n'est pas gardé");
        });
    }

    [Test]
    public async Task ReadUploadsAsync_WhenTheStoreIsFull_ShouldSayItOnTheScreen()
    {
        var uploads = new InstallationUploads(TimeProvider.System);
        var kept = 0;
        while (uploads.PutText("x") is not null)
            kept++;

        var posted = new FormCollection(new Dictionary<string, StringValues> { ["secret"] = "secret-du-client" });
        var form = await InstallationStepRules.ReadUploadsAsync(new FirstLaunchForm(), posted, uploads, TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.GreaterThan(0));
            Assert.That(form.Error("signIn"), Is.EqualTo(Messages.FirstLaunch_StoreFull));
        });
    }
}
