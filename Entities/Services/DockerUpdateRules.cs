using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>An examined image: its name, the digests kept on the host (RepoDigests) and that of the registry (empty: registry unreachable).</summary>
public sealed record DockerImageCheck(string Image, IReadOnlyList<string> Local, string Remote);

/// <summary>
///     Pure core of "Check for updates": which images have a more recent digest at the registry, and so which
///     stacks have an update. Compares digests, pulls nothing and restarts nothing. Tested.
/// </summary>
public static partial class DockerUpdateRules
{
    /// <summary>Output of the examination of an image: "image TAB local digests (spaces) TAB registry digest".</summary>
    private const char Separator = '\t';

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/:-]{0,254}\z")]
    private static partial Regex ImageName();

    [GeneratedRegex(@"sha256:[0-9a-f]{64}")]
    private static partial Regex Digest();

    /// <summary>Examinable image: a registry name with or without tag; an image fixed by digest ("@sha256") does not move.</summary>
    public static bool IsCheckable(string? image) =>
        !string.IsNullOrWhiteSpace(image) && !image.Contains('@', StringComparison.Ordinal) && !image.StartsWith("sha256:", StringComparison.Ordinal)
        && ImageName().IsMatch(image);

    /// <summary>Distinct images to examine for these containers, in the order received.</summary>
    public static IReadOnlyList<string> Images(IEnumerable<DockerContainerDto> containers) =>
        [.. containers.Select(c => c.Image).Where(IsCheckable).Distinct(StringComparer.Ordinal)];

    /// <summary>Reads the script output (<see cref="DockerCommands.CheckUpdates" />); an unreadable line is ignored.</summary>
    public static IReadOnlyList<DockerImageCheck> Parse(string? output)
    {
        var checks = new List<DockerImageCheck>();
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(Separator);
            if (parts.Length < 3 || parts[0].Length == 0)
                continue;
            var local = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Digested).OfType<string>().ToList();
            checks.Add(new DockerImageCheck(parts[0], local, Digested(parts[2]) ?? ""));
        }

        return checks;
    }

    private static string? Digested(string text) => Digest().Match(text) is { Success: true } match ? match.Value : null;

    /// <summary>
    ///     Update available: the registry gives a digest the host does not have. Image absent from the host or silent registry: no
    ///     sure answer, so no badge.
    /// </summary>
    public static bool HasUpdate(DockerImageCheck check) =>
        check.Remote.Length > 0 && check.Local.Count > 0 && !check.Local.Contains(check.Remote, StringComparer.Ordinal);

    /// <summary>The examinations without those of these images: once their stack is updated, the "update" badge must not remain (the result dates from before).</summary>
    public static IReadOnlyList<DockerImageCheck> Without(IEnumerable<DockerImageCheck> checks, IEnumerable<string> images)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(images);
        var updated = images.ToHashSet(StringComparer.Ordinal);
        return [.. checks.Where(c => !updated.Contains(c.Image))];
    }

    /// <summary>Stacks with at least one container having an image to update, sorted.</summary>
    public static IReadOnlyList<string> Stacks(IEnumerable<DockerContainerDto> containers, IEnumerable<DockerImageCheck> checks)
    {
        var updatable = checks.Where(HasUpdate).Select(c => c.Image).ToHashSet(StringComparer.Ordinal);
        return [.. containers.Where(c => c.Stack is { Length: > 0 } && updatable.Contains(c.Image)).Select(c => c.Stack!).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }
}
