using System.Xml.Linq;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Windows 11 client: recognized by the name of its ISO, it gets UEFI (OVMF), q35, EFI disk with Microsoft keys and TPM 2.0 on the
///     disk's storage; Windows Server, Windows 10, Linux and doubtful ISOs stay in BIOS as before.
/// </summary>
[TestFixture]
public sealed class NewVmWindows11Tests
{
    private static readonly string[] _UefiKeys = ["bios", "machine", "efidisk0", "tpmstate0"];

    [TestCase("Win11_24H2_French_x64.iso")]
    [TestCase("Win11_23H2_EnglishInternational_x64v2.iso")]
    [TestCase("windows11.iso")]
    [TestCase("Windows 11.iso")]
    [TestCase("fr-fr_windows_11_business_editions_version_24h2_x64_dvd_59a1851e.iso")]
    [TestCase("22631.2428.231001-0608.23H2_NI_RELEASE_SVC_REFRESH_CLIENTENTERPRISEEVAL_OEMRET_x64FRE_en-us.iso")]
    [TestCase("26100.1742.240906-0331.ge_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.iso")]
    public void IsWindows11ClientIso_WhenClientMedia_ShouldBeTrue(string iso) =>
        Assert.That(NewVmRules.IsWindows11ClientIso(iso), Is.True);

    [TestCase("26100.1742.240905-1625.ge_release_svc_refresh_SERVER_EVAL_x64FRE_en-us.iso")]
    [TestCase("20348.169.210806-2348.fe_release_svc_refresh_SERVER_EVAL_x64FRE_en-us.iso")]
    [TestCase("fr-fr_windows_server_2022.iso")]
    [TestCase("Windows_Server_2025_x64.iso")]
    [TestCase("SWDVD9_WinSrvSTDCORE2025_24H2_64Bit_French_DC_STD_MLF_X23-81908.ISO")]
    [TestCase("Win10_22H2_French_x64v1.iso")]
    [TestCase("19045.2006.220908-0225.22h2_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_x64FRE_en-us.iso")]
    [TestCase("win.iso")]
    [TestCase("windows.iso")]
    [TestCase("win110.iso")]
    [TestCase("debian-12.7.0-amd64-netinst.iso")]
    [TestCase("virtio-win-0.1.262.iso")]
    public void IsWindows11ClientIso_WhenServerWindows10LinuxOrUnsure_ShouldBeFalse(string iso) =>
        Assert.That(NewVmRules.IsWindows11ClientIso(iso), Is.False);

    [Test]
    public void CreateValues_WhenWindows11ClientIso_ShouldAddUefiQ35EfiDiskAndTpmOnTheDiskStorage()
    {
        var values = NewVmRules.CreateValues(103005, "poste-01", 4, 8, "ceph-vm", 80, "local:iso/Win11_24H2_French_x64.iso", "v1103",
            NewVmRules.Hardware("Win11_24H2_French_x64.iso", "local:iso/virtio-win-0.1.262.iso"), DiskOptions.Default(true));

        Assert.Multiple(() =>
        {
            Assert.That(values["ostype"], Is.EqualTo("win11"));
            Assert.That(values["bios"], Is.EqualTo("ovmf"));
            Assert.That(values["machine"], Is.EqualTo("q35"));
            Assert.That(values["efidisk0"], Is.EqualTo("ceph-vm:1,efitype=4m,pre-enrolled-keys=1"));
            Assert.That(values["tpmstate0"], Is.EqualTo("ceph-vm:1,version=v2.0"));
            Assert.That(values["scsi0"], Does.StartWith("ceph-vm:80,"));
            Assert.That(values["boot"], Is.EqualTo("order=scsi0;ide2"));
        });
    }

    [Test]
    public void CreateValues_WhenWindows11WithoutDrivers_ShouldStillAddTheFourKeys()
    {
        var values = NewVmRules.CreateValues(103006, "poste-02", 2, 4, "local-lvm", 64, "local:iso/windows11.iso", "v1103",
            NewVmRules.Hardware("windows11.iso", null), DiskOptions.Default(true));

        Assert.That(_UefiKeys.Select(k => values.GetValueOrDefault(k)),
            Is.EqualTo(new[] { "ovmf", "q35", "local-lvm:1,efitype=4m,pre-enrolled-keys=1", "local-lvm:1,version=v2.0" }));
    }

    [TestCase("fr-fr_windows_server_2022.iso")]
    [TestCase("26100.1742.240905-1625.ge_release_svc_refresh_SERVER_EVAL_x64FRE_en-us.iso")]
    [TestCase("Win10_22H2_French_x64v1.iso")]
    [TestCase("debian-12.7.0-amd64-netinst.iso")]
    [TestCase("win.iso")]
    public void CreateValues_WhenNotWindows11Client_ShouldStayBiosWithoutTheFourKeys(string iso)
    {
        var values = NewVmRules.CreateValues(103007, "vm-01", 2, 4, "ceph-vm", 50, "local:iso/" + iso, "v1103",
            NewVmRules.Hardware(iso, "local:iso/virtio-win-0.1.262.iso"), DiskOptions.Default(true));

        Assert.That(_UefiKeys.Where(values.ContainsKey), Is.Empty);
    }

    [Test]
    public void Windows11Values_ShouldGiveTheFourKeysOnTheStorage() =>
        Assert.That(NewVmRules.Windows11Values("nas-vm"), Is.EqualTo(new Dictionary<string, string>
        {
            ["bios"] = "ovmf", ["machine"] = "q35", ["efidisk0"] = "nas-vm:1,efitype=4m,pre-enrolled-keys=1", ["tpmstate0"] = "nas-vm:1,version=v2.0"
        }));

    [Test]
    public void Autounattend_WhenUefi_ShouldCreateEfiMsrAndWindowsPartitionsOnGpt()
    {
        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var xml = XDocument.Parse(WindowsUnattend.Autounattend(Options(uefi: true)));
        var disk = xml.Descendants(ns + "Disk").Single();

        Assert.Multiple(() =>
        {
            Assert.That(disk.Descendants(ns + "CreatePartition").Select(p => p.Element(ns + "Type")!.Value), Is.EqualTo(new[] { "EFI", "MSR", "Primary" }));
            Assert.That(disk.Descendants(ns + "ModifyPartition").Select(p => p.Element(ns + "Format")?.Value), Is.EqualTo(new[] { "FAT32", "NTFS" }));
            Assert.That(disk.Descendants(ns + "Active"), Is.Empty, "pas de partition active en GPT");
            Assert.That(xml.Descendants(ns + "InstallTo").Single().Element(ns + "PartitionID")!.Value, Is.EqualTo("3"));
        });
    }

    [Test]
    public void Autounattend_WhenBios_ShouldKeepTheSingleActivePartition()
    {
        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var xml = XDocument.Parse(WindowsUnattend.Autounattend(Options(uefi: false)));

        Assert.Multiple(() =>
        {
            Assert.That(xml.Descendants(ns + "CreatePartition").Select(p => p.Element(ns + "Type")!.Value), Is.EqualTo(new[] { "Primary" }));
            Assert.That(xml.Descendants(ns + "Active").Single().Value, Is.EqualTo("true"));
            Assert.That(xml.Descendants(ns + "InstallTo").Single().Element(ns + "PartitionID")!.Value, Is.EqualTo("1"));
        });
    }

    private static WindowsUnattendOptions Options(bool uefi) =>
        new("S3cret-Pass", "fr-FR", 1, null, "w11", "https://cloudbase.it/downloads/CloudbaseInitSetup_Stable_x64.msi", null, uefi);
}

/// <summary>
///     Ready-to-use Windows 11 template (UEFI): the Enter key sent a few times just after start catches "Press any
///     key to boot from CD"; never for another ISO.
/// </summary>
[TestFixture]
public sealed class ReadyWindows11BootKeyTests
{
    [Test]
    public void BootKeyTimes_WhenWindows11ClientIso_ShouldSendFourTimesWithinFifteenSeconds()
    {
        var times = ReadyTemplateRules.BootKeyTimes("cephfs:iso/Win11_24H2_French_x64.iso");

        Assert.That(times, Is.EqualTo(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(12) }));
    }

    [TestCase("local:iso/fr-fr_windows_server_2022.iso")]
    [TestCase("local:iso/26100.1742.240905-1625.ge_release_svc_refresh_SERVER_EVAL_x64FRE_en-us.iso")]
    [TestCase("local:iso/Win10_22H2_French_x64v1.iso")]
    [TestCase("local:iso/win.iso")]
    [TestCase(null)]
    public void BootKeyTimes_WhenNotWindows11Client_ShouldSendNothing(string? iso) =>
        Assert.That(ReadyTemplateRules.BootKeyTimes(iso), Is.Empty);

    [Test]
    public void ArmingExemptions_WhenSendkey_ShouldNotBeExempt() =>
        Assert.That(Wilco.Connecteur.Proxmox.ArmingExemptions.Match(HttpMethod.Put, "nodes/pve-1/qemu/9071/sendkey", [new("key", "ret")]), Is.Null);
}
