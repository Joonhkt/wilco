using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Mount point of a container: free number, refused path (system, already mounted, bind), configuration line.</summary>
[TestFixture]
public sealed class MountPointRulesTests
{
    [Test]
    public void NextKey_WhenSomeAreTaken_ShouldGiveTheFirstFree()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MountPointRules.NextKey(["rootfs", "net0"]), Is.EqualTo("mp0"));
            Assert.That(MountPointRules.NextKey(["mp0", "mp2"]), Is.EqualTo("mp1"));
            Assert.That(MountPointRules.NextKey(Enumerable.Range(0, 256).Select(i => $"mp{i}")), Is.Null);
        });
    }

    [TestCase("/srv/data", null)]
    [TestCase("/srv/data/", null)]
    [TestCase("/var/lib/docker", null)]
    [TestCase("/etc", "système")]
    [TestCase("/etc/ssl", "système")]
    [TestCase("/usr/local", "système")]
    [TestCase("/", "système")]
    [TestCase("srv/data", "chemin")]
    [TestCase("/srv/../etc", "chemin")]
    [TestCase("/srv/da,ta", "chemin")]
    [TestCase("/srv/da ta", "chemin")]
    [TestCase("/srv//data", "chemin")]
    [TestCase("", "chemin")]
    public void PathRefusal_ShouldRefuseSystemAndUnsafePaths(string path, string? expected)
    {
        var refusal = MountPointRules.PathRefusal(path, []);

        if (expected is null)
            Assert.That(refusal, Is.Null);
        else
            Assert.That(refusal, Does.Contain(expected == "système" ? "système" : "chemin").IgnoreCase);
    }

    [Test]
    public void PathRefusal_WhenThePathIsAlreadyMounted_ShouldRefuse() =>
        Assert.That(MountPointRules.PathRefusal("/srv/data", ["/srv/data/"]), Does.Contain("déjà"));

    [Test]
    public void Refusal_WhenTheStorageIsAHostFolder_ShouldRefuseTheBind()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MountPointRules.Refusal(new AddMountPointRequest { Storage = "/srv/host", SizeGb = 5, Path = "/srv/data" }, []), Is.Not.Null, "bind : jamais");
            Assert.That(MountPointRules.Refusal(new AddMountPointRequest { Storage = "nas-ct", SizeGb = 0, Path = "/srv/data" }, []), Is.Not.Null);
            Assert.That(MountPointRules.Refusal(new AddMountPointRequest { Storage = "nas-ct", SizeGb = 50, Path = "/srv/data" }, []), Is.Null);
        });
    }

    [Test]
    public void Value_ShouldWriteStorageSizePathAndTheTickedOptions()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MountPointRules.Value(new AddMountPointRequest { Storage = "nas-ct", SizeGb = 50, Path = "/srv/data/", Backup = true, Acl = true }), Is.EqualTo("nas-ct:50,mp=/srv/data,backup=1,acl=1"));
            Assert.That(MountPointRules.Value(new AddMountPointRequest { Storage = "local-lvm", SizeGb = 8, Path = "/srv/x", Backup = false, ReadOnly = true, Quota = true }), Is.EqualTo("local-lvm:8,mp=/srv/x,ro=1,quota=1"));
        });
    }

    [TestCase("mp0", true)]
    [TestCase("mp255", true)]
    [TestCase("mp256", false)]
    [TestCase("mp01", false)]
    [TestCase("rootfs", false)]
    public void IsKey_ShouldAcceptMp0ToMp255(string key, bool valid) => Assert.That(MountPointRules.IsKey(key), Is.EqualTo(valid));
}
