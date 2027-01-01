namespace Wilco.Api.Tests.Connecteur;

/// <summary>LXC template of the connector (deploy/connecteur/lxc/Dockerfile): what Proxmox expects of a Debian 13 container.</summary>
[TestFixture]
public sealed class ConnecteurLxcImageTests
{
    private static string Dockerfile()
    {
        var racine = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (racine is not null && !File.Exists(Path.Combine(racine.FullName, "Wilco.slnx")))
            racine = racine.Parent;
        var chemin = racine is null ? "" : Path.Combine(racine.FullName, "deploy", "connecteur", "lxc", "Dockerfile");
        if (!File.Exists(chemin))
            Assert.Ignore("Dockerfile absent");
        return File.ReadAllText(chemin);
    }

    // "pct exec" sets PATH=/sbin:/bin:/usr/sbin:/usr/bin: a command in /usr/local/bin only is "not found".
    [Test]
    public void Dockerfile_WhenCommandIsCalledByPctExec_ShouldPutItInUsrBin() =>
        Assert.That(Dockerfile(), Does.Match(@"/usr/bin/wilco-connecteur\b"));

    // The network belongs to ifupdown: waiting for systemd-networkd, enabled by the Debian 13 presets, holds the service for 2 minutes.
    [Test]
    public void Dockerfile_WhenNetworkIsSetByProxmox_ShouldMaskTheNetworkdWait() =>
        Assert.That(Dockerfile(), Does.Match(@"systemctl mask [^\n]*systemd-networkd-wait-online\.service"));
}
