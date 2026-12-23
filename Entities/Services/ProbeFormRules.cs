using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>What the probe form reads back from its conditions: expected response code, maximum time, and the other conditions as is.</summary>
public sealed record ProbeFormSplit(int? StatusCode, int? MaxMs, IReadOnlyList<string> More);

/// <summary>Pure core of the probe form: splits the saved conditions into fields, without adding anything at the next save.</summary>
public static class ProbeFormRules
{
    private const string StatusEquals = "[STATUS] == ";
    private const string ResponseTimeLess = "[RESPONSE_TIME] < ";

    /// <summary>
    ///     A web probe without a condition offers "[STATUS] == 200". With conditions, the expected code is only that of the field if one is
    ///     "[STATUS] == n"; another condition on the code ("[STATUS] &lt; 400") stays in the others and the field stays empty, otherwise a
    ///     save would add "[STATUS] == 200" and turn a redirect into an outage.
    /// </summary>
    public static ProbeFormSplit Split(ProbeType type, IReadOnlyList<string> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var web = type is ProbeType.Http or ProbeType.WebSocket;
        int? status = null;
        int? maxMs = null;
        List<string> more = [];
        foreach (var condition in conditions)
            if (condition.StartsWith(StatusEquals, StringComparison.Ordinal) && int.TryParse(condition[StatusEquals.Length..], CultureInfo.InvariantCulture, out var code))
                status = code;
            else if (condition.StartsWith(ResponseTimeLess, StringComparison.Ordinal) && int.TryParse(condition[ResponseTimeLess.Length..], CultureInfo.InvariantCulture, out var ms))
                maxMs = ms;
            else
                more.Add(condition);
        return new ProbeFormSplit(web && (conditions.Count == 0 || status is not null) ? status ?? 200 : null, maxMs, more);
    }
}
