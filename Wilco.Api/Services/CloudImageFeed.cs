using System.Collections.Concurrent;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>Date of the latest image published on the official site (Templates page: "image of 14/10").</summary>
public interface ICloudImageFeed
{
    /// <summary>Date of the latest published image, null if it could not be read.</summary>
    Task<DateOnly?> PublishedAsync(CloudImage image, CancellationToken ct);

    /// <summary>
    ///     Page of an official image site (version index, checksum file), over HTTPS, at the configured reading timeout; null if
    ///     it could not be read.
    /// </summary>
    Task<string?> ReadTextAsync(string url, CancellationToken ct);
}

/// <summary>
///     Reading of the date from the Last-Modified header of the official address (HEAD request, no data downloaded), kept in memory for the
///     configured time (Settings › Cloud-init templates: image dates read again every); a failure is kept too, so as not to slow down the page.
/// </summary>
internal sealed class HttpCloudImageFeed(IHttpClientFactory http, ISettingsService settings, TimeProvider time, ILogger<HttpCloudImageFeed> logger)
    : ICloudImageFeed
{
    public const string HttpClientName = "cloud-images";

    private readonly ConcurrentDictionary<string, (DateOnly? Date, DateTimeOffset ReadAt)> _Cache = new(StringComparer.Ordinal);

    public async Task<DateOnly?> PublishedAsync(CloudImage image, CancellationToken ct)
    {
        var age = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(ModelesSettings.FeedHours)));
        if (_Cache.TryGetValue(image.Id, out var cached) && time.GetUtcNow() - cached.ReadAt < age)
            return cached.Date;

        DateOnly? date = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(2, settings.GetInteger(ModelesSettings.FeedTimeoutSeconds))));
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Head, image.Url);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.IsSuccessStatusCode && response.Content.Headers.LastModified is { } modified)
                date = DateOnly.FromDateTime(modified.UtcDateTime);
            else
                logger.LogInformation("Date de l'image {Image} illisible : HTTP {Status}", image.Id, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogInformation("Date de l'image {Image} illisible : {Message}", image.Id, ex.Message);
        }

        _Cache[image.Id] = (date, time.GetUtcNow());
        return date;
    }

    public async Task<string?> ReadTextAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(2, settings.GetInteger(ModelesSettings.FeedTimeoutSeconds))));
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var response = await client.GetAsync(uri, timeout.Token);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync(timeout.Token);
            logger.LogInformation("Page {Url} illisible : HTTP {Status}", url, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogInformation("Page {Url} illisible : {Message}", url, ex.Message);
        }

        return null;
    }
}

/// <summary>Demo (Ui:Edition "Demo"): plausible dates, a few days before today, without calling the Internet.</summary>
internal sealed class DemoCloudImageFeed(TimeProvider time) : ICloudImageFeed
{
    /// <summary>Age of the latest image of each demo image, in days.</summary>
    internal static int AgeDays(string imageId) => imageId switch
    {
        "debian-12" => 6,
        "ubuntu-2404" => 3,
        "rocky-9" => 11,
        _ => 5
    };

    public Task<DateOnly?> PublishedAsync(CloudImage image, CancellationToken ct) =>
        Task.FromResult<DateOnly?>(DateOnly.FromDateTime(time.GetLocalNow().DateTime).AddDays(-AgeDays(image.Id)));

    /// <summary>Demo: no page read (the demo's versions and checksums are simulated by <see cref="DemoReadyImageIndex" />).</summary>
    public Task<string?> ReadTextAsync(string url, CancellationToken ct) => Task.FromResult<string?>(null);
}
