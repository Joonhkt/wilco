using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Software recognized in a VM: system, what runs, engine of a port, exposed version, package carrying a software.</summary>
[TestFixture]
public sealed class SoftwareCatalogTests
{
    private const string Ubuntu =
        """
        hdr=443 Server: nginx/1.18.0 (Ubuntu)
        hdr=443 X-Powered-By: PHP/7.4.3
        hdr=8443 Server: nginx
        os=ubuntu|20.04|Ubuntu 20.04.6 LTS
        proc=nginx
        proc=php-fpm7.4
        proc=python3
        proc=mariadbd
        ver=nginx nginx version: nginx/1.18.0 (Ubuntu)
        ver=php PHP Warning:  Module "mysqli" is already loaded in Unknown on line 0
        ver=php PHP 7.4.3-4ubuntu2.22 (cli) (built: Jun  1 2024 15:44:23) ( NTS )
        ver=python3 Python 3.8.10
        ver=mysqld /usr/sbin/mysqld  Ver 10.3.39-MariaDB-0ubuntu0.20.04.2 for debian-linux-gnu on x86_64 (Ubuntu 20.04)
        wp=/var/www/boutique 6.2.2
        pkgs=dpkg
        pkg=base-files|11ubuntu5.8|base-files|11ubuntu5.8
        pkg=mariadb-server-10.3|1:10.3.39-0ubuntu0.20.04.2|mariadb-10.3|1:10.3.39-0ubuntu0.20.04.2
        pkg=nginx-core|1.18.0-0ubuntu1.4|nginx|1.18.0-0ubuntu1.4
        pkg=php7.4-cli|7.4.3-4ubuntu2.22|php7.4|7.4.3-4ubuntu2.22
        pkg=php7.4-fpm|7.4.3-4ubuntu2.22|php7.4|7.4.3-4ubuntu2.22
        """;

    private static readonly GuestListener[] _UbuntuPorts =
        [new(443, "0.0.0.0", "nginx"), new(80, "0.0.0.0", "nginx"), new(22, "0.0.0.0", "sshd"), new(3306, "127.0.0.1", "mariadbd")];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Detect_WhenWindowsWithIis_ShouldGiveTheSitesToIisAndDotnet", Detect_WhenWindowsWithIis_ShouldGiveTheSitesToIisAndDotnet),
            ("Detect_WhenUbuntuWebServer_ShouldKeepWhatRunsWithItsPortsAndPackage", Detect_WhenUbuntuWebServer_ShouldKeepWhatRunsWithItsPortsAndPackage),
            ("OnPort_WhenWebSite_ShouldNameTheServerThenTheLanguage", OnPort_WhenWebSite_ShouldNameTheServerThenTheLanguage),
            ("Exposed_WhenSoftware_ShouldKeepTheValuesThatNameIt", Exposed_WhenSoftware_ShouldKeepTheValuesThatNameIt),
            ("System_WhenOsRelease_ShouldGiveNameShortVersionCycleAndPackage", System_WhenOsRelease_ShouldGiveNameShortVersionCycleAndPackage),
            ("Detect_WhenSqlServerRegistryLine_ShouldGiveTheProductVersionAndServicePack", Detect_WhenSqlServerRegistryLine_ShouldGiveTheProductVersionAndServicePack),
            ("OnPort_WhenJavaServesItsOwnPort_ShouldNotPutItBehindTheSite", OnPort_WhenJavaServesItsOwnPort_ShouldNotPutItBehindTheSite),
            ("""System_WhenWindowsServer_ShouldGiveItsEndOfLifeCycle ("Microsoft Windows Server 2012 R2 Standard", "2012 R2", "2012-r2")""", () => System_WhenWindowsServer_ShouldGiveItsEndOfLifeCycle("Microsoft Windows Server 2012 R2 Standard", "2012 R2", "2012-r2")),
            ("""System_WhenWindowsServer_ShouldGiveItsEndOfLifeCycle ("Microsoft Windows Server 2022 Standard", "2022", "2022")""", () => System_WhenWindowsServer_ShouldGiveItsEndOfLifeCycle("Microsoft Windows Server 2022 Standard", "2022", "2022")),
            ("System_WhenOnlyTheAgentKnowsWindows_ShouldUseItsName", System_WhenOnlyTheAgentKnowsWindows_ShouldUseItsName),
            ("PackageOf_WhenNoPatternMatches_ShouldReturnNull", PackageOf_WhenNoPatternMatches_ShouldReturnNull));

        void Detect_WhenWindowsWithIis_ShouldGiveTheSitesToIisAndDotnet()
        {
            var read = SoftwareProbeParser.Parse(
                """
                os=windows|10.0.20348|Microsoft Windows Server 2022 Standard
                svc=W3SVC
                ver=iis 10.0
                ver=dotnet Microsoft.AspNetCore.App 6.0.25 [C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App]
                ver=dotnet Microsoft.NETCore.App 6.0.25 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]
                ver=dotnet Microsoft.NETCore.App 6.0.20 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]
                pkgs=windows
                """)!;

            var detected = SoftwareCatalog.Detect(read, [new GuestListener(80, "0.0.0.0", "System"), new GuestListener(3389, "0.0.0.0", "svchost.exe")]);

            Assert.Multiple(() =>
            {
                Assert.That(detected.Select(d => d.Label), Is.EquivalentTo(new[] { "IIS 10.0", ".NET 6.0.25" }), ".NET : son runtime le plus récent");
                Assert.That(detected.Single(d => d.Key == "iis").Ports, Is.EqualTo(new[] { 80 }), "http.sys (System) tient le port d'IIS");
                Assert.That(SoftwareCatalog.Engine(SoftwareCatalog.OnPort(80, detected, web: true)), Is.EqualTo("IIS 10.0 · .NET 6.0.25"));
            });
        }

        void Detect_WhenUbuntuWebServer_ShouldKeepWhatRunsWithItsPortsAndPackage()
        {
            var detected = SoftwareCatalog.Detect(SoftwareProbeParser.Parse(Ubuntu)!, _UbuntuPorts);

            Assert.Multiple(() =>
            {
                Assert.That(detected.Select(d => d.Label), Is.EquivalentTo(new[] { "nginx 1.18.0", "PHP 7.4.3", "MariaDB 10.3.39", "WordPress 6.2.2" }),
                    "python3 tourne sans servir : pas montré ; l'avertissement de PHP est sauté");
                Assert.That(detected.Single(d => d.Key == "nginx").Ports, Is.EqualTo(new[] { 443, 80 }));
                Assert.That(detected.Single(d => d.Key == "nginx").Package?.Name, Is.EqualTo("nginx-core"));
                Assert.That(detected.Single(d => d.Key == "php").Package?.Name, Is.EqualTo("php7.4-fpm"), "motif php*-fpm avant php*-cli");
                Assert.That(detected.Single(d => d.Key == "mariadb").Package?.Name, Is.EqualTo("mariadb-server-10.3"));
                Assert.That(detected.Single(d => d.Key == "wordpress").Path, Is.EqualTo("/var/www/boutique"));
            });
        }

        void OnPort_WhenWebSite_ShouldNameTheServerThenTheLanguage()
        {
            var read = SoftwareProbeParser.Parse(Ubuntu)!;
            var detected = SoftwareCatalog.Detect(read, _UbuntuPorts);

            Assert.Multiple(() =>
            {
                Assert.That(SoftwareCatalog.Engine(SoftwareCatalog.OnPort(443, detected, web: true)), Is.EqualTo("nginx 1.18.0 · PHP 7.4.3"));
                Assert.That(SoftwareCatalog.Engine(SoftwareCatalog.OnPort(3306, detected, web: false)), Is.EqualTo("MariaDB 10.3.39"));
                Assert.That(SoftwareCatalog.Engine(SoftwareCatalog.OnPort(22, detected, web: false)), Is.Null);
                Assert.That(SoftwareCatalog.Exposed(443, read.Exposures), Is.EqualTo("nginx/1.18.0 (Ubuntu) · PHP/7.4.3"));
                Assert.That(SoftwareCatalog.Exposed(8443, read.Exposures), Is.Empty, "« Server: nginx » sans numéro : masquée");
            });
        }

        void Exposed_WhenSoftware_ShouldKeepTheValuesThatNameIt()
        {
            var read = SoftwareProbeParser.Parse(Ubuntu)!;
            var detected = SoftwareCatalog.Detect(read, _UbuntuPorts);

            Assert.Multiple(() =>
            {
                Assert.That(SoftwareCatalog.Exposed(detected.Single(d => d.Key == "nginx"), read.Exposures, servesWeb: true), Is.EqualTo("nginx/1.18.0 (Ubuntu)"));
                Assert.That(SoftwareCatalog.Exposed(detected.Single(d => d.Key == "php"), read.Exposures, servesWeb: true), Is.EqualTo("PHP/7.4.3"));
                Assert.That(SoftwareCatalog.Exposed(detected.Single(d => d.Key == "wordpress"), read.Exposures, servesWeb: true), Is.Empty, "pas de balise generator : masquée");
                Assert.That(SoftwareCatalog.Exposed(detected.Single(d => d.Key == "mariadb"), read.Exposures, servesWeb: true), Is.Null, "pas un service web");
                Assert.That(SoftwareCatalog.Exposed(detected.Single(d => d.Key == "nginx"), read.Exposures, servesWeb: false), Is.Null);
            });
        }

        void System_WhenOsRelease_ShouldGiveNameShortVersionCycleAndPackage()
        {
            var read = SoftwareProbeParser.Parse(Ubuntu)!;

            var ubuntu = SoftwareCatalog.System(read.Os, null, read.Packages)!.Value;
            var debian = SoftwareCatalog.System(new GuestOsRelease("debian", "12", "Debian GNU/Linux 12 (bookworm)"), null, [])!.Value;

            Assert.Multiple(() =>
            {
                Assert.That((ubuntu.Known.Name, ubuntu.Version, ubuntu.Cycle, ubuntu.Known.EndOfLife), Is.EqualTo(("Ubuntu", "20.04", "20.04", "ubuntu")));
                Assert.That(ubuntu.Package?.Name, Is.EqualTo("base-files"));
                Assert.That((debian.Version, debian.Cycle), Is.EqualTo(("12 (bookworm)", "12")));
                Assert.That(SoftwareCatalog.System(new GuestOsRelease("gentoo", "2.15", "Gentoo"), null, []), Is.Null);
            });
        }

        void Detect_WhenSqlServerRegistryLine_ShouldGiveTheProductVersionAndServicePack()
        {
            var read = SoftwareProbeParser.Parse("os=windows|6.3.9600|Microsoft Windows Server 2012 R2 Standard\nsvc=MSSQLSERVER\nver=mssql 12.3.6024.0|3|Standard Edition|MSSQLSERVER\n")!;

            var sql = SoftwareCatalog.Detect(read, []).Single();

            Assert.Multiple(() =>
            {
                Assert.That(sql.Version, Is.EqualTo("12.0.6024.0 SP3"));
                Assert.That(sql.Label, Is.EqualTo("SQL Server 2014 SP3"), "nom de vente");
                Assert.That(sql.Running, Is.True, "son service tourne");
                Assert.That(SoftwareCatalog.SqlServerRelease(sql.Version), Is.EqualTo("2014"));
            });
        }

        void OnPort_WhenJavaServesItsOwnPort_ShouldNotPutItBehindTheSite()
        {
            var read = SoftwareProbeParser.Parse(Ubuntu + "\nproc=java\nver=java openjdk version \"17.0.16\" 2025-07-15")!;
            var detected = SoftwareCatalog.Detect(read, [.. _UbuntuPorts, new GuestListener(8080, "0.0.0.0", "java")]);

            Assert.Multiple(() =>
            {
                Assert.That(SoftwareCatalog.Engine(SoftwareCatalog.OnPort(443, detected, web: true)), Is.EqualTo("nginx 1.18.0 · PHP 7.4.3"));
                Assert.That(SoftwareCatalog.Engine(SoftwareCatalog.OnPort(8080, detected, web: true)), Is.EqualTo("Java 17.0.16"), "Java sert son port lui-même");
            });
        }

        void System_WhenWindowsServer_ShouldGiveItsEndOfLifeCycle(string caption, string version, string cycle)
        {
            var system = SoftwareCatalog.System(new GuestOsRelease("windows", "6.3.9600", caption), null, [])!.Value;

            Assert.That((system.Known.Key, system.Version, system.Cycle), Is.EqualTo(("windows-server", version, cycle)));
        }

        void System_WhenOnlyTheAgentKnowsWindows_ShouldUseItsName() =>
            Assert.That(SoftwareCatalog.System(null, "Windows Server 2019 Datacenter", [])!.Value.Version, Is.EqualTo("2019"));

        void PackageOf_WhenNoPatternMatches_ShouldReturnNull() =>
            Assert.That(SoftwareCatalog.PackageOf(SoftwareCatalog.Redis, [new InstalledPackage("redis-tools", "5:7.0.15-1")]), Is.Null);
    }
}
