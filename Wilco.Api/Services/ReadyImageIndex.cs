using System.Collections.Concurrent;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Versions of the official cloud images (vendors' index pages) and checksum files.</summary>
public interface IReadyImageIndex
{
    /// <summary>Offered versions, vendor by vendor ("Ready to use: official cloud images" setting).</summary>
    Task<IReadOnlyList<ReadyImageVersion>> VersionsAsync(CancellationToken ct);

    /// <summary>Official checksum file (SHA256SUMS, SHA512SUMS, CHECKSUM); refusal if unreadable.</summary>
    Task<string> ChecksumsAsync(ReadyImageVersion version, CancellationToken ct);
}

/// <summary>
///     Index pages and checksums read by the official image reader (<see cref="ICloudImageFeed.ReadTextAsync" />, HTTPS, certificate
///     checked); versions kept in memory for the duration of "image dates read again every", an unreadable index is skipped (its vendor
///     is not offered).
/// </summary>
internal sealed class ReadyImageIndex(ICloudImageFeed feed, ISettingsService settings, TimeProvider time) : IReadyImageIndex
{
    private readonly ConcurrentDictionary<string, (IReadOnlyList<ReadyImageVersion> Versions, DateTimeOffset ReadAt)> _Cache = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ReadyImageVersion>> VersionsAsync(CancellationToken ct)
    {
        var keep = (int)settings.GetInteger(ModelesSettings.ReadyVersions);
        var age = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(ModelesSettings.FeedHours)));
        var sources = ReadyTemplateRules.ParseSources(settings.GetText(ModelesSettings.ReadySources));
        var read = await Task.WhenAll(sources.Select(async source =>
        {
            var key = $"{source.IndexUrl}|{source.ImagePath}|{keep}";
            if (_Cache.TryGetValue(key, out var cached) && time.GetUtcNow() - cached.ReadAt < age)
                return cached.Versions;
            var html = await feed.ReadTextAsync(source.IndexUrl, ct);
            if (html is null)
                return [];
            var versions = ReadyTemplateRules.ParseVersions(source, html, keep);
            _Cache[key] = (versions, time.GetUtcNow());
            return versions;
        }));
        return [.. read.SelectMany(v => v)];
    }

    public async Task<string> ChecksumsAsync(ReadyImageVersion version, CancellationToken ct) =>
        await feed.ReadTextAsync(version.ChecksumUrl, ct) ?? throw ApiException.InvalidState(F(Messages.Ready_Error_ChecksumRead, version.ChecksumUrl, "HTTP"));
}

/// <summary>Demo (Ui:Edition "Demo"): plausible versions and checksums, without any Internet call.</summary>
internal sealed class DemoReadyImageIndex(ISettingsService settings) : IReadyImageIndex
{
    public Task<IReadOnlyList<ReadyImageVersion>> VersionsAsync(CancellationToken ct)
    {
        IReadOnlyList<ReadyImageVersion> versions =
        [
            .. ReadyTemplateRules.ParseSources(settings.GetText(ModelesSettings.ReadySources)).SelectMany(s => s.Family switch
            {
                "debian" => [new ReadyImageVersion(s, "13", "trixie"), new ReadyImageVersion(s, "12", "bookworm")],
                "ubuntu" => [new ReadyImageVersion(s, "24.04")],
                _ => new[] { new ReadyImageVersion(s, "9") }
            })
        ];
        return Task.FromResult(versions);
    }

    public Task<string> ChecksumsAsync(ReadyImageVersion version, CancellationToken ct) =>
        Task.FromResult($"{new string('a', 64)}  {version.FileName}\n");
}
