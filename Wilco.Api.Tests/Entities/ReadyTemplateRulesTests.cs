using System.Text;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ready-to-use templates: publishers, versions, checksums, names, steps, controls, cleanup, Windows answer file, ISO.</summary>
[TestFixture]
public sealed class ReadyTemplateRulesTests
{
    private static readonly IReadOnlyList<ReadyImageSource> _Sources = ReadyTemplateRules.ParseSources(ReadyTemplateRules.DefaultSources);

    private static ReadyImageSource Source(string family) => _Sources.Single(s => s.Family == family);

    [Test]
    public void ParseSources_WhenDefaultOrBadLines_ShouldKeepTheFourOfficialSitesOnly()
    {
        Assert.That(_Sources.Select(s => s.Family), Is.EqualTo(new[] { "debian", "ubuntu", "alma", "rocky" }));
        Assert.That(_Sources.Where(s => s.Agent).Select(s => s.Family), Is.EqualTo(new[] { "alma", "rocky" }));
        var parsed = ReadyTemplateRules.ParseSources("xx X http://plain.example/ a b u 0 ; yy Y https://ok.example/ a b root 1 ; yy Y2 https://ok.example/ a b root 1 ; zz incomplete");
        Assert.That(parsed.Select(s => s.Label), Is.EqualTo(new[] { "Y" }), "http refusé, doublon et ligne incomplète ignorés");
    }

    [Test]
    public void ParseVersions_WhenVendorIndexPages_ShouldGiveNewestFirstWithUrls()
    {
        var debian = ReadyTemplateRules.ParseVersions(Source("debian"),
            """<a href="bullseye/">bullseye/</a> <a href="bookworm/">bookworm/</a> <a href="trixie/">trixie/</a> <a href="sid/">sid/</a>""", 2);
        Assert.That(debian.Select(v => v.Id), Is.EqualTo(new[] { "debian-13", "debian-12" }));
        Assert.That(debian[0].ImageUrl, Is.EqualTo("https://cloud.debian.org/images/cloud/trixie/latest/debian-13-genericcloud-amd64.qcow2"));
        Assert.That(debian[0].ChecksumUrl, Is.EqualTo("https://cloud.debian.org/images/cloud/trixie/latest/SHA512SUMS"));

        var ubuntu = ReadyTemplateRules.ParseVersions(Source("ubuntu"),
            """<a href="22.04/">22.04/</a><a href="23.04/">x</a><a href="24.04/">x</a><a href="24.10/">x</a><a href="server/">x</a>""", 5);
        Assert.That(ubuntu.Select(v => v.Version), Is.EqualTo(new[] { "24.04", "22.04" }), "LTS seulement");
        Assert.That(ubuntu[0].FileName, Is.EqualTo("ubuntu-24.04-server-cloudimg-amd64.img"));
        Assert.That(ReadyTemplateRules.TemplateName("ubuntu", ubuntu[0].Version), Is.EqualTo("tpl-ubuntu-2404"));

        var rocky = ReadyTemplateRules.ParseVersions(Source("rocky"), """<a href="8/">8/</a><a href="8.10/">8.10/</a><a href="9/">9/</a><a href="10/">10/</a>""", 2);
        Assert.That(rocky.Select(v => v.Id), Is.EqualTo(new[] { "rocky-10", "rocky-9" }));
        Assert.That(rocky[1].ChecksumUrl, Does.EndWith("/9/images/x86_64/Rocky-9-GenericCloud-Base.latest.x86_64.qcow2.CHECKSUM"));
    }

    [Test]
    public void FindChecksum_WhenGnuOrBsdFormat_ShouldReturnAlgorithmAndHash()
    {
        var sha512 = new string('a', 128);
        var sha256 = new string('B', 64);
        Assert.That(ReadyTemplateRules.FindChecksum($"{sha512}  debian-13-genericcloud-amd64.qcow2\n{new string('c', 128)}  other.raw", "debian-13-genericcloud-amd64.qcow2"),
            Is.EqualTo(("sha512", sha512)));
        Assert.That(ReadyTemplateRules.FindChecksum($"{sha256} *ubuntu-24.04-server-cloudimg-amd64.img", "ubuntu-24.04-server-cloudimg-amd64.img"),
            Is.EqualTo(("sha256", sha256.ToLowerInvariant())));
        Assert.That(ReadyTemplateRules.FindChecksum($"# AlmaLinux-9: 123 bytes\nSHA256 (AlmaLinux-9-GenericCloud-latest.x86_64.qcow2) = {sha256}", "AlmaLinux-9-GenericCloud-latest.x86_64.qcow2")?.Algorithm,
            Is.EqualTo("sha256"));
        Assert.That(ReadyTemplateRules.FindChecksum($"{sha256}  other.qcow2", "missing.qcow2"), Is.Null);
    }

    [Test]
    public void Names_WhenOsInfoIsoOrVmName_ShouldFollowTplOsVersion()
    {
        Assert.That(ReadyTemplateRules.NameFromOs("debian", "12", "Debian GNU/Linux 12 (bookworm)", "web-legacy"), Is.EqualTo("tpl-debian-12"));
        Assert.That(ReadyTemplateRules.NameFromOs("almalinux", "9.4", "AlmaLinux 9.4", "app"), Is.EqualTo("tpl-almalinux-9"));
        Assert.That(ReadyTemplateRules.NameFromOs("mswindows", "2022", "Microsoft Windows Server 2022 Standard", "compta-srv"), Is.EqualTo("tpl-win2022"));
        Assert.That(ReadyTemplateRules.NameFromOs(null, null, null, "Web Legacy"), Is.EqualTo("tpl-web-legacy"));
        Assert.That(ReadyTemplateRules.WindowsNameFromIso("local:iso/26100.1742.240906-0331.ge_release_svc_refresh_SERVER_EVAL_x64FRE_fr-fr.iso"), Is.EqualTo("tpl-windows"));
        Assert.That(ReadyTemplateRules.WindowsNameFromIso("local:iso/windows_server_2025_eval.iso"), Is.EqualTo("tpl-win2025"));
        Assert.That(ReadyTemplateRules.LocaleFromIso("local:iso/SERVER_EVAL_x64FRE_fr-fr.iso"), Is.EqualTo("fr-FR"));
        Assert.That(ReadyTemplateRules.LocaleFromIso("local:iso/win.iso"), Is.EqualTo("en-US"));
        Assert.That(ReadyTemplateRules.LocaleFromIso("cephfs:iso/SWDVD9_WinSrvSTDCORE2025_24H2.16_64Bit_French_DC_STD_MLF_RTMUpdJan26_X24-26761.ISO"), Is.EqualTo("fr-FR"),
            "ISO de licence en volume : en-US faisait s'arrêter l'installation sur son écran de langue");
        Assert.That(ReadyTemplateRules.LocaleFromIso("local:iso/fr-fr_windows_server_2025_x64_dvd_b7ec10f3.iso"), Is.EqualTo("fr-FR"));
        Assert.That(ReadyTemplateRules.LocaleFromIso("local:iso/de_windows_server_2019_x64_dvd_17559a7e.iso"), Is.EqualTo("de-DE"));
    }

    [Test]
    public void TagsMarkAndLinks_WhenTemplateFinished_ShouldAddTagOnceAndReplugCards()
    {
        Assert.That(ReadyTemplateRules.Tags("prod;web"), Is.EqualTo(new[] { "prod", "web", ReadyTemplateRules.Tag }));
        Assert.That(ReadyTemplateRules.Tags("pret-a-l-emploi"), Is.EqualTo(new[] { ReadyTemplateRules.Tag }));
        var mark = ReadyTemplateRules.Mark("debian-13", new DateOnly(2026, 11, 5));
        Assert.That(ReadyTemplateRules.Describe("Note\nwilco-pret=old;date=2026-01-01", mark), Is.EqualTo("Note\nwilco-pret=debian-13;date=2026-11-05"));
        var down = ReadyTemplateRules.LinkDown("virtio=BC:24:11:00:00:01,bridge=vmbr0", true);
        Assert.That(down, Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=1"));
        Assert.That(ReadyTemplateRules.LinkDown(down, false), Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0"));
        Assert.That(ReadyTemplateRules.Bridge(new Dictionary<string, string> { ["net0"] = "virtio=x,bridge=vmbr1,firewall=1" }), Is.EqualTo("vmbr1"));
    }

    [Test]
    public void Plan_WhenEachSource_ShouldListTheStepsInOrder()
    {
        Assert.That(ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.CloudImage, false, true, true, ReadyAgentMode.Snippet, true)), Is.EqualTo(new[]
        {
            ReadyStepKind.Reuse, ReadyStepKind.Create, ReadyStepKind.Drives, ReadyStepKind.User, ReadyStepKind.Snippet, ReadyStepKind.Convert, ReadyStepKind.Tag
        }));
        Assert.That(ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.CloudImage, false, true, false, ReadyAgentMode.Included, true))[0],
            Is.EqualTo(ReadyStepKind.Download));
        Assert.That(ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.Vm, false, true, false, ReadyAgentMode.Present, true)), Is.EqualTo(new[]
        {
            ReadyStepKind.Clone, ReadyStepKind.Drives, ReadyStepKind.User, ReadyStepKind.Clean, ReadyStepKind.Stop, ReadyStepKind.Convert, ReadyStepKind.Tag
        }));
        Assert.That(ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.Vm, true, false, false, ReadyAgentMode.Present, true)), Is.EqualTo(new[]
        {
            ReadyStepKind.Drives, ReadyStepKind.Manual, ReadyStepKind.Convert, ReadyStepKind.Tag
        }), "Windows sans copie : cloudbase-init et sysprep à la main, le job attend l'arrêt");
        Assert.That(ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.WindowsIso, true, true, false, ReadyAgentMode.Present, false)), Is.EqualTo(new[]
        {
            ReadyStepKind.Virtio, ReadyStepKind.Answer, ReadyStepKind.CreateWindows, ReadyStepKind.Install, ReadyStepKind.Eject, ReadyStepKind.Convert, ReadyStepKind.Tag,
            ReadyStepKind.AnswerCleanup
        }), "ISO de réponse (mot de passe) supprimée en dernier, quoi qu'il arrive");
        var now = new DateTimeOffset(2026, 11, 6, 8, 0, 0, TimeSpan.Zero);
        Assert.That(ReadyTemplateRules.StaleAnswerIsos(
        [
            ("cephfs:iso/wilco-answer-109.iso", now.AddHours(-3).ToUnixTimeSeconds()), ("cephfs:iso/wilco-answer-110.iso", now.AddMinutes(-20).ToUnixTimeSeconds()),
            ("cephfs:iso/wilco-answer-111.iso", null), ("cephfs:iso/virtio-win.iso", now.AddDays(-9).ToUnixTimeSeconds()),
            ("cephfs:iso/my-wilco-answer-1.iso.bak", now.AddDays(-9).ToUnixTimeSeconds())
        ], now, TimeSpan.FromMinutes(150)), Is.EqualTo(new[] { "cephfs:iso/wilco-answer-109.iso" }), "restée seulement : ni celle d'un job en cours, ni une autre ISO");
    }

    [Test]
    public void Checks_WhenNoSnippetOrSilentAgent_ShouldBlockNext()
    {
        Assert.That(ReadyTemplateRules.ImageAgent(false, false, false), Is.Null);
        Assert.That(ReadyTemplateRules.ImageAgent(false, false, true), Is.EqualTo(ReadyAgentMode.None));
        var image = ReadyTemplateRules.ImageChecks("Debian 13", "local-lvm", null, "pve2", 20);
        Assert.That(ReadyTemplateRules.Blocked(image, false), Is.True);
        Assert.That(ReadyTemplateRules.Blocked(ReadyTemplateRules.ImageChecks("Debian 13", "local-lvm", ReadyAgentMode.Snippet, "pve2", 20), false), Is.False);

        var silent = new ReadyVmFacts("app-web2", false, true, false, null, false, false, "scsi0", 32L << 30, "local-lvm", "vmbr0", true);
        var checks = ReadyTemplateRules.VmChecks(silent, "https://cloudbase.it/x.msi");
        Assert.That(checks.Single(c => c.Verdict == ReadyCheckVerdict.Manual).Command, Is.EqualTo(ReadyTemplateRules.AgentInstallCommand));
        Assert.That(ReadyTemplateRules.Blocked(checks, false), Is.True);

        var windows = ReadyTemplateRules.VmChecks(silent with { Windows = true, AgentAnswers = true, OsName = "Windows Server 2022" }, "https://cloudbase.it/x.msi");
        Assert.That(windows.Count(c => c.Verdict == ReadyCheckVerdict.Manual), Is.EqualTo(2), "cloudbase-init et sysprep");
        Assert.That(ReadyTemplateRules.Blocked(windows, true), Is.False, "le job attend le geste à la main");

        var iso = ReadyTemplateRules.WindowsIsoChecks("local:iso/Windows_Server_2016.iso", false, "local-lvm", 60, null, 9);
        Assert.That(iso.Single(c => c.Verdict == ReadyCheckVerdict.Manual).Label, Does.Contain("produit").Or.Contain("Product"), "ISO hors évaluation, édition inconnue, sans clé");
        Assert.That(ReadyTemplateRules.Blocked(ReadyTemplateRules.WindowsIsoChecks("local:iso/SERVER_EVAL_x64FRE_fr-fr.iso", true, "s", 60, null, 2), false), Is.False);
    }

    [Test]
    public void CleanRefusal_WhenExitCodes_ShouldExplainOrPass()
    {
        Assert.That(ReadyTemplateRules.CleanRefusal(0, "ok", "web"), Is.Null);
        Assert.That(ReadyTemplateRules.CleanRefusal(3, "", "web"), Does.Contain("cloud-init"));
        Assert.That(ReadyTemplateRules.CleanRefusal(4, "/etc/network/interfaces\n", "web"), Does.Contain("/etc/network/interfaces"));
        Assert.That(ReadyTemplateRules.CleanRefusal(null, "timeout", "web"), Does.Contain("?"));
        Assert.That(ReadyTemplateRules.CleanCommand, Does.Contain("cloud-init clean").And.Contain("/etc/ssh/ssh_host_*").And.Contain("exit 4"));
    }

    /// <summary>A copy is left to delete; a VM prepared in place stays a VM.</summary>
    [TestCase(104, "Défaire")]
    [TestCase(9000, "reste une VM")]
    public void CleanedOnce_WhenACopyOrTheVmItself_ShouldSayWhatIsLeft(int source, string left) =>
        Assert.That(ReadyTemplateRules.CleanedOnce("Raison.", 9000, "web", source),
            Does.StartWith("Raison. ").And.Contain("lancez une nouvelle préparation").And.Contain("web").And.Contain(left));

    [Test]
    public void Unattend_WhenGenerated_ShouldEncodePasswordAndNeverShowIt()
    {
        var options = new WindowsUnattendOptions("S3cret-Pass", "fr-FR", 2, "VDYBN-27WPP-V4HQT-9VMD4-VMK7H", "2k22", "https://cloudbase.it/downloads/CloudbaseInitSetup_Stable_x64.msi", null);
        var xml = WindowsUnattend.Autounattend(options);
        Assert.That(xml, Does.Not.Contain("S3cret-Pass"));
        Assert.That(xml, Does.Contain(WindowsUnattend.EncodePassword("S3cret-Pass", "AdministratorPassword")));
        Assert.That(Encoding.Unicode.GetString(Convert.FromBase64String(WindowsUnattend.EncodePassword("S3cret-Pass", "Password"))), Is.EqualTo("S3cret-PassPassword"));
        Assert.That(xml, Does.Contain("<Value>2</Value>").And.Contain(@"E:\vioscsi\2k22\amd64").And.Contain("<Username>Administrateur</Username>")
            .And.Contain("<UILanguage>fr-FR</UILanguage>").And.Contain("VDYBN-27WPP-V4HQT-9VMD4-VMK7H").And.Contain(WindowsUnattend.SetupScript));
        var document = System.Xml.Linq.XDocument.Parse(xml);
        Assert.That(document.Root!.Name.LocalName, Is.EqualTo("unattend"));
        System.Xml.Linq.XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var pe = document.Root.Elements(ns + "settings").Single(e => (string?)e.Attribute("pass") == "windowsPE");
        string[] required = ["SetupUILanguage", "UILanguage", "InputLocale", "SystemLocale", "UserLocale", "AcceptEula", "InstallFrom", "InstallTo", "DiskConfiguration", "DriverPaths"];
        Assert.That(required.Where(n => !pe.Descendants(ns + n).Any()), Is.Empty, "passe windowsPE complète");
        Assert.That(pe.Descendants(ns + "Path").Select(e => e.Value), Does.Contain(@"D:\vioscsi\2k22\amd64").And.Contain(@"D:\NetKVM\2k22\amd64"));
        Assert.That(options.ToString(), Does.Not.Contain("S3cret").And.Not.Contain("VDYBN"));
        var script = WindowsUnattend.Script(options with { CloudbaseSha256 = new string('a', 64) });
        Assert.That(script, Does.Contain("Get-AuthenticodeSignature").And.Contain("ConfigDriveService").And.Contain("/generalize /oobe /shutdown").And.Contain(new string('A', 64)));
        Assert.That(script, Does.Not.Contain("S3cret"));
        Assert.That(new ReadyTemplateRequest { AdminPassword = "S3cret-Pass", ProductKey = "VDYBN-27WPP-V4HQT-9VMD4-VMK7H" }.ToString(), Does.Not.Contain("S3cret").And.Not.Contain("VDYBN"));
        Assert.That(ReadyTemplateRules.StrongPassword("S3cret-Pass"), Is.True);
        Assert.That(ReadyTemplateRules.StrongPassword("short1A"), Is.False);
        Assert.That(ReadyTemplateRules.ValidProductKey("bad"), Is.False);
    }

    [TestCase("sv-SE", "Administratör")]
    [TestCase("ru-RU", "Администратор")]
    [TestCase("hu-HU", "Rendszergazda")]
    [TestCase("fr-FR", "Administrateur")]
    [TestCase("de-DE", "Administrator")]
    public void AdministratorName_WhenWindowsIsLocalised_ShouldGiveTheBuiltInAccount(string locale, string expected) =>
        Assert.That(WindowsUnattend.AdministratorName(locale), Is.EqualTo(expected));

    /// <summary>A saved checksum or address out of format never goes as is into the PowerShell script.</summary>
    [Test]
    public void Script_WhenShaIsNotHex_ShouldNotWriteIt()
    {
        const string injected = "'){};IEX(1);IF('A' -NE 'A";
        var options = new WindowsUnattendOptions("S3cret-Pass", "fr-FR", 2, null, "2k22", "https://cloudbase.it/x.msi'; IEX(2); '",
            injected.PadRight(64, 'A'));

        var script = WindowsUnattend.Script(options);

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Not.Contain("IEX(1)"), "somme hors format jamais écrite");
            Assert.That(script, Does.Not.Contain("x.msi';"), "apostrophe de l'adresse doublée");
            Assert.That(script, Does.Not.Contain("Get-FileHash"), "pas de somme écrite");
            Assert.That(WindowsUnattend.Script(options with { CloudbaseUrl = "http://cloudbase.it/x.msi" }),
                Does.Contain(ModelesSettings.CloudbaseUrl.Default), "http : l'adresse par défaut");
            Assert.That(SettingRules.Validate(ModelesSettings.CloudbaseSha256, injected.PadRight(64, 'A')), Is.Not.Null, "refusée à l'enregistrement");
            Assert.That(SettingRules.Validate(ModelesSettings.CloudbaseSha256, new string('a', 64)), Is.Null);
            Assert.That(SettingRules.Validate(ModelesSettings.CloudbaseSha256, ""), Is.Null, "vide : signature seule");
            Assert.That(SettingRules.Validate(ModelesSettings.CloudbaseUrl, "http://cloudbase.it/x.msi"), Is.Not.Null);
            Assert.That(SettingRules.Validate(ModelesSettings.CloudbaseUrl, ModelesSettings.CloudbaseUrl.Default), Is.Null);
        });
    }

    /// <summary>No text longer than the app_settings.value column (2000) is accepted (error 500 otherwise).</summary>
    [Test]
    public void Normalize_WhenATextIsLongerThanTheColumn_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Validate(MailSauvegardeSettings.Template, new string('x', 2001)), Is.Not.Null);
            Assert.That(SettingRules.Validate(MailSauvegardeSettings.Template, new string('x', 2000)), Is.Null);
            Assert.That(SettingsCatalog.All.Where(d => d.Type == SettingType.Text && d.Max > SettingRules.TextColumnMax).Select(d => d.Key), Is.Empty,
                "borne déclarée au-delà de la colonne");
        });
    }

    [Test]
    public void IsoImageWriter_WhenTwoFiles_ShouldWriteIso9660WithJolietNames()
    {
        var files = new[] { new IsoImageFile(WindowsUnattend.AnswerFile, Encoding.UTF8.GetBytes("<unattend/>")), new IsoImageFile("wilco-setup.ps1", new byte[3000]) };
        var iso = IsoImageWriter.Build("wilco_answer", files, new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        Assert.That(iso.Length % IsoImageWriter.Sector, Is.Zero);
        Assert.That(Encoding.ASCII.GetString(iso, 16 * 2048 + 1, 5), Is.EqualTo("CD001"));
        Assert.That(iso[17 * 2048], Is.EqualTo(2), "descripteur Joliet");
        Assert.That(iso.AsSpan(17 * 2048 + 88, 3).ToArray(), Is.EqualTo(new byte[] { 0x25, 0x2F, 0x45 }));
        Assert.That(iso[18 * 2048], Is.EqualTo(255));
        Assert.That(BitConverter.ToInt32(iso, 16 * 2048 + 80), Is.EqualTo(iso.Length / 2048));
        Assert.That(Encoding.UTF8.GetString(iso, 25 * 2048, 11), Is.EqualTo("<unattend/>"), "premier fichier au secteur 25");
        var root = iso.AsSpan(23 * 2048, 2048).ToArray();
        Assert.That(Encoding.ASCII.GetString(root), Does.Contain("AUTOUNATTEND.XML;1").And.Contain("WILCO_SETUP.PS1;1"), "nom entier, jamais 8.3");
        var joliet = iso.AsSpan(24 * 2048, 2048);
        Assert.That(joliet.IndexOf(Encoding.BigEndianUnicode.GetBytes("Autounattend.xml")), Is.GreaterThan(0));
        Assert.That(joliet.IndexOf(Encoding.BigEndianUnicode.GetBytes("wilco-setup.ps1")), Is.GreaterThan(0));
        Assert.That(IsoImageWriter.PrimaryName("Autounattend.xml", ["AUTOUNATTEND.XML"]), Is.EqualTo("AUTOUNATTEND~1.XML"));
        Assert.That(IsoImageWriter.PrimaryName(new string('a', 40) + ".xml", []), Has.Length.EqualTo(30));
    }

    [Test]
    public void Undo_WhenCopyMarkAndName_ShouldAllowOnlyTheAssistantsCopy()
    {
        var mark = ReadyTemplateRules.CopyMark(214);
        Assert.That(ReadyTemplateRules.CopyOf("note\n" + mark), Is.EqualTo(214));
        Assert.That(ReadyTemplateRules.UndoRefusal("tpl-debian-12", mark, false, " tpl-debian-12 "), Is.Null);
        Assert.That(ReadyTemplateRules.UndoRefusal("tpl-debian-12", mark, false, "tpl-debian"), Is.Not.Null, "nom différent");
        Assert.That(ReadyTemplateRules.UndoRefusal("web-legacy", "VM de prod", false, "web-legacy"), Is.Not.Null, "pas une copie de l'assistant");
        Assert.That(ReadyTemplateRules.UndoRefusal("tpl-debian-12", mark, true, "tpl-debian-12"), Is.Not.Null, "déjà un modèle");
        Assert.That(ReadyTemplateRules.Describe(mark, ReadyTemplateRules.Mark("vm-214", new DateOnly(2026, 11, 5))), Does.Not.Contain("wilco-pret-copie"),
            "la marque de copie part au modèle fini");
    }

    [Test]
    public void DiskKeyAndLink_WhenTemplatePrepared_ShouldGrowPickKeyAndOpenNewVm()
    {
        Assert.That(ReadyTemplateRules.GrowGb(3L << 30, 20), Is.EqualTo(17));
        Assert.That(ReadyTemplateRules.GrowGb((3L << 30) + 1, 20), Is.EqualTo(16), "arrondi au Go au-dessus");
        Assert.That(ReadyTemplateRules.GrowGb(32L << 30, 20), Is.Null);
        Assert.That(ReadyTemplateRules.ImageChecks("Debian 13", "local-lvm", ReadyAgentMode.Snippet, "pve2", 20).Single(c => c.Detail.Contains("20", StringComparison.Ordinal)).Verdict,
            Is.EqualTo(ReadyCheckVerdict.Wilco));
        Assert.That(ReadyTemplateRules.DefaultKey([("ssh-ed25519 A team1", false), ("ssh-ed25519 B team2", true)], ["ssh-ed25519 C me"]), Is.EqualTo("ssh-ed25519 B team2"));
        Assert.That(ReadyTemplateRules.DefaultKey([], ["ssh-ed25519 C me"]), Is.EqualTo("ssh-ed25519 C me"));
        Assert.That(ReadyTemplateRules.DefaultKey([], []), Is.Null);
        Assert.That(AppLinks.NewVm("lyon prod", 9001), Is.EqualTo(AppLinks.Inventory("lyon prod") + "&new=1&template=9001"), "route réelle de l'inventaire");
        Assert.That(AppLinks.NewVm("labo"), Does.StartWith("/inventory?dc=").And.EndWith("&new=1"));
        Assert.That(ReadyTemplateRules.HasTag("prod;pret-a-l-emploi"), Is.True);
        Assert.That(ReadyTemplateRules.HasTag("pret"), Is.False);
    }

    [Test]
    public void Ordered_WhenReadyTagged_ShouldComeFirstAndPreselectItsNode()
    {
        CloudTemplateDto Tpl(int id, string name, bool tag, bool drive = true, bool shared = true, string node = "pve1") =>
            new() { VmId = id, Name = name, Node = node, CloudInitDrive = drive, Agent = true, ReadyTag = tag, Shared = shared };
        var ordered = TemplateReadinessRules.Ordered([Tpl(9100, "tpl-alma", false), Tpl(9101, "tpl-manuel", false, drive: false), Tpl(9010, "tpl-zz", true)]);
        Assert.That(ordered[0].VmId, Is.EqualTo(9010));
        Assert.That(ordered[^1].VmId, Is.EqualTo(9101));
        Assert.That(TemplateReadinessRules.PreselectNode(Tpl(9010, "t", true, shared: false, node: "pve2"), "pve1"), Is.EqualTo("pve2"));
        Assert.That(TemplateReadinessRules.PreselectNode(Tpl(9010, "t", true), "pve3"), Is.Null, "stockage partagé : le nœud choisi reste");
    }

    [Test]
    public void DefaultImageAndClone_WhenUnpublishedVersionOrReadyTemplate_ShouldPickAPublishedImageAndStripTheMarks()
    {
        ReadyImageDto Image(string id, DateOnly? published) => new() { Id = id, Label = id, Host = "cloud.debian.org", User = "debian", Published = published };
        Assert.That(ReadyTemplateRules.DefaultImage([Image("debian-14", null), Image("debian-13", new DateOnly(2026, 11, 3))])?.Id, Is.EqualTo("debian-13"),
            "Debian 14 listée sans image");
        Assert.That(ReadyTemplateRules.DefaultImage([Image("ubuntu-2404", null)])?.Id, Is.EqualTo("ubuntu-2404"), "aucune date : la première");
        Assert.That(ReadyTemplateRules.DefaultImage([]), Is.Null);

        var values = new Dictionary<string, string?> { ["net0"] = "virtio,bridge=vnet20" };
        ReadyTemplateRules.StripFromClone(values, "pret-a-l-emploi", "wilco-pret=debian-13;date=2026-11-05");
        Assert.That(values["delete"], Is.EqualTo("tags,description"));
        Assert.That(values.ContainsKey("tags"), Is.False);

        var asked = new Dictionary<string, string?> { ["tags"] = "web;pret-a-l-emploi" };
        ReadyTemplateRules.StripFromClone(asked, "pret-a-l-emploi", "Note\nwilco-pret=debian-13;date=2026-11-05");
        Assert.That((asked["tags"], asked["description"], asked.ContainsKey("delete")), Is.EqualTo(("web", "Note", false)));

        var plain = new Dictionary<string, string?>();
        ReadyTemplateRules.StripFromClone(plain, "web", "Note");
        Assert.That(plain, Is.Empty, "VM ordinaire : rien ne change");

        ReadyTemplateRules.DropTemplateNote(plain, "clones essai-*.");
        Assert.That((plain["delete"], plain.ContainsKey("description")), Is.EqualTo(("description", false)), "la note du template n'est pas copiée");
        ReadyTemplateRules.DropTemplateNote(asked, "Note");
        Assert.That((asked.ContainsKey("description"), asked["delete"]), Is.EqualTo((false, "description")), "même la note gardée par StripFromClone");
    }

    [Test]
    public void NicsToReplug_WhenACardWasUnpluggedBeforeTheAssistant_ShouldLeaveItUnplugged()
    {
        var copy = new Dictionary<string, string> { ["net0"] = "virtio=A,bridge=vmbr0,link_down=1", ["net1"] = "virtio=B,bridge=vmbr1,link_down=1" };
        var source = new Dictionary<string, string> { ["net0"] = "virtio=A,bridge=vmbr0", ["net1"] = "virtio=B,bridge=vmbr1,link_down=1" };

        Assert.Multiple(() =>
        {
            Assert.That(ReadyTemplateRules.NicsToReplug(copy, source, fromVm: true, copy: true), Is.EqualTo(new[] { "net0" }));
            Assert.That(ReadyTemplateRules.NicsToReplug(copy, source, fromVm: true, copy: false), Is.Empty, "sans copie : rien débranché par l'assistant");
            Assert.That(ReadyTemplateRules.NicsToReplug(copy, null, fromVm: false, copy: false), Is.EqualTo(new[] { "net0", "net1" }));
        });
    }

    // The connector, whatever its language, runs this exact text without a signature of its own.
    [Test]
    public void CleanCommand_WhenChanged_ShouldChangeInBothConnectors() =>
        Assert.That(GuestCommandRules.Fingerprint(ReadyTemplateRules.CleanCommand), Is.EqualTo("5c6801a0f71309aaffabeb1d655c38912015e6cf4bbcf375ac42c4f0485d3193"));

    [Test]
    public void CleanCommand_WhenNetworkManager_ShouldRemoveCloudInitProfile()
    {
        var command = ReadyTemplateRules.CleanCommand;

        Assert.Multiple(() =>
        {
            Assert.That(command, Does.Contain("rm -f /etc/NetworkManager/system-connections/cloud-init-*"), "profil cloud-init-eth0.nmconnection retiré");
            Assert.That(command, Does.Contain("method=manual' /etc/NetworkManager/system-connections/* | grep -v cloud-init"), "ce profil n'est plus pris pour une adresse fixe de la VM");
            Assert.That(command.IndexOf("system-connections/cloud-init-*", StringComparison.Ordinal), Is.GreaterThan(command.IndexOf("exit 4", StringComparison.Ordinal)).And
                .LessThan(command.IndexOf("cloud-init clean", StringComparison.Ordinal)), "retiré après les contrôles, avec le nettoyage");
        });
    }

    [Test]
    public void PickStorage_WhenTheListChanges_ShouldKeepAnOfferedStorageElseTheFirst()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReadyTemplateRules.PickStorage(["zfs-b", "nfs"], "zfs-a"), Is.EqualTo("zfs-b"), "absent du nœud B : le premier de B");
            Assert.That(ReadyTemplateRules.PickStorage(["zfs-b", "nfs"], "nfs"), Is.EqualTo("nfs"), "présent : gardé");
            Assert.That(ReadyTemplateRules.PickStorage([], "zfs-a"), Is.Empty, "rien sur ce nœud : vide, Suivant grisé");
        });
    }

    [Test]
    public void ClearProposedName_WhenTheNameIsStillTheProposedOne_ShouldClearIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReadyTemplateRules.ClearProposedName("tpl-debian-13", "tpl-debian-13"), Is.Empty);
            Assert.That(ReadyTemplateRules.ClearProposedName("mon-modele", "tpl-debian-13"), Is.EqualTo("mon-modele"), "nom saisi : gardé");
            Assert.That(ReadyTemplateRules.ClearProposedName("", null), Is.Empty);
            Assert.That(ReadyTemplateRules.ClearProposedName("tpl-a", null), Is.EqualTo("tpl-a"));
        });
    }

    [Test]
    public void RemembersPurgeRefusal_WhenOnlyTheArmingIsMissing_ShouldRemember()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReadyTemplateRules.RemembersPurgeRefusal(ApiErrorCodes.DatacenterLocked), Is.True, "production non armée : audité une fois");
            Assert.That(ReadyTemplateRules.RemembersPurgeRefusal(ApiErrorCodes.Conflict), Is.False, "échec passager : retenté au passage suivant");
            Assert.That(ReadyTemplateRules.RemembersPurgeRefusal(ApiErrorCodes.InvalidState), Is.False);
            Assert.That(ReadyTemplateRules.RemembersPurgeRefusal(null), Is.False);
        });
    }
}
