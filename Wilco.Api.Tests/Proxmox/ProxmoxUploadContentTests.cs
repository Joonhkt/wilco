using System.Text;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Body of an ISO upload in the format pveproxy reads (PVE/APIServer/AnyEvent.pm): it looks for "--boundary" as written in
///     Content-Type, then "name="content" " and "name="filename"; filename="…" " in quotes.
/// </summary>
[TestFixture]
public sealed class ProxmoxUploadContentTests
{
    [Test]
    public async Task UploadContent_ShouldWriteTheBoundaryBareAndTheNamesQuoted()
    {
        using var file = new MemoryStream("ISO"u8.ToArray());
        using var content = ProxmoxClient.UploadContent([new("content", "iso")], "filename", "debian.iso", file, 3);

        var type = content.Headers.ContentType!.ToString();
        var boundary = content.Headers.ContentType.Parameters.Single(p => p.Name == "boundary").Value!;
        var body = Encoding.UTF8.GetString(await content.ReadAsByteArrayAsync());

        Assert.Multiple(() =>
        {
            Assert.That(type, Does.Not.Contain("\""), "frontière sans guillemets");
            Assert.That(body, Does.StartWith($"--{boundary}\r\nContent-Disposition: form-data; name=\"content\"\r\n\r\niso\r\n"));
            // pveproxy wants Content-Disposition right after the boundary for the file.
            Assert.That(body, Does.Contain($"--{boundary}\r\nContent-Disposition: form-data; name=\"filename\"; filename=\"debian.iso\"\r\n"));
            Assert.That(body, Does.Not.Contain("filename*"));
            Assert.That(body, Does.EndWith($"ISO\r\n--{boundary}--\r\n"));
            Assert.That(content.Headers.ContentLength, Is.EqualTo(Encoding.UTF8.GetByteCount(body)));
        });
    }
}
