using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Masked secrets: the preview, the diff and any output of a proxy (reason for a refusal, "haproxy -c") never
///     show, neither to the page, nor to the log, nor to the audit, nor to MCP: "stats auth", passwords and hashes of a userlist, Authorization
///     header, users of a basicAuth/digestAuth middleware, TLS keys (PEM block, key, password, token), account of an address
///     (http://compte:secret@…). The value becomes <see cref="Masked" />, the keyword stays (you see that a line is there, not what it says).
/// </summary>
public static partial class ReverseProxyEditRules
{
    public const string Masked = "••••";

    // HAProxy: "stats auth <compte>:<mot de passe>", "user <nom> password|insecure-password <secret>", any Authorization header.
    [GeneratedRegex(@"(\bstats\s+auth\s+).*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex StatsAuth();

    // The keywords of a "user" (groups, password, insecure-password) come in any order.
    [GeneratedRegex(@"(\buser\s+\S+\s+(?:\S+\s+)*?(?:insecure-)?password\s+).*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UserPassword();

    // Header name that carries a secret: Authorization, Proxy-Authorization, or a name ending with key, token, secret, password (X-Api-Key…).
    private const string SecretHeader = @"(?:(?:proxy-)?authorization|[\w-]*(?:api[-_]?key|[-_]key|[-_]token|[-_]secret|[-_]password|[-_]passwd))";

    // In the text: Authorization, bounded by a blank, a quote, ":" or a literal newline; the value follows.
    [GeneratedRegex(@"(?<=^|[\s""']|\\[rn])((?:proxy-)?authorization)(?=[\s""':\\]|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Authorization();

    // Health check (option httpchk, http-check send): a header with a secret name (X-Api-Key…) and its value; elsewhere "bk_api_key" or "hash-key"
    // stay readable.
    [GeneratedRegex(@"\b(?:httpchk|http-check)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HealthCheck();

    [GeneratedRegex(@"(?<=^|[\s""']|\\[rn])(" + SecretHeader + @")(?=[\s""':\\]|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CheckHeader();

    // "http-request set-header X-Api-Key valeur": the value goes, the name stays.
    [GeneratedRegex(@"(\b(?:set|add|replace)-header\s+[""']?" + SecretHeader + @"[""']?\s+).*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SetHeader();

    // "{ req.hdr(X-Api-Key) -m str valeur }": the value goes, the call stays.
    [GeneratedRegex(@"(\bhdr(?:_\w+)?\(\s*[""']?" + SecretHeader + @"[""']?\s*(?:,\s*-?\d+\s*)?\)).*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HeaderFetch();

    // YAML / TOML: a secret key and its value; "users:" (basicAuth, digestAuth) with its list.
    // A key that ends with password, secret, token or key also covers the headers (X-Api-Key: …) of a headers middleware.
    [GeneratedRegex(@"^(\s*-?\s*[""']?(?:[\w.\-]*(?:password|passwd|secret|token|key)|keyfile|passphrase)[""']?\s*[:=]\s*)(\S.*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretKey();

    [GeneratedRegex(@"^(\s*)(-\s*)?[""']?users[""']?\s*[:=]\s*(.*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Users();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PemBegin();

    [GeneratedRegex(@"-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PemEnd();

    [GeneratedRegex(@"://[^/\s:@""']+:[^/\s@""']+@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlAccount();

    /// <summary>Masked lines, in order (a PEM block or a "users:" list is followed from one line to the next).</summary>
    public static IReadOnlyList<string> MaskSecrets(IEnumerable<string> lines)
    {
        var result = new List<string>();
        var pem = false;
        int? users = null;
        foreach (var line in lines)
        {
            if (pem)
            {
                result.Add(Masked);
                pem = !PemEnd().IsMatch(line);
                continue;
            }

            if (PemBegin().IsMatch(line))
            {
                result.Add(line[..PemBegin().Match(line).Index] + Masked);
                pem = !PemEnd().IsMatch(line);
                continue;
            }

            var indent = line.Length - line.TrimStart().Length;
            if (users is { } at && line.Trim().Length > 0)
            {
                var item = line.TrimStart();
                if (indent > at || (indent == at && item.StartsWith('-')))
                {
                    result.Add(line[..indent] + (item.StartsWith('-') ? "- " : "") + Masked);
                    continue;
                }

                users = null;
            }

            if (Users().Match(line) is { Success: true } list)
            {
                var value = list.Groups[3].Value.Trim();
                if (value.Length == 0)
                {
                    users = indent;
                    result.Add(line);
                }
                else
                    result.Add(line[..list.Groups[3].Index] + Masked);
                continue;
            }

            result.Add(MaskLine(line));
        }

        return result;
    }

    /// <summary>A text (reason for a refusal, output of a command) masked line by line.</summary>
    public static string MaskSecrets(string? text) => string.Join('\n', MaskSecrets((text ?? "").Split('\n')));

    private static string MaskLine(string line)
    {
        foreach (var rule in new[] { StatsAuth(), UserPassword(), SetHeader() })
        {
            if (rule.Match(line) is { Success: true } match)
                return line[..(match.Groups[1].Index + match.Groups[1].Length)] + Masked;
        }

        if (HeaderFetch().Match(line) is { Success: true } fetch)
            return line[..(fetch.Groups[1].Index + fetch.Groups[1].Length)] + " " + Masked;

        if (SecretKey().Match(line) is { Success: true } key)
            return key.Groups[1].Value + Masked;

        if (Authorization().Match(line) is { Success: true } header)
            return line[..(header.Index + header.Length)] + " " + Masked;

        if (HealthCheck().IsMatch(line) && CheckHeader().Match(line) is { Success: true } named)
            return line[..(named.Index + named.Length)] + " " + Masked;
        return UrlAccount().Replace(line, "://" + Masked + "@");
    }
}
