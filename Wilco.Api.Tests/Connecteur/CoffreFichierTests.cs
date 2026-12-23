using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Vault of the zone secrets: encrypted at rest, local key 0400, nothing in clear.</summary>
[TestFixture]
public sealed class CoffreFichierTests
{
    private const string Secret = "8f1d2c3b-aaaa-bbbb-cccc-0123456789ab";
    private string _Dossier = null!;
    private JournalCapture _Journal = null!;

    [SetUp]
    public void SetUp()
    {
        _Dossier = Path.Combine(Path.GetTempPath(), "wilco-coffre-" + Guid.NewGuid().ToString("N"));
        _Journal = new JournalCapture();
    }

    [TearDown]
    public void TearDown()
    {
        if (!Directory.Exists(_Dossier))
            return;
        foreach (var fichier in Directory.GetFiles(_Dossier))
            File.SetAttributes(fichier, FileAttributes.Normal);
        Directory.Delete(_Dossier, recursive: true);
    }

    [Test]
    public void Ecrire_WhenReadByANewInstance_ShouldReturnSameSecretForEachKind()
    {
        var coffre = new CoffreFichier(_Dossier, _Journal);
        coffre.Ecrire(CleSecret.DuPointAcces("dc1"), Secret);
        coffre.Ecrire(CleSecret.DeLaPersonne("dc1", "alice@example.com", "wilco"), "personne");
        coffre.Ecrire(CleSecret.DuProvisionnement("dc1"), "provision");

        var relu = new CoffreFichier(_Dossier, _Journal);

        Assert.Multiple(() =>
        {
            Assert.That(relu.Lire(CleSecret.DuPointAcces("dc1")), Is.EqualTo(Secret));
            Assert.That(relu.Lire(CleSecret.DeLaPersonne("dc1", "alice@example.com", "wilco")), Is.EqualTo("personne"));
            Assert.That(relu.Lire(CleSecret.DeLaPersonne("dc1", "alice@example.com", "auto")), Is.Null);
            Assert.That(relu.Lire(CleSecret.DuProvisionnement("dc1")), Is.EqualTo("provision"));
            Assert.That(relu.Lire(CleSecret.DuPointAcces("dc2")), Is.Null);
        });
    }

    [Test]
    public void Ecrire_WhenSaved_ShouldNeverLeaveTheSecretInClearOnDiskInLogsOrToString()
    {
        var coffre = new CoffreFichier(_Dossier, _Journal);
        coffre.Ecrire(CleSecret.DuPointAcces("dc1"), Secret);
        coffre.Effacer(CleSecret.DuPointAcces("dc1"));
        coffre.Ecrire(CleSecret.DuPointAcces("dc1"), Secret);

        var disque = string.Concat(Directory.GetFiles(_Dossier).Select(f => Encoding.Latin1.GetString(File.ReadAllBytes(f))));
        Assert.Multiple(() =>
        {
            Assert.That(disque, Does.Not.Contain(Secret));
            Assert.That(disque, Does.Not.Contain("dc1"), "même les noms des clés sont chiffrés");
            Assert.That(coffre.ToString(), Does.Not.Contain(Secret));
            Assert.That(CleSecret.DuPointAcces("dc1").ToString(), Does.Not.Contain(Secret));
            Assert.That(_Journal.Lignes, Is.Not.Empty);
            Assert.That(_Journal.Lignes, Has.None.Contains(Secret));
        });
    }

    [Test]
    public void Ecrire_WhenFirstUsedOnUnix_ShouldCreateKeyReadableByOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Droits Unix seulement.");
            return;
        }

        new CoffreFichier(_Dossier, _Journal).Ecrire(CleSecret.DuPointAcces("dc1"), Secret);
        var modeCle = File.GetUnixFileMode(Path.Combine(_Dossier, CoffreFichier.NomCle));
        var modeFichier = File.GetUnixFileMode(Path.Combine(_Dossier, CoffreFichier.NomFichier));

        Assert.Multiple(() =>
        {
            Assert.That(modeCle, Is.EqualTo(UnixFileMode.UserRead));
            Assert.That(modeFichier, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(new FileInfo(Path.Combine(_Dossier, CoffreFichier.NomCle)).Length, Is.EqualTo(32));
        });
    }

    [Test]
    public void Lire_WhenKeyIsMissingBeforeAnExistingVault_ShouldThrowAndNeverCreateANewKey()
    {
        new CoffreFichier(_Dossier, _Journal).Ecrire(CleSecret.DuPointAcces("dc1"), Secret);
        var cle = Path.Combine(_Dossier, CoffreFichier.NomCle);
        File.SetAttributes(cle, FileAttributes.Normal);
        File.Delete(cle);

        Assert.Multiple(() =>
        {
            Assert.That(() => new CoffreFichier(_Dossier, _Journal).Lire(CleSecret.DuPointAcces("dc1")), Throws.InvalidOperationException);
            Assert.That(File.Exists(cle), Is.False);
        });
    }

    [Test]
    public void Lire_WhenVaultFileWasAltered_ShouldThrowInsteadOfReturningEmpty()
    {
        new CoffreFichier(_Dossier, _Journal).Ecrire(CleSecret.DuPointAcces("dc1"), Secret);
        var fichier = Path.Combine(_Dossier, CoffreFichier.NomFichier);
        var octets = File.ReadAllBytes(fichier);
        octets[^1] ^= 0x01;
        File.WriteAllBytes(fichier, octets);

        Assert.That(() => new CoffreFichier(_Dossier, _Journal).Lire(CleSecret.DuPointAcces("dc1")), Throws.InstanceOf<CryptographicException>());
    }

    [Test]
    public void Effacer_WhenSecretRemoved_ShouldBeGoneForANewInstanceAndReturnFalseTheSecondTime()
    {
        var coffre = new CoffreFichier(_Dossier, _Journal);
        coffre.Ecrire(CleSecret.DuPointAcces("dc1"), Secret);

        var premier = coffre.Effacer(CleSecret.DuPointAcces("dc1"));
        var second = coffre.Effacer(CleSecret.DuPointAcces("dc1"));

        Assert.Multiple(() =>
        {
            Assert.That(premier, Is.True);
            Assert.That(second, Is.False);
            Assert.That(new CoffreFichier(_Dossier, _Journal).Lire(CleSecret.DuPointAcces("dc1")), Is.Null);
        });
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("a/b")]
    [TestCase("a\nb")]
    public void DuPointAcces_WhenIdentifierIsInvalid_ShouldThrow(string identifiant) =>
        Assert.That(() => CleSecret.DuPointAcces(identifiant), Throws.ArgumentException);

    [Test]
    public void Dechiffrer_WhenKeyIsWrong_ShouldThrow()
    {
        var contenu = CoffreFormat.Chiffrer(new Dictionary<string, string> { ["a"] = Secret }, RandomNumberGenerator.GetBytes(32));

        Assert.That(() => CoffreFormat.Dechiffrer(contenu, RandomNumberGenerator.GetBytes(32)), Throws.InstanceOf<CryptographicException>());
    }

    [Test]
    public void Chiffrer_WhenSameSecretsTwice_ShouldUseAFreshNonceAndRoundTrip()
    {
        var cle = RandomNumberGenerator.GetBytes(32);
        var secrets = new Dictionary<string, string> { ["a"] = Secret };

        var un = CoffreFormat.Chiffrer(secrets, cle);
        var deux = CoffreFormat.Chiffrer(secrets, cle);

        Assert.Multiple(() =>
        {
            Assert.That(un, Is.Not.EqualTo(deux));
            Assert.That(CoffreFormat.Dechiffrer(deux, cle), Is.EqualTo(secrets));
        });
    }

    private sealed class JournalCapture : ILogger
    {
        public List<string> Lignes { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lignes.Add(formatter(state, exception));
    }
}
