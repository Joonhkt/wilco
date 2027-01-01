using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Command line of a package ready for the playbook: the real one (secrets as an Ansible variable), the displayed one (secrets masked), secrets to generate.</summary>
public sealed record AppPackageCommand(string Command, string Shown, IReadOnlyList<string> Secrets);

/// <summary>What the verification playbook returns: checksum of the downloaded archive, text of its manifest (null: missing), or why the manifest is unreadable.</summary>
public sealed record AppPackageCheck(string Sha256, string? Manifest, string? ManifestError = null);

/// <summary>
///     Application packages (pure core, tested): normalized SHA-256 checksum, validated manifest (fields, questions, systems, nothing in the
///     command that is not a question of the manifest), and the command line filled in with the answers. An answer contains only characters
///     that are safe for a command line; a secret is never written in the line: there it becomes <c>{{ package_secrets.nom }}</c>, which the
///     generic playbook fills in with the secret variable of the Semaphore task.
/// </summary>
public static partial class AppPackageRules
{
    /// <summary>First (machine, package) pair ticked twice (their answers would be read only once); null without a duplicate.</summary>
    public static (string Machine, long PackageId)? DuplicateChoice(IEnumerable<ClientAppChoice> choices)
    {
        var seen = new HashSet<(string, long)>();
        foreach (var choice in choices)
        {
            if (!seen.Add((choice.Machine, choice.PackageId)))
                return (choice.Machine, choice.PackageId);
        }

        return null;
    }

    /// <summary>Questions that are always known: name and address of the machine.</summary>
    public static IReadOnlyList<string> BuiltIns { get; } = ["machine", "address"];

    /// <summary>Checksum as 64 lowercase hexadecimal characters (spaces, hyphens and colons removed), or null if it is not one.</summary>
    public static string? NormalizeSha(string? text)
    {
        var sha = new string([.. (text ?? "").Where(c => !char.IsWhiteSpace(c) && c is not '-' and not ':')]).ToLowerInvariant();
        return Sha256Regex().IsMatch(sha) ? sha : null;
    }

    /// <summary>Download address: absolute http or https, without a template marker (the playbook receives it); null if valid.</summary>
    public static string? UrlError(string? url) =>
        ClientOperationRules.TemplateMarker(url) is { } marker ? F(Messages.ClientOps_Validation_JinjaMarker, marker)
        : Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.UserInfo.Length == 0
            ? null
            : Messages.AppPackage_Validation_Url;

    /// <summary>
    ///     Text of the manifest that Ansible would run as a template once on its server ("{{ lookup(…) }}"): refused when the package is added,
    ///     and at launch for a package saved before this check. Null if there is none.
    /// </summary>
    private static string? TemplateError(AppPackageManifest manifest)
    {
        var fields = new List<(string Field, string? Text)>
        {
            ("name", manifest.Name), ("version", manifest.Version), ("install", manifest.Install), ("update", manifest.Update)
        };
        fields.AddRange(manifest.Parameters.SelectMany(p => new (string, string?)[] { (p.Name, p.Label), (p.Name, p.Default) }));
        foreach (var (field, text) in fields)
        {
            if (ClientOperationRules.TemplateMarker(text) is { } marker)
                return F(Messages.ClientOps_Validation_JinjaMarkerField, field, marker);
        }

        return null;
    }

    /// <summary>Reason that prevents adding a package (address then checksum); null if both are valid.</summary>
    public static string? AddError(string? url, string? sha) =>
        UrlError(url) ?? (NormalizeSha(sha) is null ? Messages.AppPackage_Validation_Sha : null);

    /// <summary>Marker of the archive's SHA-256 checksum in the verification playbook log (followed by 64 hexadecimal characters).</summary>
    public const string ShaMarker = "WILCO_PAQUET_SHA256=";

    /// <summary>Marker of the archive's <c>manifest.yaml</c> manifest in that log (followed by its text in base64); missing: no manifest.</summary>
    public const string ManifestMarker = "WILCO_PAQUET_FICHE=";

    /// <summary>Maximum size of a manifest (bytes).</summary>
    public const int MaxManifestBytes = 256 * 1024;

    /// <summary>
    ///     Log of the "verify a package" task: the last marked checksum and the last marked manifest (base64 of UTF-8 text, 256 KiB at
    ///     most); null without a checksum. The playbook only downloads, computes and reads: it runs nothing from the archive.
    /// </summary>
    public static AppPackageCheck? ReadCheck(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string? sha = null, encoded = null;
        foreach (var line in lines)
        {
            if (ShaLineRegex().Match(line) is { Success: true } found)
                sha = found.Groups["sha"].Value;
            if (ManifestLineRegex().Match(line) is { Success: true } manifest)
                encoded = manifest.Groups["b64"].Value;
        }

        if (sha is null)
            return null;
        if (encoded is null)
            return new AppPackageCheck(sha, null);
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            return bytes.Length > MaxManifestBytes
                ? new AppPackageCheck(sha, null, "> 256 Kio")
                : new AppPackageCheck(sha, new System.Text.UTF8Encoding(false, true).GetString(bytes));
        }
        catch (Exception ex) when (ex is FormatException or System.Text.DecoderFallbackException)
        {
            return new AppPackageCheck(sha, null, ex.Message);
        }
    }

    /// <summary>Manifest read: name, version, systems and install command present; questions properly named; command without unknowns.</summary>
    public static string? Validate(AppPackageManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        foreach (var (field, value) in new[] { ("name", manifest.Name), ("version", manifest.Version), ("install", manifest.Install) })
        {
            if (string.IsNullOrWhiteSpace(value))
                return F(Messages.AppPackage_Manifest_Field, field);
        }

        if (TemplateError(manifest) is { } template)
            return template;
        if (manifest.Systems.Count == 0)
            return F(Messages.AppPackage_Manifest_Field, "systems");
        if (manifest.Parameters.FirstOrDefault(p => !ParameterRegex().IsMatch(p.Name) || BuiltIns.Contains(p.Name)) is { } bad)
            return F(Messages.AppPackage_Manifest_Parameter, bad.Name);
        if (manifest.Port is < 1 or > 65535)
            return F(Messages.AppPackage_Manifest_Field, "port");
        var known = manifest.Parameters.Select(p => p.Name).Concat(BuiltIns).ToHashSet(StringComparer.Ordinal);
        return new[] { manifest.Install, manifest.Update ?? "" }.SelectMany(Placeholders).FirstOrDefault(p => !known.Contains(p)) is { } unknown
            ? F(Messages.AppPackage_Manifest_Placeholder, unknown)
            : null;
    }

    public static IEnumerable<string> Placeholders(string command) => PlaceholderRegex().Matches(command).Select(m => m.Groups["name"].Value);

    public static bool Fits(AppPackageManifest manifest, ClientMachineSystem system)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return manifest.Systems.Contains(system);
    }

    /// <summary>
    ///     Install command filled in for a machine: text and number from the answer (otherwise the default value), checked; a
    ///     secret becomes an Ansible variable. Null and the message when an answer is missing or unsafe.
    /// </summary>
    public static AppPackageCommand? Render(AppPackageManifest manifest, IReadOnlyDictionary<string, string> values, ClientMachinePlanDto machine, out string? error)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(machine);
        error = TemplateError(manifest);
        if (error is not null)
            return null;
        var command = new Dictionary<string, string>(StringComparer.Ordinal) { ["machine"] = machine.Name, ["address"] = machine.Address };
        var shown = new Dictionary<string, string>(command, StringComparer.Ordinal);
        var secrets = new List<string>();
        foreach (var parameter in manifest.Parameters)
        {
            if (parameter.Type == AppPackageParameterType.Secret)
            {
                command[parameter.Name] = "{{ package_secrets." + parameter.Name + " }}";
                shown[parameter.Name] = "••••";
                secrets.Add(parameter.Name);
                continue;
            }

            var value = (values.TryGetValue(parameter.Name, out var given) && !string.IsNullOrWhiteSpace(given) ? given : parameter.Default)?.Trim() ?? "";
            var label = parameter.Label.Length > 0 ? parameter.Label : parameter.Name;
            error = value.Length == 0 ? F(Messages.AppPackage_Value_Missing, label)
                : parameter.Type == AppPackageParameterType.Number && !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? F(Messages.AppPackage_Value_Number, label)
                : !SafeValueRegex().IsMatch(value) ? F(Messages.AppPackage_Value_Invalid, label)
                : null;
            if (error is not null)
                return null;
            command[parameter.Name] = shown[parameter.Name] = value;
        }

        return new AppPackageCommand(Fill(manifest.Install, command), Fill(manifest.Install, shown), secrets);
    }

    private static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        PlaceholderRegex().Replace(template, m => values.TryGetValue(m.Groups["name"].Value, out var v) ? v : m.Value);

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"WILCO_PAQUET_SHA256=(?<sha>[0-9a-f]{64})(?![0-9a-f])", RegexOptions.CultureInvariant)]
    private static partial Regex ShaLineRegex();

    [GeneratedRegex(@"WILCO_PAQUET_FICHE=(?<b64>[A-Za-z0-9+/]*={0,2})", RegexOptions.CultureInvariant)]
    private static partial Regex ManifestLineRegex();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterRegex();

    [GeneratedRegex(@"\{(?<name>[a-z][a-z0-9_]{0,40})\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._:/@+=,\-]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeValueRegex();
}
