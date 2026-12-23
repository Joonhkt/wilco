using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the Docker page (code-behind <c>DockerPage.razor.cs</c>): datacenter tab, starting view, shape of each row, "⋯"
///     menu, stack counts, gauge of a stack. Tested.
/// </summary>
public static partial class DockerPageRules
{
    /// <summary>
    ///     Displayed image of a container: its name ("redis:7"); "local image" when Docker only gives the hash (image removed or renamed
    ///     since the container was created: docker ps then writes "sha256:98c6…", 64 unreadable characters).
    /// </summary>
    public static string ImageLabel(string? image) =>
        IsImageDigest(image) ? Messages.Docker_Image_Local : image ?? "";

    /// <summary>Tooltip of the image: the name as is, or for a hash "Unnamed local image: sha256:98c6ca8f397f" (12 characters).</summary>
    public static string ImageTitle(string? image) =>
        IsImageDigest(image) ? string.Format(CultureInfo.CurrentCulture, Messages.Docker_Image_LocalTitle, ShortDigest(image!)) : image ?? "";

    /// <summary>"sha256:&lt;hex&gt;" or the hexadecimal alone (12 characters at least): a hash, not an image name.</summary>
    public static bool IsImageDigest(string? image) => image is not null && ImageDigest().IsMatch(image.Trim());

    private static string ShortDigest(string image)
    {
        var hex = image.Trim();
        hex = hex.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? hex[7..] : hex;
        return "sha256:" + hex[..Math.Min(12, hex.Length)];
    }

    [System.Text.RegularExpressions.GeneratedRegex("^(sha256:)?[0-9a-f]{12,64}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ImageDigest();

    /// <summary>Datacenter of the open tab (or the only one); null on "All".</summary>
    public static string? TabDatacenter(IReadOnlyList<string> tabIds, string selectedId, bool isAll)
    {
        ArgumentNullException.ThrowIfNull(tabIds);
        return tabIds.Count == 1 ? tabIds[0] : isAll ? null : selectedId;
    }

    /// <summary>"All" tab: chosen, or a single datacenter to show.</summary>
    public static bool IsAll(string selectedId, string allId, int tabCount) => selectedId == allId || tabCount <= 1;

    /// <summary>Opening view: the one remembered in the browser (By host, Containers only); stacks first otherwise.</summary>
    public static string InitialView(string? remembered) =>
        remembered is null || remembered == DockerViewRules.ByStack || remembered == "piles" ? DockerViewRules.ByStack : remembered == DockerViewRules.ByHost ? remembered : "";

    /// <summary>Forced variant under the chevron of Stop and Restart; null for Start.</summary>
    public static DockerAction? Forced(DockerAction action) => action switch
    {
        DockerAction.Stop => DockerAction.Kill,
        DockerAction.Restart => DockerAction.ForceRestart,
        _ => null
    };

    /// <summary>Stacks of a connection candidate: all its stacks, or the only one known.</summary>
    public static string CandidateStacks(DockerCandidateDto candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return candidate.Projects.Count > 0 ? DockerViewRules.CandidateStacks(candidate.Projects) : candidate.Project ?? "";
    }

    /// <summary>Width of the gauge of a stack: a fraction from 0 to 1, clamped, as an integer percentage.</summary>
    public static string PileWidth(double fraction) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(Math.Clamp(fraction, 0, 1) * 100):0}%");

    /// <summary>"⋯" menu of a phone: what the bar does not show there, according to the rights.</summary>
    public static List<DockerAction> MenuActions(bool canPower, bool canConfigure)
    {
        var actions = new List<DockerAction>();
        if (canPower)
            actions.Add(DockerAction.Restart);
        if (canConfigure)
            actions.AddRange([DockerAction.Update, DockerAction.Remove]);
        return actions;
    }

    /// <summary>Classes of a row: greyed if the host is unreadable, otherwise highlighted if ticked; in a stack in Stacks view.</summary>
    public static string RowCss(bool stale, bool selected, string view, bool inStack) =>
        string.Join(' ', new[] { stale ? "dkc-stale" : selected ? "row-selected" : "", view == DockerViewRules.ByStack && inStack ? "dkp-in-pile" : "" }
            .Where(c => c.Length > 0));

    /// <summary>Stacks without container hidden: a "Running" filter alone, or a chosen image, does not keep them.</summary>
    public static bool HidesEmptyStacks(IReadOnlySet<string> states, string stopped, IReadOnlySet<string> images)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(images);
        return (states.Count > 0 && !states.Contains(stopped)) || images.Count > 0;
    }

    /// <summary>Stacks read from a host, those without container included: the same count as the host page.</summary>
    public static int StackCount(DockerHostReadDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read.Stacks.Select(s => s.Name).Concat(read.Containers.Select(c => c.Stack).OfType<string>()).Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>Stack names of the filter: stacks in alphabetical order, "no stack" (empty name) last.</summary>
    public static IReadOnlyList<string> StackNames(IEnumerable<string?> stacks, string noStack)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        return [.. stacks.Select(s => s ?? noStack).Distinct(StringComparer.Ordinal).OrderBy(s => s.Length == 0).ThenBy(s => s, StringComparer.Ordinal)];
    }

    /// <summary>"installed on 12/10/2026 · version of 03/10/2026": only the parts present.</summary>
    public static string JoinDates(string? installed, string? built) => string.Join(" · ", new[] { installed, built }.OfType<string>());
}
