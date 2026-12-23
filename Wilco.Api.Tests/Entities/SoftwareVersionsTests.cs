using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Software versions: number extracted from the real answers of the tools, comparison, endoflife.date branch.</summary>
[TestFixture]
public sealed class SoftwareVersionsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Extract_WhenRealToolAnswer_ShouldReadTheServerVersion", Extract_WhenRealToolAnswer_ShouldReadTheServerVersion),
            ("InCycle_WhenVersionAndBranch_ShouldMatchTheLeadingComponents", InCycle_WhenVersionAndBranch_ShouldMatchTheLeadingComponents),
            ("DotnetRuntime_WhenListRuntimesLine_ShouldReadNameAndVersion", DotnetRuntime_WhenListRuntimesLine_ShouldReadNameAndVersion),
            ("Extract_WhenMysqlClientAnswer_ShouldNotTakeTheClientVersion", Extract_WhenMysqlClientAnswer_ShouldNotTakeTheClientVersion),
            ("""Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers ("1.18.0", "1.20", -1)""", () => Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers("1.18.0", "1.20", -1)),
            ("""Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers ("10.11", "10.3", 1)""", () => Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers("10.11", "10.3", 1)),
            ("""Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers ("2.4.3", "2.4.3.0", 0)""", () => Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers("2.4.3", "2.4.3.0", 0)),
            ("""Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers ("2.4.52", "2.4.58", -1)""", () => Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers("2.4.52", "2.4.58", -1)),
            ("""Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers (null, "1", -1)""", () => Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers(null, "1", -1)),
            ("""Prefix_WhenCountGiven_ShouldKeepTheFirstComponents ("7.4.3", 2, "7.4")""", () => Prefix_WhenCountGiven_ShouldKeepTheFirstComponents("7.4.3", 2, "7.4")),
            ("""Prefix_WhenCountGiven_ShouldKeepTheFirstComponents ("16.20.2", 1, "16")""", () => Prefix_WhenCountGiven_ShouldKeepTheFirstComponents("16.20.2", 1, "16")),
            ("""Prefix_WhenCountGiven_ShouldKeepTheFirstComponents ("1.8.0_392", 1, "8")""", () => Prefix_WhenCountGiven_ShouldKeepTheFirstComponents("1.8.0_392", 1, "8")),
            ("""Prefix_WhenCountGiven_ShouldKeepTheFirstComponents ("24.04", 2, "24.04")""", () => Prefix_WhenCountGiven_ShouldKeepTheFirstComponents("24.04", 2, "24.04")));

        void Extract_WhenRealToolAnswer_ShouldReadTheServerVersion()
        {
            (string tool, string text, string? expected)[] table =
            [
                ("nginx", "nginx version: nginx/1.18.0 (Ubuntu)", "1.18.0"),
                ("nginx", "nginx version: nginx/1.22.1", "1.22.1"),
                ("apache2", "Server version: Apache/2.4.52 (Ubuntu)", "2.4.52"),
                ("httpd", "Server version: Apache/2.4.62 (AlmaLinux)", "2.4.62"),
                ("php", "PHP 7.4.3-4ubuntu2.22 (cli) (built: Jun  1 2024 15:44:23) ( NTS )", "7.4.3"),
                ("php", "PHP 8.2.29 (cli) (built: Jul  3 2025 16:16:05) (NTS)", "8.2.29"),
                ("php", "PHP Warning:  Module \"mysqli\" is already loaded in Unknown on line 0", null),
                ("node", "v16.20.2", "16.20.2"),
                ("java", "openjdk version \"17.0.16\" 2025-07-15", "17.0.16"),
                ("java", "openjdk version \"1.8.0_392\"", "1.8.0_392"),
                ("python3", "Python 3.8.10", "3.8.10"),
                ("psql", "psql (PostgreSQL) 16.10 (Ubuntu 16.10-0ubuntu0.24.04.1)", "16.10"),
                ("psql", "psql (PostgreSQL) 15.14 (Debian 15.14-0+deb12u1)", "15.14"),
                ("mysqld", "/usr/sbin/mysqld  Ver 10.3.39-MariaDB-0ubuntu0.20.04.2 for debian-linux-gnu on x86_64 (Ubuntu 20.04)", "10.3.39"),
                ("mysqld", "/usr/sbin/mysqld  Ver 8.0.39-0ubuntu0.22.04.1 for Linux on x86_64 ((Ubuntu))", "8.0.39"),
                ("mariadbd", "mariadbd  Ver 10.11.6-MariaDB-0+deb12u1 for debian-linux-gnu on x86_64 (Debian 12)", "10.11.6"),
                ("redis-server", "Redis server v=7.0.15 sha=00000000:0 malloc=jemalloc-5.3.0 bits=64 build=c3cf95b9c3cd5a42", "7.0.15"),
                ("mongod", "db version v7.0.14", "7.0.14"),
                ("traefik", "Version:      3.1.2", "3.1.2"),
                ("haproxy", "HAProxy version 2.8.5-1ubuntu3.2 2024/12/02 - https://haproxy.org/", "2.8.5"),
                ("caddy", "v2.8.4 h1:q3pe0wpBj1OcHFZ3n/1nl4V4bxBrYoSoab7rL9BMYNk=", "2.8.4"),
                ("lighttpd", "lighttpd/1.4.69 (ssl) - a light and fast webserver", "1.4.69"),
                ("dotnet", "Microsoft.NETCore.App 8.0.11 [/usr/share/dotnet/shared/Microsoft.NETCore.App]", "8.0.11"),
                ("iis", "10.0", "10.0"),
                ("inconnu", "1.2.3", null),
            ];
            var fautes = new List<string>();
            foreach (var (tool, text, expected) in table)
                try { Extract_WhenRealToolAnswer_ShouldReadTheServerVersionCas(tool, text, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({tool}, {text}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void InCycle_WhenVersionAndBranch_ShouldMatchTheLeadingComponents()
        {
            (string version, string cycle, bool expected)[] table =
            [
                ("7.4.3", "7.4", true),
                ("16.20.2", "16", true),
                ("20.04", "20.04", true),
                ("1.18.0", "1.1", false),
                ("10.3.39", "10.11", false),
                ("7", "7.4", false),
            ];
            var fautes = new List<string>();
            foreach (var (version, cycle, expected) in table)
                try { InCycle_WhenVersionAndBranch_ShouldMatchTheLeadingComponentsCas(version, cycle, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({version}, {cycle}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void DotnetRuntime_WhenListRuntimesLine_ShouldReadNameAndVersion()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SoftwareVersions.DotnetRuntime(@"Microsoft.AspNetCore.App 6.0.25 [C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App]"),
                    Is.EqualTo(("Microsoft.AspNetCore.App", "6.0.25")));
                Assert.That(SoftwareVersions.DotnetRuntime("Microsoft.WindowsDesktop.App 8.0.11 [C:\\…]"), Is.Null);
            });
        }

        void Extract_WhenMysqlClientAnswer_ShouldNotTakeTheClientVersion() =>
            Assert.That(SoftwareVersions.Extract("mysqld", "mysql  Ver 15.1 Distrib 10.3.39-MariaDB, for debian-linux-gnu (x86_64)"), Is.Null);

        void Compare_WhenTwoVersions_ShouldCompareComponentsAsNumbers(string? left, string right, int expected) =>
            Assert.That(Math.Sign(SoftwareVersions.Compare(left, right)), Is.EqualTo(expected));

        void Prefix_WhenCountGiven_ShouldKeepTheFirstComponents(string version, int count, string expected) =>
            Assert.That(SoftwareVersions.Prefix(version, count), Is.EqualTo(expected));
    }

    private static void Extract_WhenRealToolAnswer_ShouldReadTheServerVersionCas(string tool, string text, string? expected) =>
        Assert.That(SoftwareVersions.Extract(tool, text), Is.EqualTo(expected));

    private static void InCycle_WhenVersionAndBranch_ShouldMatchTheLeadingComponentsCas(string version, string cycle, bool expected) =>
        Assert.That(SoftwareVersions.InCycle(version, cycle), Is.EqualTo(expected));
}
