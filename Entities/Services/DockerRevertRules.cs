using System.Text;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>An image in use before the update: the service, its image (tag), the image hash (ID) and its registry digest (may be missing).</summary>
public sealed record DockerPreviousImage(string Service, string Image, string Id, string Digest)
{
    /// <summary>What gets pinned: the digest (pulled from the registry if the local image is gone), otherwise the hash of the local image.</summary>
    public string Pin => Digest.Length > 0 ? Digest : Id;
}

/// <summary>
///     Pure core of "Roll back to the previous version": reads the images noted before an update
///     (<see cref="DockerCommands.Snapshot" />) and writes the compose override that pins them. Nothing coming from the host is reused
///     without being validated. Tested.
/// </summary>
public static partial class DockerRevertRules
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\z")]
    private static partial Regex ServiceName();

    [GeneratedRegex(@"^sha256:[0-9a-f]{64}\z")]
    private static partial Regex ImageId();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/:-]{0,254}@sha256:[0-9a-f]{64}\z")]
    private static partial Regex ImageDigest();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/:@-]{0,254}\z")]
    private static partial Regex ImageName();

    /// <summary>Reads "service|image|ID|digest" (one line per container); unreadable or invalid line ignored, a service only once (the first).</summary>
    public static IReadOnlyList<DockerPreviousImage> Parse(string? output)
    {
        var found = new List<DockerPreviousImage>();
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            if (parts.Length != 4)
                continue;
            var (service, image, id, digest) = (parts[0].Trim(), parts[1].Trim(), parts[2].Trim(), parts[3].Trim());
            if (!ServiceName().IsMatch(service) || !ImageId().IsMatch(id) || (digest.Length > 0 && !ImageDigest().IsMatch(digest))
                || (image.Length > 0 && !ImageName().IsMatch(image)) || found.Any(f => f.Service == service))
                continue;
            found.Add(new DockerPreviousImage(service, image, id, digest));
        }

        return found;
    }

    /// <summary>
    ///     Did an image really change between before and after the update? Yes if a service has another image hash, or if a
    ///     service disappeared or appeared; no if everything is identical (nothing new pulled).
    /// </summary>
    public static bool Changed(IReadOnlyCollection<DockerPreviousImage> before, IReadOnlyCollection<DockerPreviousImage> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return before.Count != after.Count || before.Any(b => after.FirstOrDefault(a => a.Service == b.Service) is not { } a || a.Id != b.Id);
    }

    /// <summary>Short hash to display ("sha256:" removed, 12 characters), for the ID as for a digest.</summary>
    public static string Short(string pin)
    {
        var hash = pin[(pin.LastIndexOf("sha256:", StringComparison.Ordinal) is var at and >= 0 ? at + 7 : 0)..];
        return hash[..Math.Min(12, hash.Length)];
    }

    /// <summary>
    ///     Pinned reference of a service: the digest preceded by the original tag ("nginx:1.20@sha256:…"), so that the list still shows
    ///     the version; without tag or digest, the image hash as is.
    /// </summary>
    public static string PinReference(DockerPreviousImage item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var at = item.Digest.IndexOf('@', StringComparison.Ordinal);
        if (at < 0 || item.Image.Contains('@', StringComparison.Ordinal) || item.Image.LastIndexOf(':') <= item.Image.LastIndexOf('/'))
            return item.Pin;
        var tagged = item.Image + item.Digest[at..];
        return ImageDigest().IsMatch(tagged) ? tagged : item.Pin;
    }

    /// <summary>Text of the override: each service keeps the noted image. Only already validated names and references go into it.</summary>
    public static string Override(IEnumerable<DockerPreviousImage> previous)
    {
        var text = new StringBuilder("services:\n");
        foreach (var item in previous.Where(p => ServiceName().IsMatch(p.Service) && (ImageId().IsMatch(p.Pin) || ImageDigest().IsMatch(p.Pin))))
            text.Append("  ").Append(item.Service).Append(":\n    image: ").Append(PinReference(item)).Append('\n');
        return text.ToString();
    }
}
