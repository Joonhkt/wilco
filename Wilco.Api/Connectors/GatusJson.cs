using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Connectors;

/// <summary>Pure reading of the Gatus API responses (<c>/api/v1/endpoints/statuses</c>, <c>/uptimes/30d</c>).</summary>
internal static class GatusJson
{
    /// <summary>Probes of the status list: last result (success, date, duration in nanoseconds).</summary>
    public static IReadOnlyList<GatusEndpointDto> ReadStatuses(string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<GatusEndpointDto>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || JsonRead.Str(item, "name") is not { Length: > 0 } name)
                continue;
            var group = JsonRead.Str(item, "group") ?? "";
            bool healthy = true;
            DateTimeOffset? at = null;
            long ms = 0;
            int? certificateDays = null;
            DateTimeOffset? downSince = null;
            var downAtLeast = false;
            string? failed = null;
            if (item.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            {
                var last = results[results.GetArrayLength() - 1];
                healthy = last.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;
                if (JsonRead.Str(last, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    at = parsed;
                if (last.TryGetProperty("duration", out var d) && d.TryGetInt64(out var ns))
                    ms = ns / 1_000_000;
                if (last.TryGetProperty("certificateExpiration", out var expiration) && expiration.TryGetInt64(out var left) && left != 0)
                    certificateDays = (int)Math.Floor(left / 86_400_000_000_000d);
                if (!healthy)
                {
                    (downSince, downAtLeast) = DownSinceOf(results);
                    downSince ??= at;
                    failed = FailureOf(last);
                }
            }

            list.Add(new GatusEndpointDto
            {
                Key = JsonRead.Str(item, "key") ?? Entities.Services.GatusConfigRules.GatusKey(group, name), Name = name, Group = group, Healthy = healthy,
                LastCheck = at, LastDurationMs = ms, CertificateDays = certificateDays, DownSince = downSince, DownSinceAtLeast = downAtLeast, FailedCondition = failed
            });
        }

        return list;
    }

    /// <summary>Availability over 30 days: a number from 0 to 1; unreadable: null.</summary>
    public static double? ReadUptime(string body) =>
        double.TryParse(body.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 1 ? value : null;

    /// <summary>
    /// Start of the outage: timestamp of the first failure of the series of failures that ends at the last result.
    /// <c>AtLeast</c>: all the results read are failures, so the outage started at this date at the latest.
    /// </summary>
    public static (DateTimeOffset? Since, bool AtLeast) DownSinceOf(JsonElement results)
    {
        DateTimeOffset? since = null;
        var atLeast = true;
        for (var i = results.GetArrayLength() - 1; i >= 0; i--)
        {
            var result = results[i];
            if (result.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                atLeast = false;
                break;
            }
            if (JsonRead.Str(result, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                since = parsed;
        }

        return (since, atLeast);
    }

    /// <summary>First failed condition of a result ("conditionResults"), otherwise the first error ("errors").</summary>
    public static string? FailureOf(JsonElement result)
    {
        if (result.TryGetProperty("conditionResults", out var conditions) && conditions.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in conditions.EnumerateArray())
            {
                if (c.ValueKind == JsonValueKind.Object && !(c.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
                    && JsonRead.Str(c, "condition") is { Length: > 0 } text)
                    return text;
            }
        }

        if (result.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in errors.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } message)
                    return message;
            }
        }

        return null;
    }
}
