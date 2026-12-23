using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker disk space and "Clean up" of a host.</summary>
[TestFixture]
public sealed class DockerDiskTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Disk_WhenSystemDfLines_ShouldSplitByFamily", Disk_WhenSystemDfLines_ShouldSplitByFamily),
            ("Prune_ShouldNeverTouchVolumesNorUsedImages", Prune_ShouldNeverTouchVolumesNorUsedImages),
            ("""ParseSize_WhenDockerSize_ShouldGiveBytes ("0B", 0L)""", () => ParseSize_WhenDockerSize_ShouldGiveBytes("0B", 0L)),
            ("""ParseSize_WhenDockerSize_ShouldGiveBytes ("20.48kB", 20480L)""", () => ParseSize_WhenDockerSize_ShouldGiveBytes("20.48kB", 20480L)),
            ("""ParseSize_WhenDockerSize_ShouldGiveBytes ("512MB", 512_000_000L)""", () => ParseSize_WhenDockerSize_ShouldGiveBytes("512MB", 512_000_000L)),
            ("""ParseSize_WhenDockerSize_ShouldGiveBytes ("1.5GB", 1_500_000_000L)""", () => ParseSize_WhenDockerSize_ShouldGiveBytes("1.5GB", 1_500_000_000L)),
            ("""ParseSize_WhenUnreadable_ShouldBeNull ("")""", () => ParseSize_WhenUnreadable_ShouldBeNull("")),
            ("""ParseSize_WhenUnreadable_ShouldBeNull ("abc")""", () => ParseSize_WhenUnreadable_ShouldBeNull("abc")),
            ("""ParseSize_WhenUnreadable_ShouldBeNull ("12XB")""", () => ParseSize_WhenUnreadable_ShouldBeNull("12XB")),
            ("Disk_WhenNoKnownLine_ShouldBeNull", Disk_WhenNoKnownLine_ShouldBeNull));

        void Disk_WhenSystemDfLines_ShouldSplitByFamily()
        {
            var disk = DockerOutput.Disk("Images|1.8GB|900MB (50%)\nContainers|12MB|0B (0%)\nLocal Volumes|640MB|0B (0%)\nBuild Cache|420MB|420MB\n");
            Assert.That(disk, Is.Not.Null);
            Assert.That(disk!.Images, Is.EqualTo(1_800_000_000L));
            Assert.That(disk.Containers, Is.EqualTo(12_000_000L));
            Assert.That(disk.Volumes, Is.EqualTo(640_000_000L));
            Assert.That(disk.BuildCache, Is.EqualTo(420_000_000L));
            Assert.That(disk.Total, Is.EqualTo(2_872_000_000L));
        }

        void Prune_ShouldNeverTouchVolumesNorUsedImages()
        {
            var script = DockerCommands.Prune().Script;
            Assert.That(script, Does.Contain("docker image prune -f"));
            Assert.That(script, Does.Contain("docker builder prune -f"));
            Assert.That(script, Does.Not.Contain("volume"));
            Assert.That(script, Does.Not.Contain(" -a"));
        }

        void ParseSize_WhenDockerSize_ShouldGiveBytes(string text, long expected) =>
            Assert.That(DockerOutput.ParseSize(text), Is.EqualTo(expected));

        void ParseSize_WhenUnreadable_ShouldBeNull(string text) =>
            Assert.That(DockerOutput.ParseSize(text), Is.Null);

        void Disk_WhenNoKnownLine_ShouldBeNull() =>
            Assert.That(DockerOutput.Disk("Cannot connect to the Docker daemon"), Is.Null);
    }
}
