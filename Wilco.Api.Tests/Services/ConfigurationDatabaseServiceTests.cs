using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Full database: automatic backup before the replacement, put back if the restore or the migrations fail.</summary>
[TestFixture]
public sealed class ConfigurationDatabaseServiceTests
{
    // Previous database: a secret in clear text in it, which must never end up as is on disk.
    private static readonly byte[] _Before = System.Text.Encoding.UTF8.GetBytes("token_secret=S3cr3t-du-jeton");
    private readonly EncryptionService _Encryption = new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Encryption:MasterKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) })
        .Build());
    private static readonly byte[] _Incoming = [2, 2, 2];

    /// <summary>Changes asked on the restored database: with the file, never with the backup put back.</summary>
    private static readonly Func<WilcoDbContext, CancellationToken, Task> _Hold = (_, _) => Task.CompletedTask;
    private string _Folder = "";

    [SetUp]
    public void SetUp() => _Folder = Directory.CreateTempSubdirectory("wilco-sauvegardes-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Folder, recursive: true);

    private string Backups => Path.Combine(_Folder, "sauvegardes");

    private ConfigurationDatabaseService Service(IDatabaseEngine engine, int kept = 3, int days = 30)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ConfigurationTransferSettings.BackupsKept).Returns(kept);
        settings.GetInteger(ConfigurationTransferSettings.BackupsDays).Returns(days);
        return new ConfigurationDatabaseService(engine, _Encryption, settings, Options.Create(new WilcoOptions { DataDirectory = _Folder }), TimeProvider.System,
            NullLogger<ConfigurationDatabaseService>.Instance);
    }

    private static IDatabaseEngine Engine()
    {
        var engine = Substitute.For<IDatabaseEngine>();
        engine.DumpAsync(Arg.Any<CancellationToken>()).Returns(_Before);
        return engine;
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("ReplaceAsync_WhenTheBackupIsWritten_ShouldHoldNoSecretInClearAndBeRestoredFromTheDisk", ReplaceAsync_WhenTheBackupIsWritten_ShouldHoldNoSecretInClearAndBeRestoredFromTheDisk),
            ("ReplaceAsync_WhenEverythingSucceeds_ShouldBackUpFirstThenRestoreAndMigrate", ReplaceAsync_WhenEverythingSucceeds_ShouldBackUpFirstThenRestoreAndMigrate),
            ("Purge_WhenMoreBackupsThanKept_ShouldDeleteTheOldestAndThoseTooOld", () => { Purge_WhenMoreBackupsThanKept_ShouldDeleteTheOldestAndThoseTooOld(); return Task.CompletedTask; }),
            ("ReplaceAsync_WhenImportFails_ShouldPutThePreviousDatabaseBack", ReplaceAsync_WhenImportFails_ShouldPutThePreviousDatabaseBack),
            ("ReplaceAsync_WhenMigrationsFail_ShouldPutThePreviousDatabaseBack", ReplaceAsync_WhenMigrationsFail_ShouldPutThePreviousDatabaseBack));

        async Task ReplaceAsync_WhenTheBackupIsWritten_ShouldHoldNoSecretInClearAndBeRestoredFromTheDisk()
        {
            var engine = Engine();
            byte[]? restored = null;
            engine.RestoreAsync(Arg.Any<byte[]>(), Arg.Any<Func<WilcoDbContext, CancellationToken, Task>?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var dump = call.Arg<byte[]>();
                if (ReferenceEquals(dump, _Incoming))
                    return Task.FromException(new InvalidOperationException("restauration : erreur"));
                restored = dump;
                return Task.CompletedTask;
            });

            await Assert.ThrowsAsync<ApiException>(() => Service(engine).ReplaceAsync(_Incoming, _Hold, CancellationToken.None));

            var onDisk = File.ReadAllBytes(Directory.GetFiles(Backups).Single());
            Assert.Multiple(() =>
            {
                Assert.That(System.Text.Encoding.UTF8.GetString(onDisk), Does.Not.Contain("S3cr3t"), "aucun secret en clair sur le disque");
                Assert.That(restored, Is.EqualTo(_Before), "remise : relue et déchiffrée");
                Assert.That(restored, Is.Not.SameAs(_Before), "remise depuis le fichier, pas depuis la mémoire");
            });
        }

        async Task ReplaceAsync_WhenEverythingSucceeds_ShouldBackUpFirstThenRestoreAndMigrate()
        {
            var engine = Engine();

            var backup = await Service(engine).ReplaceAsync(_Incoming, _Hold, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(backup, Does.StartWith("pre-import-").And.EndWith(".dump.enc"));
                Assert.That(_Encryption.DecryptBytes(File.ReadAllBytes(Path.Combine(Backups, backup))), Is.EqualTo(_Before), "la base d'avant, sauvegardée");
                if (!OperatingSystem.IsWindows())
                    Assert.That(File.GetUnixFileMode(Path.Combine(Backups, backup)), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite), "lisible du seul service");
            });
            Received.InOrder(() =>
            {
                engine.DumpAsync(Arg.Any<CancellationToken>());
                engine.RestoreAsync(_Incoming, _Hold, Arg.Any<CancellationToken>());
                engine.MigrateAsync(Arg.Any<CancellationToken>());
            });
            await engine.DidNotReceive().RestoreAsync(_Before, Arg.Any<Func<WilcoDbContext, CancellationToken, Task>?>(), Arg.Any<CancellationToken>());
        }

        void Purge_WhenMoreBackupsThanKept_ShouldDeleteTheOldestAndThoseTooOld()
        {
            Directory.CreateDirectory(Backups);
            var now = DateTime.UtcNow;
            string[] names = ["pre-import-a.dump", "pre-import-b.dump", "pre-import-c.dump", "pre-import-d.dump", "pre-import-vieux.dump", "autre.dump"];
            int[] ages = [1, 2, 3, 4, 0, 400];
            for (var i = 0; i < names.Length; i++)
            {
                var path = Path.Combine(Backups, names[i]);
                File.WriteAllBytes(path, [0]);
                File.SetLastWriteTimeUtc(path, names[i] == "pre-import-vieux.dump" ? now.AddDays(-31) : now.AddDays(-ages[i]));
            }

            Service(Engine()).Purge();

            Assert.That(Directory.GetFiles(Backups).Select(Path.GetFileName).Order(),
                Is.EqualTo(new[] { "autre.dump", "pre-import-a.dump", "pre-import-b.dump", "pre-import-c.dump" }), "3 gardées, 30 jours ; les autres fichiers ne sont pas touchés");
        }

        async Task ReplaceAsync_WhenImportFails_ShouldPutThePreviousDatabaseBack()
        {
            var engine = Engine();
            engine.RestoreAsync(_Incoming, _Hold, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("restauration : erreur"));

            var error = await Assert.ThrowsAsync<ApiException>(() => Service(engine).ReplaceAsync(_Incoming, _Hold, CancellationToken.None));

            Assert.That(error!.Message, Is.EqualTo(global::Entities.Resources.Messages.Configuration_DatabaseFailed));
            await engine.Received(1).RestoreAsync(Arg.Is<byte[]>(b => b.SequenceEqual(_Before)), null, Arg.Any<CancellationToken>());
        }

        async Task ReplaceAsync_WhenMigrationsFail_ShouldPutThePreviousDatabaseBack()
        {
            var engine = Engine();
            engine.MigrateAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("migration")), Task.CompletedTask);

            await Assert.ThrowsAsync<ApiException>(() => Service(engine).ReplaceAsync(_Incoming, _Hold, CancellationToken.None));

            await engine.Received(1).RestoreAsync(Arg.Is<byte[]>(b => b.SequenceEqual(_Before)), null, Arg.Any<CancellationToken>());
        }
    }
}
