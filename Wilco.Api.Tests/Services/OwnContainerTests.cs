using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class OwnContainerTests
{
    private static readonly string _Id = new('a', 64);

    [Test]
    public void Of_WhenDockerMountsTheHostname_ShouldGiveTheIdentifierOfTheContainer()
    {
        var mounts = $"611 600 0:52 / / rw - overlay overlay rw\n612 600 8:1 /{new string('b', 64)}/containers/{_Id}/hostname /etc/hostname rw - ext4 /dev/sda1 rw\n";

        Assert.That(OwnContainer.Of(mounts), Is.EqualTo(_Id));
    }

    [TestCase("")]
    [TestCase("612 600 8:1 / /etc/hostname rw - ext4 /dev/sda1 rw\n")]
    [TestCase("611 600 0:52 / / rw - overlay overlay rw\n")]
    public void Of_WhenOutsideDocker_ShouldBeNull(string mounts) => Assert.That(OwnContainer.Of(mounts), Is.Null);
}
