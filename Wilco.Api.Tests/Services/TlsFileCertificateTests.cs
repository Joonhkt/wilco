extern alias WilcoWeb;

using System.Security.Cryptography.X509Certificates;
using Entities.Services;
using Microsoft.Extensions.Configuration;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>HTTPS "file": the provided certificate is reread when its file changes, without restart.</summary>
[TestFixture]
public sealed class TlsFileCertificateTests
{
    private string _Directory = null!;

    [SetUp]
    public void SetUp() => _Directory = Directory.CreateTempSubdirectory("wilco-tls-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Directory, true);

    private static void Write(string path, string name, DateTime at)
    {
        using var certificate = TlsCertificateProvider.Create([name], DateTimeOffset.UtcNow);
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12));
        File.SetLastWriteTimeUtc(path, at);
    }

    [Test]
    public void Current_WhenTheFileIsReplaced_ShouldServeTheNewCertificate()
    {
        var path = Path.Combine(_Directory, "wilco.pfx");
        Write(path, "ancien.example", DateTime.UtcNow.AddHours(-1));
        var source = new TlsFileCertificate(path, null, null);
        var first = source.Current;
        var again = source.Current;

        Write(path, "nouveau.example", DateTime.UtcNow);
        var renewed = source.Current;

        Assert.Multiple(() =>
        {
            Assert.That(again, Is.SameAs(first), "fichier inchangé : rien relu");
            Assert.That(TlsCertificateProvider.NamesOf(renewed), Is.EqualTo(new[] { "nouveau.example" }));
        });
    }

    [Test]
    public void Current_WhenTheNewFileIsUnreadable_ShouldKeepThePreviousCertificate()
    {
        var path = Path.Combine(_Directory, "wilco.pfx");
        Write(path, "ancien.example", DateTime.UtcNow.AddHours(-1));
        var source = new TlsFileCertificate(path, null, null);
        var first = source.Current;

        File.WriteAllText(path, "écriture en cours");

        Assert.That(source.Current, Is.SameAs(first));
    }

    [Test]
    public void ProvidedSource_WhenTheWizardStoredTheFiles_ShouldServeThePfxWithItsPassword()
    {
        using var certificate = TlsCertificateProvider.Create(["fourni.example"], DateTimeOffset.UtcNow);
        File.WriteAllBytes(Path.Combine(_Directory, TlsCertificateProvider.ProvidedFile), certificate.Export(X509ContentType.Pfx, "S3cret!"));
        File.WriteAllText(Path.Combine(_Directory, TlsCertificateProvider.ProvidedPasswordFile), "S3cret!");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Tls:Directory"] = _Directory }).Build();

        var source = TlsCertificateProvider.FileSource(configuration);

        Assert.That(TlsCertificateProvider.NamesOf(source.Current), Is.EqualTo(new[] { "fourni.example" }));
    }

    [Test]
    public void ProvidedSource_WhenNothingWasStored_ShouldRefuseWithAClearMessage()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Tls:Directory"] = _Directory }).Build();

        Assert.That(() => TlsCertificateProvider.ProvidedSource(configuration), Throws.InvalidOperationException.With.Message.Contains("fourni.pfx"));
    }

    [Test]
    public void EnsureNames_WhenApiGivesDefaultNamesThenRealOnes_ShouldKeepTheServedCertificateUntilANameIsMissing()
    {
        using var served = TlsCertificateProvider.Create(["localhost", "wilco.example"], DateTimeOffset.UtcNow);
        var regenerated = new List<IReadOnlyList<string>>();
        var store = new WilcoCertificateStore(TlsMode.Auto, () => served, _Directory, null, names =>
        {
            regenerated.Add(names);
            return TlsCertificateProvider.Create(names, DateTimeOffset.UtcNow);
        });

        var withDefaults = store.EnsureNames(["localhost"], DateTimeOffset.UtcNow);
        var covered = store.EnsureNames(["wilco.example"], DateTimeOffset.UtcNow);
        var thumbprintKept = store.Current!.Thumbprint;
        var withNewName = store.EnsureNames(["wilco.example", "localhost", "nouveau.example"], DateTimeOffset.UtcNow);

        Assert.Multiple(() =>
        {
            Assert.That(withDefaults, Is.False, "noms par défaut (localhost seul) : certificat gardé");
            Assert.That(covered, Is.False, "noms déjà portés : certificat gardé");
            Assert.That(thumbprintKept, Is.EqualTo(served.Thumbprint));
            Assert.That(withNewName, Is.True, "nom réglé absent du certificat : refait");
            Assert.That(regenerated, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void Follow_WhenModeBecomesFileThenAuto_ShouldServeTheProvidedCertificateThenTheVolumeOne()
    {
        using var auto = TlsCertificateProvider.Create(["auto.example"], DateTimeOffset.UtcNow);
        using var provided = TlsCertificateProvider.Create(["fourni.example"], DateTimeOffset.UtcNow);
        var store = new WilcoCertificateStore(TlsMode.Auto, () => auto, _Directory, null);
        var changes = 0;
        store.Changed += () => changes++;

        store.Follow(TlsMode.File, () => provided);
        var served = store.Current;
        var modeInFile = store.Mode;
        store.Follow(TlsMode.Auto, null);

        Assert.Multiple(() =>
        {
            Assert.That(served, Is.SameAs(provided));
            Assert.That(modeInFile, Is.EqualTo(TlsMode.File));
            Assert.That(store.Mode, Is.EqualTo(TlsMode.Auto));
            Assert.That(store.Current, Is.SameAs(auto));
            Assert.That(changes, Is.EqualTo(2));
        });
    }
}
