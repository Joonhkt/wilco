using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Long upload: the rights are judged once more before the last piece.</summary>
[TestFixture]
public sealed class RecheckedUploadStreamTests
{
    [Test]
    public async Task Read_WhenTheRightsAreKept_ShouldPassEverything()
    {
        var asked = 0;
        await using var stream = new RecheckedUploadStream(new MemoryStream([1, 2, 3, 4, 5]), 5, _ => { asked++; return Task.FromResult(true); });
        using var copy = new MemoryStream();

        await stream.CopyToAsync(copy, 2);

        Assert.Multiple(() =>
        {
            Assert.That(copy.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5 }));
            Assert.That(asked, Is.EqualTo(1));
            Assert.That(stream.Refused, Is.False);
        });
    }

    [Test]
    public async Task Read_WhenTheRightsAreGone_ShouldCutBeforeTheLastPiece()
    {
        await using var stream = new RecheckedUploadStream(new MemoryStream([1, 2, 3, 4, 5]), 5, _ => Task.FromResult(false));
        using var copy = new MemoryStream();

        await Assert.ThrowsAsync<IOException>(async () => await stream.CopyToAsync(copy, 2));

        Assert.Multiple(() =>
        {
            Assert.That(stream.Refused, Is.True);
            Assert.That(copy.Length, Is.LessThan(5));
        });
    }
}
