using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Readable name of an ISO derived from its file (ISO page): system, version, variant, pill, nature.</summary>
[TestFixture]
public sealed class IsoNamesTests
{
    /// <summary>The architecture is not a version ("Fedora 86").</summary>
    [Test]
    public void Describe_WhenTheArchitectureComesBeforeTheVersion_ShouldNotReadIt() =>
        Assert.That(IsoNames.Describe("Fedora-Server-dvd-x86_64-41-1.4.iso").Label, Does.Contain("41").And.Not.Contain("86"));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Age_ShouldBeShort", Age_ShouldBeShort),
            ("RenameTarget_WhenTheExtensionIsTypedToo_ShouldNotDoubleIt", () => Assert.Multiple(() =>
            {
                Assert.That(IsoNames.RenameTarget("nav-vm-l.iso", ".iso"), Is.EqualTo("nav-vm-l.iso"));
                Assert.That(IsoNames.RenameTarget("nav-vm-l.ISO", ".iso"), Is.EqualTo("nav-vm-l.iso"));
                Assert.That(IsoNames.RenameTarget("nav-vm-l", ".iso"), Is.EqualTo("nav-vm-l.iso"));
                Assert.That(IsoNames.RenameTarget(".iso", ".iso"), Is.EqualTo(".iso.iso"), "rien d'autre que l'extension : laissé au validateur");
            })),
            ("""Describe_ShouldGiveAReadableName ("AlmaLinux-9-latest-x86_64-minimal.iso", "AlmaLinux 9 · minimale", "A9", IsoKind.Linux)""", () => Describe_ShouldGiveAReadableName("AlmaLinux-9-latest-x86_64-minimal.iso", "AlmaLinux 9 · minimale", "A9", IsoKind.Linux)),
            ("""Describe_ShouldGiveAReadableName ("debian-13.7.0-amd64-netinst.iso", "Debian 13.7.0 · installation réseau", "D13", IsoKind.Linux)""", () => Describe_ShouldGiveAReadableName("debian-13.7.0-amd64-netinst.iso", "Debian 13.7.0 · installation réseau", "D13", IsoKind.Linux)),
            ("""Describe_ShouldGiveAReadableName ("ubuntu-24.04.3-live-server-amd64.iso", "Ubuntu 24.04.3 · serveur", "U24", IsoKind.Linux)""", () => Describe_ShouldGiveAReadableName("ubuntu-24.04.3-live-server-amd64.iso", "Ubuntu 24.04.3 · serveur", "U24", IsoKind.Linux)),
            ("""Describe_ShouldGiveAReadableName ("proxmox-ve_9.0-1.iso", "Proxmox VE 9.0 · …", "P9", IsoKind.Linux)""", () => Describe_ShouldGiveAReadableName("proxmox-ve_9.0-1.iso", "Proxmox VE 9.0 · …", "P9", IsoKind.Linux)),
            ("""Describe_ShouldGiveAReadableName ("SWDVD9_WinSrvSTDCORE2025_24H2.16_64Bit_French_DC_STD_MLF_RTMUpdJan26_X24-26761.ISO", "Windows Server 2025 · Standard Core · français", null, IsoKind.Windows)""", () => Describe_ShouldGiveAReadableName("SWDVD9_WinSrvSTDCORE2025_24H2.16_64Bit_French_DC_STD_MLF_RTMUpdJan26_X24-26761.ISO", "Windows Server 2025 · Standard Core · français", null, IsoKind.Windows)),
            ("""Describe_ShouldGiveAReadableName ("Win11_23H2_French_x64.iso", "Windows 11 · français", null, IsoKind.Windows)""", () => Describe_ShouldGiveAReadableName("Win11_23H2_French_x64.iso", "Windows 11 · français", null, IsoKind.Windows)),
            ("""Describe_ShouldGiveAReadableName ("virtio-win.iso", "Pilotes VirtIO pour Windows", "IO", IsoKind.Drivers)""", () => Describe_ShouldGiveAReadableName("virtio-win.iso", "Pilotes VirtIO pour Windows", "IO", IsoKind.Drivers)),
            ("""Describe_ShouldGiveAReadableName ("virtio-win-0.1.262.iso", "Pilotes VirtIO pour Windows 0.1.262", "IO", IsoKind.Drivers)""", () => Describe_ShouldGiveAReadableName("virtio-win-0.1.262.iso", "Pilotes VirtIO pour Windows 0.1.262", "IO", IsoKind.Drivers)),
            ("""Describe_ShouldGiveAReadableName ("vm-win1-unattend.iso", "Réponses d'installation de vm-win1", null, IsoKind.Answers)""", () => Describe_ShouldGiveAReadableName("vm-win1-unattend.iso", "Réponses d'installation de vm-win1", null, IsoKind.Answers)),
            ("""Describe_ShouldGiveAReadableName ("outil-maison.iso", "outil-maison", null, IsoKind.Other)""", () => Describe_ShouldGiveAReadableName("outil-maison.iso", "outil-maison", null, IsoKind.Other)));

        void Age_ShouldBeShort()
        {
            var fautes = new List<string>();
            foreach (var (days, expected) in Age_ShouldBeShortCases)
            {
                try { Check(days, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({days}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int days, string expected)
            {
                var now = new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

                Assert.That(IsoNames.Age(now.AddDays(-days), now), Is.EqualTo(expected));
            }
        }

        void Describe_ShouldGiveAReadableName(string file, string label, string? badge, IsoKind kind)
        {
            var described = IsoNames.Describe(file);

            Assert.That((described.Label, described.Badge, described.Kind), Is.EqualTo((label.Replace(" · …", "", StringComparison.Ordinal), badge, kind)));
        }
    }

    private static readonly (int days, string expected)[] Age_ShouldBeShortCases =
    [
        (0, "aujourd'hui"),
        (1, "hier"),
        (5, "il y a 5 jours"),
        (29, "il y a 29 jours"),
        (30, "il y a 1 mois"),
        (185, "il y a 6 mois"),
        (400, "il y a 1 an"),
        (800, "il y a 2 ans"),
    ];
}
