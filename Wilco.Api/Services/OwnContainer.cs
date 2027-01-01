namespace Wilco.Api.Services;

/// <summary>Container that the core runs in: its full identifier, null outside Docker.</summary>
internal sealed record OwnContainer(string? Id)
{
    public static OwnContainer Read()
    {
        try
        {
            return new OwnContainer(Of(File.ReadAllText("/proc/self/mountinfo")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new OwnContainer(null as string);
        }
    }

    /// <summary>Docker mounts <c>/etc/hostname</c> from the folder of the container, named by its identifier (the last one of the path).</summary>
    internal static string? Of(string mounts) =>
        mounts.Split('\n').Select(l => l.Split(' ')).FirstOrDefault(l => l.Length > 4 && l[4] == "/etc/hostname")?[3]
            .Split('/').LastOrDefault(p => p.Length == 64 && p.All(char.IsAsciiHexDigit));
}
