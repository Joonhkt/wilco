using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Software lines of "listen": system, programs, versions, headers, WordPress, dpkg, rpm, Windows packages.</summary>
[TestFixture]
public sealed class SoftwareProbeParserTests
{
    // Output on an Ubuntu 20.04 VM (ss and titles omitted: ignored by this reader).
    private const string Ubuntu =
        """
        LISTEN 0      511          0.0.0.0:443       0.0.0.0:*    users:(("nginx",pid=812,fd=8))
        title=443 Boutique
        gen=443 WordPress 6.2.2
        hdr=443 Server: nginx/1.18.0 (Ubuntu)
        hdr=443 X-Powered-By: PHP/7.4.3
        hdr=443 Content-Type: text/html
        os=ubuntu|20.04|Ubuntu 20.04.6 LTS
        proc=nginx
        proc=php-fpm7.4
        proc=sshd
        ver=nginx nginx version: nginx/1.18.0 (Ubuntu)
        ver=php PHP 7.4.3-4ubuntu2.22 (cli) (built: Jun  1 2024 15:44:23) ( NTS )
        wp=/var/www/boutique 6.2.2
        wp=relatif 6.2.2
        pkgs=dpkg
        pkg=php7.4-fpm|7.4.3-4ubuntu2.22|php7.4|7.4.3-4ubuntu2.22
        pkg=libssl1.1|1.1.1f-1ubuntu2.20|openssl|1.1.1f-1ubuntu2.20
        pkg=base-files|11ubuntu5.8||
        pkg=illisible
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenUbuntuOutput_ShouldReadEverySoftwareLine", Parse_WhenUbuntuOutput_ShouldReadEverySoftwareLine),
            ("Parse_WhenAlmaLinux9Output_ShouldReadTheSystemAndTheRpmPackages", Parse_WhenAlmaLinux9Output_ShouldReadTheSystemAndTheRpmPackages),
            ("Parse_WhenRpmRefusedInTheVm_ShouldKeepTheErrorAndTheSecurityContext", Parse_WhenRpmRefusedInTheVm_ShouldKeepTheErrorAndTheSecurityContext),
            ("Parse_WhenSelinuxModeIsRead_ShouldKeepEnforcing", Parse_WhenSelinuxModeIsRead_ShouldKeepEnforcing),
            ("Parse_WhenWindowsVersion24_ShouldReadTheExactBuildAndInstalledKbs", Parse_WhenWindowsVersion24_ShouldReadTheExactBuildAndInstalledKbs),
            ("Parse_WhenWindowsOutput_ShouldReadServicesAndRegistryPrograms", Parse_WhenWindowsOutput_ShouldReadServicesAndRegistryPrograms),
            ("Parse_WhenAlpineOutput_ShouldReadApkPackagesWithTheirOrigin", Parse_WhenAlpineOutput_ShouldReadApkPackagesWithTheirOrigin),
            ("Parse_WhenRpmLine_ShouldTakeTheSourceNameFromTheSrcRpm", Parse_WhenRpmLine_ShouldTakeTheSourceNameFromTheSrcRpm),
            ("Parse_WhenAPackageNamesAHugeSourceOrAForbiddenCharacter_ShouldKeepItStorable", Parse_WhenAPackageNamesAHugeSourceOrAForbiddenCharacter_ShouldKeepItStorable),
            ("Parse_WhenScriptBeforeVersion21_ShouldReturnNull (null)", () => Parse_WhenScriptBeforeVersion21_ShouldReturnNull(null)),
            ("""Parse_WhenScriptBeforeVersion21_ShouldReturnNull ("")""", () => Parse_WhenScriptBeforeVersion21_ShouldReturnNull("")),
            ("""Parse_WhenScriptBeforeVersion21_ShouldReturnNull ("LISTEN 0 128 0.0.0.0:22 0.0.0.0:* users:((\"sshd\",pid=801,fd=3))\ntitle=80 Accueil")""", () => Parse_WhenScriptBeforeVersion21_ShouldReturnNull("LISTEN 0 128 0.0.0.0:22 0.0.0.0:* users:((\"sshd\",pid=801,fd=3))\ntitle=80 Accueil")),
            ("""SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease ("openssl-3.0.7-27.el9.src.rpm", "openssl")""", () => SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease("openssl-3.0.7-27.el9.src.rpm", "openssl")),
            ("""SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease ("java-17-openjdk-17.0.16.0.8-2.el9.src.rpm", "java-17-openjdk")""", () => SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease("java-17-openjdk-17.0.16.0.8-2.el9.src.rpm", "java-17-openjdk")),
            ("""SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease ("nginx-1.20.1-22.el9_6.3.src.rpm", "nginx")""", () => SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease("nginx-1.20.1-22.el9_6.3.src.rpm", "nginx")));

        void Parse_WhenAPackageNamesAHugeSourceOrAForbiddenCharacter_ShouldKeepItStorable()
        {
            var huge = new string('a', 600);
            var read = SoftwareProbeParser.Parse($"pkgs=dpkg\npkg=a|1|{huge}|{huge}\npkg=b\0c|1\0|d\0e|2\0\n")!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Packages.Select(p => Math.Max(p.Source?.Length ?? 0, p.SourceVersion?.Length ?? 0)), Has.All.LessThanOrEqualTo(200));
                Assert.That(read.Packages.Select(p => $"{p.Name}{p.Version}{p.Source}{p.SourceVersion}"), Has.None.Matches<string>(t => t!.Contains('\0', StringComparison.Ordinal)));
                Assert.That(read.Packages, Has.Count.EqualTo(2));
            });
        }

        void Parse_WhenUbuntuOutput_ShouldReadEverySoftwareLine()
        {
            var read = SoftwareProbeParser.Parse(Ubuntu)!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Os, Is.EqualTo(new GuestOsRelease("ubuntu", "20.04", "Ubuntu 20.04.6 LTS")));
                Assert.That(read.Processes, Is.EquivalentTo(new[] { "nginx", "php-fpm7.4", "sshd" }));
                Assert.That(read.Versions.Select(v => v.Tool), Is.EqualTo(new[] { "nginx", "php" }));
                Assert.That(read.Exposures, Is.EqualTo(new[]
                {
                    new HttpExposure(443, "generator", "WordPress 6.2.2"), new HttpExposure(443, "Server", "nginx/1.18.0 (Ubuntu)"),
                    new HttpExposure(443, "X-Powered-By", "PHP/7.4.3")
                }), "en-têtes qui disent le moteur seulement");
                Assert.That(read.Sites, Is.EqualTo(new[] { new CmsSite("wordpress", "/var/www/boutique", "6.2.2") }), "chemin absolu seulement");
                Assert.That(read.Manager, Is.EqualTo("dpkg"));
                Assert.That(read.Packages.Select(p => p.Name), Is.EqualTo(new[] { "base-files", "libssl1.1", "php7.4-fpm" }), "rangés par nom, ligne illisible ignorée");
                Assert.That(read.Packages[1], Is.EqualTo(new InstalledPackage("libssl1.1", "1.1.1f-1ubuntu2.20", "openssl", "1.1.1f-1ubuntu2.20")));
                Assert.That(read.Packages[0].Source, Is.Null, "source vide : inconnue");
            });
        }

        void Parse_WhenAlmaLinux9Output_ShouldReadTheSystemAndTheRpmPackages()
        {
            var read = SoftwareProbeParser.Parse(Alma9)!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Os, Is.EqualTo(new GuestOsRelease("almalinux", "9.8", "AlmaLinux 9.8 (Olive Jaguar)")));
                Assert.That((read.Manager, read.Context, read.PackageError), Is.EqualTo(("rpm", "docker-default (enforce)", (string?)null)));
                Assert.That(read.Packages, Has.Count.EqualTo(10), "la clé GPG du dépôt n'est pas un paquet");
                Assert.That(read.Packages.Single(p => p.Name == "openssl-libs"), Is.EqualTo(new InstalledPackage("openssl-libs", "1:3.5.8-1.el9_8", "openssl", "1:3.5.8-1.el9_8")));
                Assert.That(read.Packages.Single(p => p.Name == "python3-libs").Source, Is.EqualTo("python3.9"));
                Assert.That(read.Packages.Single(p => p.Name == "tzdata").Version, Is.EqualTo("2026c-1.el9_8"), "sans époque : version-release seule");
            });
        }

        void Parse_WhenSelinuxModeIsRead_ShouldKeepEnforcing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SoftwareProbeParser.Parse("os=almalinux|9.8|AlmaLinux\nctx=system_u:system_r:virt_qemu_ga_t:s0\nenf=0\npkgs=rpm\n")!.Enforcing, Is.False);
                Assert.That(SoftwareProbeParser.Parse("os=almalinux|9.8|AlmaLinux\nenf=1\npkgs=rpm\n")!.Enforcing, Is.True);
                Assert.That(SoftwareProbeParser.Parse("os=almalinux|9.8|AlmaLinux\nenf=x\npkgs=rpm\n")!.Enforcing, Is.Null);
                Assert.That(SoftwareProbeParser.Parse("os=almalinux|9.8|AlmaLinux\npkgs=rpm\n")!.Enforcing, Is.Null);
            });
        }

        void Parse_WhenRpmRefusedInTheVm_ShouldKeepTheErrorAndTheSecurityContext()
        {
            // An AlmaLinux 9 where the QEMU agent is confined by SELinux: rpm answers with an error, no package.
            var read = SoftwareProbeParser.Parse(
                "os=almalinux|9.8|AlmaLinux 9.8 (Olive Jaguar)\nctx=system_u:system_r:virt_qemu_ga_t:s0\npkgs=rpm\n"
                + "pkgerr=rpm 1 error: Unable to open sqlite database /var/lib/rpm/rpmdb.sqlite: unable to open database file\n")!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Packages, Is.Empty);
                Assert.That(read.Context, Is.EqualTo("system_u:system_r:virt_qemu_ga_t:s0"));
                Assert.That(read.PackageError, Does.StartWith("rpm 1 error: Unable to open sqlite database"));
            });
        }

        void Parse_WhenWindowsVersion24_ShouldReadTheExactBuildAndInstalledKbs()
        {
            // HotFixID of Get-HotFix: "KB5041160", sometimes lowercase, "File 1" on old systems (set aside).
            var read = SoftwareProbeParser.Parse(
                "os=windows|10.0.20348|Microsoft Windows Server 2022 Standard\r\nwinver=20348|5622|21H2|Server|ServerStandard|Windows Server 2022 Standard|AMD64\r\n"
                + "kb=KB5122882\r\nkb=KB5012170\r\nkb=kb5041948\r\nkb=File 1\r\npkgs=windows\r\n")!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Windows, Is.EqualTo(new WindowsBuild(20348, 5622, "21H2", "Server", "ServerStandard", "Windows Server 2022 Standard", "AMD64")));
                Assert.That(read.Windows!.Shown, Is.EqualTo("20348.5622"));
                Assert.That(read.HotFixes, Is.EquivalentTo(new[] { "KB5122882", "KB5012170", "KB5041948" }));
            });
        }

        void Parse_WhenWindowsOutput_ShouldReadServicesAndRegistryPrograms()
        {
            var read = SoftwareProbeParser.Parse(
                "os=windows|10.0.20348|Microsoft Windows Server 2022 Standard\r\nsvc=W3SVC\r\nver=iis 10.0\r\nhdr=80 Server: Microsoft-IIS/10.0\r\npkgs=windows\r\npkg=7-Zip 23.01 (x64)|23.01||\r\n")!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Os!.Id, Is.EqualTo("windows"));
                Assert.That(read.Services, Is.EquivalentTo(new[] { "W3SVC" }));
                Assert.That(read.Versions.Single(), Is.EqualTo(new ProbeVersion("iis", "10.0")));
                Assert.That(read.Packages.Single(), Is.EqualTo(new InstalledPackage("7-Zip 23.01 (x64)", "23.01")));
            });
        }

        void Parse_WhenAlpineOutput_ShouldReadApkPackagesWithTheirOrigin()
        {
            // Real output of the probe in alpine:3.22 (excerpt).
            var read = SoftwareProbeParser.Parse(
                "os=alpine|3.22.7|Alpine Linux v3.22\npkgs=apk\npkg=libcrypto3|3.5.9-r0|openssl|3.5.9-r0\npkg=busybox-binsh|1.37.0-r20|busybox|1.37.0-r20\n")!;

            Assert.Multiple(() =>
            {
                Assert.That(read.Manager, Is.EqualTo("apk"));
                Assert.That(read.Packages[1], Is.EqualTo(new InstalledPackage("libcrypto3", "3.5.9-r0", "openssl", "3.5.9-r0")));
            });
        }

        void Parse_WhenRpmLine_ShouldTakeTheSourceNameFromTheSrcRpm()
        {
            var read = SoftwareProbeParser.Parse("pkgs=rpm\npkg=openssl-libs|1:3.2.2-6.el9_5.1|openssl-3.2.2-6.el9_5.1.src.rpm|\n")!;

            Assert.That(read.Packages.Single(), Is.EqualTo(new InstalledPackage("openssl-libs", "1:3.2.2-6.el9_5.1", "openssl", "1:3.2.2-6.el9_5.1")));
        }

        void Parse_WhenScriptBeforeVersion21_ShouldReturnNull(string? text) =>
            Assert.That(SoftwareProbeParser.Parse(text), Is.Null);

        void SourceRpmName_WhenSrcRpmFile_ShouldKeepTheNameBeforeVersionAndRelease(string file, string expected) =>
            Assert.That(SoftwareProbeParser.SourceRpmName(file), Is.EqualTo(expected));
    }

    // Real output of the probe in AlmaLinux 9.8 (almalinux:9 image under Docker, 22/10/2026: ctx is the AppArmor profile of the
    // container), excerpt: GPG key, epochs, .src.rpm.
    internal const string Alma9 =
        """
        os=almalinux|9.8|AlmaLinux 9.8 (Olive Jaguar)
        ctx=docker-default (enforce)
        ver=python3 Python 3.9.25
        pkgs=rpm
        pkg=gpg-pubkey|b86b3716-61e69f29|(none)|
        pkg=tzdata|2026c-1.el9_8|tzdata-2026c-1.el9_8.src.rpm|
        pkg=almalinux-release|9.8-1.el9|almalinux-release-9.8-1.el9.src.rpm|
        pkg=glibc-common|2.34-275.el9_8|glibc-2.34-275.el9_8.src.rpm|
        pkg=glibc|2.34-275.el9_8|glibc-2.34-275.el9_8.src.rpm|
        pkg=gdbm-libs|1:1.23-1.el9|gdbm-1.23-1.el9.src.rpm|
        pkg=openssl-libs|1:3.5.8-1.el9_8|openssl-3.5.8-1.el9_8.src.rpm|
        pkg=systemd-libs|252-67.el9_8.6.alma.1|systemd-252-67.el9_8.6.alma.1.src.rpm|
        pkg=python3-libs|3.9.25-7.el9_8.3|python3.9-3.9.25-7.el9_8.3.src.rpm|
        pkg=libcurl-minimal|7.76.1-40.el9_8.7|curl-7.76.1-40.el9_8.7.src.rpm|
        pkg=vim-minimal|2:8.2.2637-26.el9_8.21|vim-8.2.2637-26.el9_8.21.src.rpm|
        """;
}
