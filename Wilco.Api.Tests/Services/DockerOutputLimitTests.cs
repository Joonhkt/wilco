using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class DockerOutputLimitTests
{
    private static async Task<List<string>> ReadAsync(string text, int maxLine)
    {
        var lines = new List<string>();
        await BoundedLines.ReadAsync(new StringReader(text), maxLine, line =>
        {
            lines.Add(line);
            return Task.CompletedTask;
        }, CancellationToken.None);
        return lines;
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Characters_WhenMegabytes_ShouldGiveTheCharacterLimit", () => { Characters_WhenMegabytes_ShouldGiveTheCharacterLimit(); return Task.CompletedTask; }),
            ("ReadAsync_WhenLinesEndWithCrLf_ShouldGiveEachLineWithoutTheEnd", ReadAsync_WhenLinesEndWithCrLf_ShouldGiveEachLineWithoutTheEnd),
            ("ReadAsync_WhenALineNeverEnds_ShouldStopAtTheLimit", () => { ReadAsync_WhenALineNeverEnds_ShouldStopAtTheLimit(); return Task.CompletedTask; }));

        void Characters_WhenMegabytes_ShouldGiveTheCharacterLimit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerOutputLimit.Characters(4), Is.EqualTo(4 * 1024 * 1024));
                Assert.That(DockerOutputLimit.Characters(0), Is.EqualTo(1024 * 1024));
            });
        }

        async Task ReadAsync_WhenLinesEndWithCrLf_ShouldGiveEachLineWithoutTheEnd()
        {
            var lines = await ReadAsync("services:\r\n  web:\n    image: nginx", 100);

            Assert.That(lines, Is.EqualTo(new[] { "services:", "  web:", "    image: nginx" }));
        }

        void ReadAsync_WhenALineNeverEnds_ShouldStopAtTheLimit() =>
            Assert.That(async () => await ReadAsync(new string('x', 20_000), 10_000), Throws.InstanceOf<InvalidDataException>());
    }
}
