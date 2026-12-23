using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Options of a container (CT page): reading, refusals, computing what changes, "features" line and net0.</summary>
[TestFixture]
public sealed class ContainerOptionsRulesTests
{
    private static Dictionary<string, string> Raw(params (string Key, string Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    [Test]
    public void Read_WhenTheConfigHasAllOptions_ShouldGiveThemBack()
    {
        var options = ContainerOptionsRules.Read(Raw(("unprivileged", "1"), ("swap", "1024"), ("nameserver", "10.0.0.2"), ("searchdomain", "lab.example.org"),
            ("features", "nesting=1,keyctl=1,mount=nfs;cifs"), ("net0", "name=eth0,bridge=vmbr0,ip6=dhcp"), ("cmode", "shell")));

        Assert.Multiple(() =>
        {
            Assert.That(options.Unprivileged, Is.True);
            Assert.That(options.SwapMb, Is.EqualTo(1024));
            Assert.That(options.Nameserver, Is.EqualTo("10.0.0.2"));
            Assert.That(options.Searchdomain, Is.EqualTo("lab.example.org"));
            Assert.That(options.Features, Is.EqualTo(new[] { "nesting", "keyctl", "nfs" }), "nfs : lu dans mount=nfs;cifs");
            Assert.That(options.MountFeatures, Is.EqualTo("nfs;cifs"), "mount : valeur brute gardée");
            Assert.That(options.Ip6Mode, Is.EqualTo(ContainerOptionsRules.IpDhcp));
            Assert.That(options.Console, Is.EqualTo("shell"));
        });
    }

    [Test]
    public void Read_WhenTheConfigIsBare_ShouldUseProxmoxDefaults()
    {
        var options = ContainerOptionsRules.Read(Raw(("hostname", "ct")));

        Assert.Multiple(() =>
        {
            Assert.That(options.Unprivileged, Is.False);
            Assert.That(options.SwapMb, Is.EqualTo(512));
            Assert.That(options.Console, Is.EqualTo("tty"));
            Assert.That(options.Ip6Mode, Is.EqualTo(ContainerOptionsRules.IpNone));
            Assert.That(options.HasNet0, Is.False);
        });
    }

    [TestCase(-1)]
    [TestCase(ContainerOptionsRules.MaxSwapMb + 1)]
    public void Refusal_WhenSwapIsOutOfRange_ShouldRefuse(int swap) =>
        Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { SwapMb = swap }), Is.EqualTo("Swap : de 0 à 4194304 Mio (0 : aucun)."));

    [TestCase("10.0.0.2", true)]
    [TestCase("10.0.0.2 1.1.1.1", true)]
    [TestCase("2001:4860:4860::8888", true)]
    [TestCase("", true)]
    [TestCase("dns.example.org", false)]
    [TestCase("10.0.0.2 1.1.1.1 8.8.8.8 9.9.9.9", false)]
    [TestCase("12", false)]
    public void Servers_ShouldAcceptOnlyIpAddresses(string value, bool valid) => Assert.That(ContainerOptionsRules.Servers(value, out _), Is.EqualTo(valid));

    [TestCase("lab.example.org", true)]
    [TestCase("a.example.org b.example.org", true)]
    [TestCase("-bad.example.org", false)]
    [TestCase("bad_name.example", false)]
    [TestCase("evil.example,net1=x", false, Description = "une virgule n'ouvre pas une autre clé")]
    public void Domains_ShouldAcceptOnlyDnsNames(string value, bool valid) => Assert.That(ContainerOptionsRules.Domains(value, out _), Is.EqualTo(valid));

    [Test]
    public void Refusal_WhenAFeatureIsMountOrUnknown_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Features = ["mount"] }), Is.Not.Null, "mount : réservé au root de Proxmox");
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Features = ["nesting", "keyctl", "fuse", "nfs"] }), Is.Null);
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Console = "vnc" }), Is.Not.Null);
        });
    }

    [Test]
    public void Refusal_WhenIpv6IsStaticAndMalformed_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Ip6Mode = "static", Ip6Address = "2001:db8::5" }), Is.Not.Null, "sans préfixe");
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Ip6Mode = "static", Ip6Address = "10.0.0.5/24" }), Is.Not.Null, "IPv4");
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Ip6Mode = "static", Ip6Address = "2001:db8::5/64", Ip6Gateway = "nope" }), Is.Not.Null);
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Ip6Mode = "static", Ip6Address = "2001:db8::5/64", Ip6Gateway = "2001:db8::1" }), Is.Null);
            Assert.That(ContainerOptionsRules.Refusal(new UpdateContainerOptionsRequest { Ip6Mode = "weird" }), Is.Not.Null);
        });
    }

    [Test]
    public void Changes_WhenNothingDiffers_ShouldBeEmpty()
    {
        var raw = Raw(("swap", "512"), ("nameserver", "10.0.0.2"), ("features", "nesting=1"), ("net0", "name=eth0,bridge=vmbr0,ip6=dhcp"));
        var request = new UpdateContainerOptionsRequest { SwapMb = 512, Nameserver = "10.0.0.2", Features = ["nesting"], Ip6Mode = "dhcp" };

        Assert.That(ContainerOptionsRules.Changes(raw, request), Is.Empty);
    }

    [Test]
    public void Changes_WhenTheSameFeaturesAreWrittenInAnotherOrder_ShouldNotRewriteThem()
    {
        var raw = Raw(("features", "keyctl=1,fuse=1,nesting=1"));
        var request = new UpdateContainerOptionsRequest { Features = ["nesting", "fuse", "keyctl"] };

        Assert.That(ContainerOptionsRules.Changes(raw, request).ContainsKey("features"), Is.False);
    }

    [Test]
    public void Changes_WhenSettingsChange_ShouldWriteOnlyThemAndKeepUnknownFeaturesAndMount()
    {
        var raw = Raw(("features", "nesting=1,mount=nfs,force_rw_sys=1"), ("net0", "name=eth0,bridge=vmbr0,ip=dhcp,firewall=1"), ("nameserver", "10.0.0.2"));
        var request = new UpdateContainerOptionsRequest
        {
            SwapMb = 2048, Nameserver = "", Searchdomain = "lab.example.org", Features = ["keyctl", "fuse", "nfs"], Ip6Mode = "static",
            Ip6Address = "2001:db8::5/64", Ip6Gateway = "2001:db8::1", Console = "shell"
        };

        var changes = ContainerOptionsRules.Changes(raw, request);

        Assert.Multiple(() =>
        {
            Assert.That(changes["swap"], Is.EqualTo("2048"));
            Assert.That(changes["nameserver"], Is.Null, "vide : la clé est retirée (celui de l'hôte)");
            Assert.That(changes["searchdomain"], Is.EqualTo("lab.example.org"));
            Assert.That(changes["features"], Is.EqualTo("keyctl=1,fuse=1,mount=nfs,force_rw_sys=1"), "mount et l'option inconnue gardés");
            Assert.That(changes["net0"], Is.EqualTo("name=eth0,bridge=vmbr0,ip=dhcp,firewall=1,ip6=2001:db8::5/64,gw6=2001:db8::1"), "le reste de la carte gardé");
            Assert.That(changes["cmode"], Is.EqualTo("shell"));
        });
    }

    [Test]
    public void Changes_WhenFeaturesAreAllUnticked_ShouldRemoveTheKeyUnlessMountRemains()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.Changes(Raw(("features", "nesting=1")), new UpdateContainerOptionsRequest()).GetValueOrDefault("features", "x"), Is.Null);
            Assert.That(ContainerOptionsRules.Changes(Raw(("features", "nesting=1,mount=cifs")), new UpdateContainerOptionsRequest())["features"], Is.EqualTo("mount=cifs"));
        });
    }

    [Test]
    public void Changes_WhenAFeatureIsWrittenOffExplicitly_ShouldNotCountItAsAChange()
    {
        // "keyctl=0" written by hand means "no keyctl": nothing to save (otherwise Save stays enabled, and a privileged one goes to root).
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.Changes(Raw(("features", "keyctl=0")), new UpdateContainerOptionsRequest()), Is.Empty);
            Assert.That(ContainerOptionsRules.Changes(Raw(("features", "nesting=0,mount=cifs")), new UpdateContainerOptionsRequest { Features = [] }), Is.Empty);
            Assert.That(ContainerOptionsRules.Changes(Raw(("features", "fuse=0,nesting=1")), new UpdateContainerOptionsRequest { Features = ["nesting"] }), Is.Empty);
        });
    }

    [Test]
    public void FeaturesLine_WhenNfsIsTickedOrUnticked_ShouldOnlyTouchNfsInMount()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.FeaturesLine("nesting=1", ["nesting", "nfs"]), Is.EqualTo("nesting=1,mount=nfs"));
            Assert.That(ContainerOptionsRules.FeaturesLine("mount=nfs;cifs,mknod=1", []), Is.EqualTo("mount=cifs,mknod=1"), "cifs et option inconnue gardés");
            Assert.That(ContainerOptionsRules.FeaturesLine("mount=cifs", ["nfs"]), Is.EqualTo("mount=cifs;nfs"), "nfs ajouté à la suite");
            Assert.That(ContainerOptionsRules.FeaturesLine("mount=nfs", []), Is.Null, "plus aucun type : plus de mount");
            Assert.That(ContainerOptionsRules.FeaturesLine("mount=nfs;cifs", ["nfs"]), Is.EqualTo("mount=nfs;cifs"), "nfs déjà là : l'ordre de Proxmox est gardé");
            Assert.That(ContainerOptionsRules.Changes(Raw(("features", "mount=nfs;cifs"), ("swap", "512")), new UpdateContainerOptionsRequest { SwapMb = 1024, Features = ["nfs"] }).ContainsKey("features"),
                Is.False, "un mount inchangé n'est pas réécrit (Proxmox refuse features à un jeton sur un conteneur privilégié)");
        });
    }

    [Test]
    public void NfsRefusal_WhenNfsIsAddedOnAnUnprivilegedContainer_ShouldRefuse()
    {
        var unprivileged = Raw(("unprivileged", "1"));
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.NfsRefusal(unprivileged, ["nfs"]), Is.Not.Null);
            Assert.That(ContainerOptionsRules.NfsRefusal(unprivileged, ["nesting"]), Is.Null);
            Assert.That(ContainerOptionsRules.NfsRefusal(Raw(("unprivileged", "1"), ("features", "mount=nfs")), ["nfs"]), Is.Null, "déjà là : rien de nouveau");
            Assert.That(ContainerOptionsRules.NfsRefusal(Raw(), ["nfs"]), Is.Null, "privilégié");
        });
    }

    [TestCase("nesting=1,keyctl=1,mount=nfs;cifs,mknod=1,force_rw_sys=0", null)]
    [TestCase("nesting=1,lxcfs=1", "lxcfs")]
    [TestCase("mount=ext4", "mount")]
    [TestCase("mount=nfs;cifs;nfs", "mount")]
    [TestCase("fuse=yes", "fuse")]
    public void UnknownFeatureOption_ShouldNameWhatTheScriptCannotWrite(string line, string? expected) =>
        Assert.That(ContainerOptionsRules.UnknownFeatureOption(Raw(("features", line))), Is.EqualTo(expected));

    [Test]
    public void Changes_WhenIpv6GoesBackToNone_ShouldDropIp6AndGw6()
    {
        var changes = ContainerOptionsRules.Changes(Raw(("net0", "name=eth0,bridge=vmbr0,ip6=2001:db8::5/64,gw6=2001:db8::1")), new UpdateContainerOptionsRequest { Ip6Mode = "none" });

        Assert.That(changes["net0"], Is.EqualTo("name=eth0,bridge=vmbr0"));
    }

    [Test]
    public void Form_WhenSomeKeysAreRemoved_ShouldListThemInDelete()
    {
        var form = ContainerOptionsRules.Form(new Dictionary<string, string?> { ["swap"] = "0", ["searchdomain"] = null, ["nameserver"] = null });

        Assert.Multiple(() =>
        {
            Assert.That(form["swap"], Is.EqualTo("0"));
            Assert.That(form["delete"], Is.EqualTo("nameserver,searchdomain"));
            Assert.That(form.ContainsKey("nameserver"), Is.False);
        });
    }

    [Test]
    public void RootOnlyFeature_WhenATokenChangesSomethingElseThanNesting_ShouldNameIt()
    {
        var unprivileged = Raw(("unprivileged", "1"), ("features", "nesting=1,keyctl=1"));
        var privileged = Raw(("features", "nesting=1"));
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.RootOnlyFeature(unprivileged, ["keyctl"]), Is.Null, "nesting retiré : permis");
            Assert.That(ContainerOptionsRules.RootOnlyFeature(unprivileged, ["nesting", "keyctl"]), Is.Null, "rien ne change");
            Assert.That(ContainerOptionsRules.RootOnlyFeature(unprivileged, ["nesting"]), Is.EqualTo("keyctl"), "keyctl retiré");
            Assert.That(ContainerOptionsRules.RootOnlyFeature(unprivileged, ["nesting", "keyctl", "fuse"]), Is.EqualTo("fuse"));
            Assert.That(ContainerOptionsRules.RootOnlyFeature(privileged, ["nesting"]), Is.Null);
            Assert.That(ContainerOptionsRules.RootOnlyFeature(privileged, []), Is.EqualTo("nesting"), "privilégié : aucune fonction");
            Assert.That(ContainerOptionsRules.RootOnlyFeature(privileged, ["nesting", "nfs"]), Is.EqualTo("nfs"));
            Assert.That(ContainerOptionsRules.NeedsRoot(unprivileged, ["keyctl"]), Is.False, "nesting retiré : jeton");
            Assert.That(ContainerOptionsRules.NeedsRoot(unprivileged, ["nesting", "fuse"]), Is.True);
        });
    }

    [Test]
    public void Changes_WhenOnlySwapChangesAndIp6IsManual_ShouldNotTouchNet0()
    {
        var raw = Raw(("swap", "512"), ("net0", "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,ip6=manual,firewall=1"));
        var changes = ContainerOptionsRules.Changes(raw, new UpdateContainerOptionsRequest { SwapMb = 1024, Ip6Mode = "none" });
        Assert.Multiple(() =>
        {
            Assert.That(changes["swap"], Is.EqualTo("1024"));
            Assert.That(changes.ContainsKey("net0"), Is.False);
        });
    }

    [Test]
    public void Changes_WhenIp6IsStaticAndUnchanged_ShouldNotTouchNet0()
    {
        var raw = Raw(("net0", "name=eth0,bridge=vmbr0,ip6=2001:db8::5/64,gw6=2001:db8::1,firewall=1"));
        var changes = ContainerOptionsRules.Changes(raw, new UpdateContainerOptionsRequest { Ip6Mode = "static", Ip6Address = " 2001:db8::5/64 ", Ip6Gateway = "2001:db8::1" });
        Assert.That(changes.ContainsKey("net0"), Is.False);
    }

    [Test]
    public void FeatureLabels_WhenNfsIsAFeature_ShouldNotRepeatItAsAMount()
    {
        var nfsOnly = ContainerOptionsRules.Read(Raw(("features", "nesting=1,mount=nfs")));
        var both = ContainerOptionsRules.Read(Raw(("features", "mount=nfs;cifs")));
        var cifs = ContainerOptionsRules.Read(Raw(("features", "mount=cifs")));
        Assert.Multiple(() =>
        {
            Assert.That(ContainerOptionsRules.FeatureLabels(nfsOnly), Is.EqualTo(new[] { "nesting", "nfs" }));
            Assert.That(ContainerOptionsRules.FeatureLabels(both), Is.EqualTo(new[] { "nfs", "mount cifs" }));
            Assert.That(ContainerOptionsRules.FeatureLabels(cifs), Is.EqualTo(new[] { "mount cifs" }));
        });
    }
}
