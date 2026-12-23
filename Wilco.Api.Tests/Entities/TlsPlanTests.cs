extern alias WilcoWeb;

using System.Security.Cryptography.X509Certificates;
using Entities.Services;
using TlsCertificateProvider = WilcoWeb::Wilco.Services.TlsCertificateProvider;

namespace Wilco.Api.Tests.Entities;

/// <summary>HTTPS of the interface: mode, names, renewal, fingerprint, and self-signed certificate of the volume.</summary>
[TestFixture]
public sealed class TlsPlanTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GetOrCreate_WhenVolumeEmptyThenReused_ShouldCreateOnceWithPrivateFiles", GetOrCreate_WhenVolumeEmptyThenReused_ShouldCreateOnceWithPrivateFiles),
            ("LoadFile_WhenPemCertificateAndKey_ShouldLoadWithPrivateKey", LoadFile_WhenPemCertificateAndKey_ShouldLoadWithPrivateKey),
            ("GetOrCreate_WhenNamesChange_ShouldRecreate", GetOrCreate_WhenNamesChange_ShouldRecreate),
            ("GetOrCreate_WhenOnlyDefaultNames_ShouldKeepExisting", GetOrCreate_WhenOnlyDefaultNames_ShouldKeepExisting),
            ("NamesAtStartup_WhenDefaultNames_ShouldKeepCurrent", NamesAtStartup_WhenDefaultNames_ShouldKeepCurrent),
            ("NamesAtStartup_WhenRealNames_ShouldUseThem", NamesAtStartup_WhenRealNames_ShouldUseThem),
            ("NamesAtStartup_WhenNoCurrentNames_ShouldUseWanted", NamesAtStartup_WhenNoCurrentNames_ShouldUseWanted),
            ("Names_WhenNamesAndPublicUrlGiven_ShouldMergeNormalizeAndAddLocalhost", Names_WhenNamesAndPublicUrlGiven_ShouldMergeNormalizeAndAddLocalhost),
            ("ParseMode_WhenValueGiven_ShouldReturnMode (null, false, TlsMode.Auto)", () => ParseMode_WhenValueGiven_ShouldReturnMode(null, false, TlsMode.Auto)),
            ("""ParseMode_WhenValueGiven_ShouldReturnMode ("", false, TlsMode.Auto)""", () => ParseMode_WhenValueGiven_ShouldReturnMode("", false, TlsMode.Auto)),
            ("ParseMode_WhenValueGiven_ShouldReturnMode (null, true, TlsMode.Off)", () => ParseMode_WhenValueGiven_ShouldReturnMode(null, true, TlsMode.Off)),
            ("""ParseMode_WhenValueGiven_ShouldReturnMode (" FILE ", false, TlsMode.File)""", () => ParseMode_WhenValueGiven_ShouldReturnMode(" FILE ", false, TlsMode.File)),
            ("""ParseMode_WhenValueGiven_ShouldReturnMode ("off", false, TlsMode.Off)""", () => ParseMode_WhenValueGiven_ShouldReturnMode("off", false, TlsMode.Off)),
            ("""ParseMode_WhenValueGiven_ShouldReturnMode ("auto", true, TlsMode.Auto)""", () => ParseMode_WhenValueGiven_ShouldReturnMode("auto", true, TlsMode.Auto)),
            ("Names_WhenNothingGiven_ShouldKeepLocalhost", Names_WhenNothingGiven_ShouldKeepLocalhost),
            ("RenewalNames_WhenValidAndSameNames_ShouldKeepExisting", RenewalNames_WhenValidAndSameNames_ShouldKeepExisting),
            ("RenewalNames_WhenExpiringWithin30Days_ShouldRenew", RenewalNames_WhenExpiringWithin30Days_ShouldRenew),
            ("RenewalNames_WhenNamesChanged_ShouldRenewForWantedNames", RenewalNames_WhenNamesChanged_ShouldRenewForWantedNames),
            ("RenewalNames_WhenDefaultNamesAndRealCertificate_ShouldKeepExisting", RenewalNames_WhenDefaultNamesAndRealCertificate_ShouldKeepExisting),
            ("RenewalNames_WhenWantedNamesCovered_ShouldKeepExisting", RenewalNames_WhenWantedNamesCovered_ShouldKeepExisting),
            ("RenewalNames_WhenExpiringWithDefaultNames_ShouldKeepCurrentNames", RenewalNames_WhenExpiringWithDefaultNames_ShouldKeepCurrentNames),
            ("UseHsts_WhenMode_ShouldSkipSelfSigned (TlsMode.Auto, false)", () => UseHsts_WhenMode_ShouldSkipSelfSigned(TlsMode.Auto, false)),
            ("UseHsts_WhenMode_ShouldSkipSelfSigned (TlsMode.File, true)", () => UseHsts_WhenMode_ShouldSkipSelfSigned(TlsMode.File, true)),
            ("UseHsts_WhenMode_ShouldSkipSelfSigned (TlsMode.Off, true)", () => UseHsts_WhenMode_ShouldSkipSelfSigned(TlsMode.Off, true)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/api/vms", false, true)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/api/vms", false, true)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/API", false, true)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/API", false, true)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/mcp", false, true)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/mcp", false, true)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/", true, true)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/", true, true)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/health/live", true, false)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/health/live", true, false)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/", false, false)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/", false, false)),
            ("""RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth ("/apiary", false, false)""", () => RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth("/apiary", false, false)),
            ("FormatFingerprint_WhenBytes_ShouldUseUpperHexWithColons", FormatFingerprint_WhenBytes_ShouldUseUpperHexWithColons),
            ("ParseMode_WhenValueUnknown_ShouldThrow", ParseMode_WhenValueUnknown_ShouldThrow));

        void GetOrCreate_WhenVolumeEmptyThenReused_ShouldCreateOnceWithPrivateFiles()
        {
            var directory = Directory.CreateTempSubdirectory("wilco-tls-").FullName;
            try
            {
                string[] names = ["192.0.2.10", "localhost", "wilco.example.com"];
                var provider = new TlsCertificateProvider(directory, null, TimeProvider.System);
                var (first, created) = provider.GetOrCreate(names);
                var (second, createdAgain) = provider.GetOrCreate(names);
                var file = Path.Combine(directory, TlsCertificateProvider.CertificateFile);
                Assert.Multiple(() =>
                {
                    Assert.That(created, Is.True);
                    Assert.That(createdAgain, Is.False);
                    Assert.That(second.Thumbprint, Is.EqualTo(first.Thumbprint));
                    Assert.That(first.HasPrivateKey, Is.True);
                    Assert.That(TlsCertificateProvider.NamesOf(first), Is.EquivalentTo(names));
                    Assert.That((first.NotAfter.ToUniversalTime() - first.NotBefore.ToUniversalTime()).TotalDays, Is.LessThanOrEqualTo(825));
                    Assert.That(TlsCertificateProvider.Fingerprint(first), Has.Length.EqualTo(95));
                    if (!OperatingSystem.IsWindows())
                        Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                });
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        void LoadFile_WhenPemCertificateAndKey_ShouldLoadWithPrivateKey()
        {
            var directory = Directory.CreateTempSubdirectory("wilco-tls-").FullName;
            try
            {
                using var source = TlsCertificateProvider.Create(["wilco.example.com"], _Now);
                var certificatePath = Path.Combine(directory, "cert.pem");
                var keyPath = Path.Combine(directory, "key.pem");
                File.WriteAllText(certificatePath, source.ExportCertificatePem());
                File.WriteAllText(keyPath, source.GetECDsaPrivateKey()!.ExportPkcs8PrivateKeyPem());
                using var loaded = TlsCertificateProvider.LoadFile(certificatePath, keyPath, null);
                Assert.Multiple(() =>
                {
                    Assert.That(loaded.Thumbprint, Is.EqualTo(source.Thumbprint));
                    Assert.That(loaded.HasPrivateKey, Is.True);
                });
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        void GetOrCreate_WhenNamesChange_ShouldRecreate()
        {
            var directory = Directory.CreateTempSubdirectory("wilco-tls-").FullName;
            try
            {
                var provider = new TlsCertificateProvider(directory, "secret", TimeProvider.System);
                var (first, _) = provider.GetOrCreate(["localhost"]);
                var (second, created) = provider.GetOrCreate(["localhost", "wilco.example.com"]);
                Assert.Multiple(() =>
                {
                    Assert.That(created, Is.True);
                    Assert.That(second.Thumbprint, Is.Not.EqualTo(first.Thumbprint));
                });
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        void GetOrCreate_WhenOnlyDefaultNames_ShouldKeepExisting()
        {
            var directory = Directory.CreateTempSubdirectory("wilco-tls-").FullName;
            try
            {
                var provider = new TlsCertificateProvider(directory, "secret", TimeProvider.System);
                var (first, _) = provider.GetOrCreate(["localhost", "wilco.example.com"]);
                var (second, created) = provider.GetOrCreate(["localhost"]);
                Assert.Multiple(() =>
                {
                    Assert.That(created, Is.False);
                    Assert.That(second.Thumbprint, Is.EqualTo(first.Thumbprint));
                });
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        void NamesAtStartup_WhenDefaultNames_ShouldKeepCurrent() =>
            Assert.That(TlsPlan.NamesAtStartup(["localhost", "wilco.example.com"], ["LOCALHOST"]), Is.EqualTo(new[] { "localhost", "wilco.example.com" }));

        void NamesAtStartup_WhenRealNames_ShouldUseThem() =>
            Assert.That(TlsPlan.NamesAtStartup(["localhost", "ancien.example.com"], ["localhost", "wilco.example.com"]), Is.EqualTo(new[] { "localhost", "wilco.example.com" }));

        void NamesAtStartup_WhenNoCurrentNames_ShouldUseWanted() =>
            Assert.That(TlsPlan.NamesAtStartup([], ["localhost"]), Is.EqualTo(new[] { "localhost" }));

        void Names_WhenNamesAndPublicUrlGiven_ShouldMergeNormalizeAndAddLocalhost() =>
            Assert.That(TlsPlan.Names("Wilco.Example.com, 192.168.1.20;wilco.example.com  2001:db8:0::1", "https://wilco.example.com:8443/"),
                Is.EqualTo(new[] { "192.168.1.20", "2001:db8::1", "localhost", "wilco.example.com" }));

        void ParseMode_WhenValueGiven_ShouldReturnMode(string? value, bool isDevelopment, TlsMode expected) =>
            Assert.That(TlsPlan.ParseMode(value, isDevelopment), Is.EqualTo(expected));

        void Names_WhenNothingGiven_ShouldKeepLocalhost() =>
            Assert.That(TlsPlan.Names(null, "pas une adresse"), Is.EqualTo(new[] { "localhost" }));

        void RenewalNames_WhenValidAndSameNames_ShouldKeepExisting() =>
            Assert.That(TlsPlan.RenewalNames(_Now.AddDays(31), ["LOCALHOST", "10.0.0.1"], ["10.0.0.1", "localhost"], _Now), Is.Null);

        void RenewalNames_WhenExpiringWithin30Days_ShouldRenew() =>
            Assert.That(TlsPlan.RenewalNames(_Now.AddDays(29), ["localhost"], ["localhost"], _Now), Is.EqualTo(new[] { "localhost" }));

        void RenewalNames_WhenNamesChanged_ShouldRenewForWantedNames() =>
            Assert.That(TlsPlan.RenewalNames(_Now.AddDays(400), ["localhost"], ["localhost", "wilco.example.com"], _Now),
                Is.EqualTo(new[] { "localhost", "wilco.example.com" }));

        // First start of the new installation, names not yet taken over (localhost only): the fingerprint does not change.
        void RenewalNames_WhenDefaultNamesAndRealCertificate_ShouldKeepExisting() =>
            Assert.That(TlsPlan.RenewalNames(_Now.AddDays(400), ["localhost", "wilco.example.com", "10.0.0.1"], ["localhost"], _Now), Is.Null);

        void RenewalNames_WhenWantedNamesCovered_ShouldKeepExisting() =>
            Assert.That(TlsPlan.RenewalNames(_Now.AddDays(400), ["localhost", "wilco.example.com", "10.0.0.1"], ["Wilco.Example.com.", "localhost"], _Now),
                Is.Null);

        void RenewalNames_WhenExpiringWithDefaultNames_ShouldKeepCurrentNames() =>
            Assert.That(TlsPlan.RenewalNames(_Now.AddDays(10), ["wilco.example.com", "localhost"], ["localhost"], _Now),
                Is.EqualTo(new[] { "wilco.example.com", "localhost" }));

        void UseHsts_WhenMode_ShouldSkipSelfSigned(TlsMode mode, bool expected) =>
            Assert.That(TlsPlan.UseHsts(mode), Is.EqualTo(expected));

        void RefusesPlainHttp_WhenApiMcpOrToken_ShouldRefuseExceptHealth(string path, bool token, bool expected) =>
            Assert.That(TlsPlan.RefusesPlainHttp(path, token), Is.EqualTo(expected));

        void FormatFingerprint_WhenBytes_ShouldUseUpperHexWithColons() =>
            Assert.That(TlsPlan.FormatFingerprint([0x0a, 0xff, 0x10]), Is.EqualTo("0A:FF:10"));

        void ParseMode_WhenValueUnknown_ShouldThrow() =>
            Assert.Throws<InvalidOperationException>(() => TlsPlan.ParseMode("https", false));
    }
}
