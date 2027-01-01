using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Entities.Settings;

namespace Entities.Services;

/// <summary>What the unattended Windows installation needs to know. The password never appears in <see cref="ToString" />.</summary>
public sealed record WindowsUnattendOptions(string Password, string Locale, int ImageIndex, string? ProductKey, string DriverFolder, string CloudbaseUrl,
    string? CloudbaseSha256, bool Uefi = false)
{
    public override string ToString() =>
        $"WindowsUnattendOptions {{ Locale = {Locale}, ImageIndex = {ImageIndex}, Uefi = {Uefi}, ProductKey = {(string.IsNullOrWhiteSpace(ProductKey) ? "—" : "***")}, DriverFolder = {DriverFolder}, CloudbaseUrl = {CloudbaseUrl} }}";
}

/// <summary>
///     Unattended Windows Server installation (pure core): autounattend.xml (BIOS and MBR, UEFI and GPT for Windows 11, VirtIO SCSI disk
///     loaded from the virtio-win ISO, administrator account, one-time automatic logon) and wilco-setup.ps1, run at that logon:
///     VirtIO guest tools (drivers and QEMU agent), cloudbase-init downloaded from cloudbase.it (Authenticode "Cloudbase" signature,
///     SHA-256 checksum if set), configured on the Proxmox cloud-init drive (ConfigDrive), then sysprep /generalize /oobe /shutdown with
///     the cloudbase-init unattend: the VM shuts down on its own, ready to become a template.
/// </summary>
public static partial class WindowsUnattend
{
    /// <summary>Answer file searched by the Windows installer at the root of each removable or CD drive (exact Microsoft name).</summary>
    public const string AnswerFile = "Autounattend.xml";

    /// <summary>Script run at the first logon.</summary>
    public const string SetupScript = "wilco-setup.ps1";

    /// <summary>Log of the script in the VM (tells when the installation does not finish).</summary>
    public const string SetupLog = @"C:\Windows\Temp\wilco-setup.log";

    private static readonly XNamespace _Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace _Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>
    ///     VirtIO driver folder according to the ISO file name (never the storage or template name): "w11" (Windows 11
    ///     client), "w10", otherwise the Windows Server year ("2k22"; 2025 → "2k25"), read in the name or, failing that, in the leading
    ///     build number (14393, 17763, 20348, 26100); "2k22" if the ISO says nothing about it.
    /// </summary>
    public static string DriverFolder(string iso)
    {
        ArgumentNullException.ThrowIfNull(iso);
        var name = iso[(iso.LastIndexOfAny(['/', ':']) + 1)..];
        if (NewVmRules.IsWindows11ClientIso(name))
            return "w11";
        if (!name.Contains("server", StringComparison.OrdinalIgnoreCase) && !name.Contains("srv", StringComparison.OrdinalIgnoreCase) && Windows10Regex().IsMatch(name))
            return "w10";
        if (YearRegex().Match(name) is { Success: true } year)
            return $"2k{year.Groups["y"].Value}";
        // Evaluation ISOs do not carry the year: the build number at the start of the name gives it.
        return BuildRegex().Match(name) switch
        {
            { Success: true } build => build.Groups["b"].Value switch { "14393" => "2k16", "17763" => "2k19", "26100" => "2k25", _ => "2k22" },
            _ => "2k22"
        };
    }

    [GeneratedRegex(@"^(?<b>14393|17763|20348|26100)\.", RegexOptions.CultureInvariant)]
    private static partial Regex BuildRegex();

    [GeneratedRegex(@"win(dows)?[ _.-]?10(?!\d)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Windows10Regex();

    // Windows Server year (not inside a build number or a date "220225").
    [GeneratedRegex(@"(?<!\d)20(?<y>16|19|22|25)(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex YearRegex();

    /// <summary>Built-in administrator account according to the Windows language ("Administrateur" in French).</summary>
    public static string AdministratorName(string locale) => locale[..2].ToLowerInvariant() switch
    {
        "fr" => "Administrateur",
        "es" or "pt" => "Administrador",
        "it" => "Amministratore",
        "nl" => "Administrator",
        "sv" => "Administratör",
        "ru" => "Администратор",
        "hu" => "Rendszergazda",
        "fi" => "Järjestelmänvalvoja",
        _ => "Administrator"
    };

    /// <summary>Password in the answer file format: Base64 of the UTF-16 of the password followed by the field name (PlainText false).</summary>
    public static string EncodePassword(string password, string field) => Convert.ToBase64String(Encoding.Unicode.GetBytes(password + field));

    // BIOS: one active partition taking the whole disk (MBR).
    private static XElement[] MbrPartitions() =>
    [
        new(_Ns + "CreatePartitions",
            new XElement(_Ns + "CreatePartition", Add(), new XElement(_Ns + "Order", 1), new XElement(_Ns + "Type", "Primary"), new XElement(_Ns + "Extend", "true"))),
        new(_Ns + "ModifyPartitions",
            new XElement(_Ns + "ModifyPartition", Add(), new XElement(_Ns + "Order", 1), new XElement(_Ns + "PartitionID", 1),
                new XElement(_Ns + "Format", "NTFS"), new XElement(_Ns + "Label", "Windows"), new XElement(_Ns + "Letter", "C"),
                new XElement(_Ns + "Active", "true")))
    ];

    // UEFI (Windows 11): GPT with EFI system partition, MSR reserved partition then Windows on the rest; Windows installs on the 3rd.
    private static XElement[] GptPartitions() =>
    [
        new(_Ns + "CreatePartitions",
            new XElement(_Ns + "CreatePartition", Add(), new XElement(_Ns + "Order", 1), new XElement(_Ns + "Type", "EFI"), new XElement(_Ns + "Size", 100)),
            new XElement(_Ns + "CreatePartition", Add(), new XElement(_Ns + "Order", 2), new XElement(_Ns + "Type", "MSR"), new XElement(_Ns + "Size", 16)),
            new XElement(_Ns + "CreatePartition", Add(), new XElement(_Ns + "Order", 3), new XElement(_Ns + "Type", "Primary"), new XElement(_Ns + "Extend", "true"))),
        new(_Ns + "ModifyPartitions",
            new XElement(_Ns + "ModifyPartition", Add(), new XElement(_Ns + "Order", 1), new XElement(_Ns + "PartitionID", 1),
                new XElement(_Ns + "Format", "FAT32"), new XElement(_Ns + "Label", "System")),
            new XElement(_Ns + "ModifyPartition", Add(), new XElement(_Ns + "Order", 2), new XElement(_Ns + "PartitionID", 3),
                new XElement(_Ns + "Format", "NTFS"), new XElement(_Ns + "Label", "Windows"), new XElement(_Ns + "Letter", "C")))
    ];

    /// <summary>autounattend.xml complet.</summary>
    public static string Autounattend(WindowsUnattendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var admin = AdministratorName(options.Locale);
        var setup = Component("Microsoft-Windows-Setup",
            new XElement(_Ns + "DiskConfiguration",
                new XElement(_Ns + "Disk", Add(),
                    new XElement(_Ns + "DiskID", 0), new XElement(_Ns + "WillWipeDisk", "true"),
                    options.Uefi ? GptPartitions() : MbrPartitions())),
            new XElement(_Ns + "ImageInstall",
                new XElement(_Ns + "OSImage",
                    new XElement(_Ns + "InstallFrom",
                        new XElement(_Ns + "MetaData", Add(), new XElement(_Ns + "Key", "/IMAGE/INDEX"),
                            new XElement(_Ns + "Value", options.ImageIndex.ToString(CultureInfo.InvariantCulture)))),
                    new XElement(_Ns + "InstallTo", new XElement(_Ns + "DiskID", 0), new XElement(_Ns + "PartitionID", options.Uefi ? 3 : 1)),
                    new XElement(_Ns + "WillShowUI", "OnError"))),
            new XElement(_Ns + "UserData",
                new XElement(_Ns + "AcceptEula", "true"),
                string.IsNullOrWhiteSpace(options.ProductKey)
                    ? null
                    : new XElement(_Ns + "ProductKey", new XElement(_Ns + "Key", options.ProductKey.Trim().ToUpperInvariant()),
                        new XElement(_Ns + "WillShowUI", "OnError"))));
        var letters = new[] { "D", "E", "F", "G", "H" };
        var drivers = new[] { "vioscsi", "viostor", "NetKVM" };
        var paths = letters.SelectMany(l => drivers.Select(d => $@"{l}:\{d}\{options.DriverFolder}\amd64")).Select((path, i) =>
            new XElement(_Ns + "PathAndCredentials", Add(), new XAttribute(_Wcm + "keyValue", (i + 1).ToString(CultureInfo.InvariantCulture)),
                new XElement(_Ns + "Path", path)));
        var firstLogon = string.Join(" ", "cmd /c for %d in (D E F G H I) do if exist %d:\\" + SetupScript,
            "powershell -NoProfile -ExecutionPolicy Bypass -File %d:\\" + SetupScript);
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null),
            new XElement(_Ns + "unattend", new XAttribute(XNamespace.Xmlns + "wcm", _Wcm),
                Pass("windowsPE",
                    Component("Microsoft-Windows-International-Core-WinPE",
                        new XElement(_Ns + "SetupUILanguage", new XElement(_Ns + "UILanguage", options.Locale), new XElement(_Ns + "WillShowUI", "OnError")),
                        Locales(options.Locale)),
                    Component("Microsoft-Windows-PnpCustomizationsWinPE", new XElement(_Ns + "DriverPaths", paths)),
                    setup),
                Pass("specialize",
                    Component("Microsoft-Windows-Shell-Setup", new XElement(_Ns + "ComputerName", "*"))),
                Pass("oobeSystem",
                    Component("Microsoft-Windows-International-Core", Locales(options.Locale)),
                    Component("Microsoft-Windows-Shell-Setup",
                        new XElement(_Ns + "OOBE",
                            new XElement(_Ns + "HideEULAPage", "true"), new XElement(_Ns + "HideLocalAccountScreen", "true"),
                            new XElement(_Ns + "HideOnlineAccountScreens", "true"), new XElement(_Ns + "HideWirelessSetupInOOBE", "true"),
                            new XElement(_Ns + "ProtectYourPC", 3)),
                        new XElement(_Ns + "UserAccounts",
                            new XElement(_Ns + "AdministratorPassword",
                                new XElement(_Ns + "Value", EncodePassword(options.Password, "AdministratorPassword")),
                                new XElement(_Ns + "PlainText", "false"))),
                        new XElement(_Ns + "AutoLogon",
                            new XElement(_Ns + "Password", new XElement(_Ns + "Value", EncodePassword(options.Password, "Password")),
                                new XElement(_Ns + "PlainText", "false")),
                            new XElement(_Ns + "Enabled", "true"), new XElement(_Ns + "LogonCount", 1), new XElement(_Ns + "Username", admin)),
                        new XElement(_Ns + "FirstLogonCommands",
                            new XElement(_Ns + "SynchronousCommand", Add(), new XElement(_Ns + "Order", 1),
                                new XElement(_Ns + "CommandLine", firstLogon), new XElement(_Ns + "Description", "Wilco: agent, cloudbase-init, sysprep"),
                                new XElement(_Ns + "RequiresUserInput", "false")))))));
        return document.Declaration + "\n" + document.Root;
    }

    /// <summary>Full https address (the cloudbase-init installer).</summary>
    public static bool IsHttpsUrl(string? text) =>
        Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0
        // A typographic quote kept in the host closes a string of the PowerShell script like a straight one.
        && uri.AbsoluteUri.All(char.IsAscii);

    /// <summary>SHA-256 checksum: exactly 64 hexadecimal characters.</summary>
    public static bool IsSha256(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);

    /// <summary>wilco-setup.ps1: VirtIO tools, cloudbase-init verified and configured, sysprep that shuts the VM down. Without secrets.</summary>
    public static string Script(WindowsUnattendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // Values checked again for each template: a value saved before validation never goes into the script as is.
        var url = (IsHttpsUrl(options.CloudbaseUrl) ? new Uri(options.CloudbaseUrl.Trim()).AbsoluteUri : ModelesSettings.CloudbaseUrl.Default)
            .Replace("'", "''", StringComparison.Ordinal);
        var sha = options.CloudbaseSha256?.Trim().ToUpperInvariant() ?? "";
        var lines = new List<string>
        {
            "$ErrorActionPreference = 'Stop'",
            $"Start-Transcript -Path '{SetupLog}' -Append",
            "$tools = Get-PSDrive -PSProvider FileSystem | Where-Object { Test-Path (Join-Path $_.Root 'virtio-win-guest-tools.exe') } | Select-Object -First 1",
            "if ($tools) { Start-Process -Wait -FilePath (Join-Path $tools.Root 'virtio-win-guest-tools.exe') -ArgumentList '/install','/passive','/norestart' }",
            "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12",
            "$msi = 'C:\\Windows\\Temp\\CloudbaseInitSetup.msi'",
            $"for ($i = 0; $i -lt 30; $i++) {{ try {{ Invoke-WebRequest -UseBasicParsing -Uri '{url}' -OutFile $msi; break }} catch {{ Start-Sleep -Seconds 10 }} }}",
            "$sig = Get-AuthenticodeSignature $msi",
            "if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Cloudbase') { throw 'cloudbase-init: signature invalide' }"
        };
        if (IsSha256(sha))
            lines.Add($"if ((Get-FileHash $msi -Algorithm SHA256).Hash -ne '{sha}') {{ throw 'cloudbase-init: somme SHA-256 differente' }}");
        lines.AddRange(
        [
            "Start-Process -Wait msiexec.exe -ArgumentList '/i', $msi, '/qn', '/l*v', 'C:\\Windows\\Temp\\cloudbase-init-msi.log', 'RUN_SERVICE_AS_LOCAL_SYSTEM=1'",
            "$conf = 'C:\\Program Files\\Cloudbase Solutions\\Cloudbase-Init\\conf'",
            "foreach ($f in 'cloudbase-init.conf', 'cloudbase-init-unattend.conf') {",
            "  $p = Join-Path $conf $f",
            "  $c = @(Get-Content $p | Where-Object { $_ -notmatch '^(metadata_services|inject_user_password|first_logon_behaviour)\\s*=' })",
            "  $c += 'metadata_services=cloudbaseinit.metadata.services.configdrive.ConfigDriveService'",
            "  $c += 'inject_user_password=true'",
            "  $c += 'first_logon_behaviour=no'",
            "  Set-Content -Path $p -Value $c -Encoding ascii",
            "}",
            "$winlogon = 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon'",
            "Set-ItemProperty -Path $winlogon -Name AutoAdminLogon -Value 0",
            "Remove-ItemProperty -Path $winlogon -Name DefaultPassword -ErrorAction SilentlyContinue",
            "Stop-Transcript",
            "& \"$env:SystemRoot\\System32\\Sysprep\\sysprep.exe\" /generalize /oobe /shutdown \"/unattend:$conf\\Unattend.xml\""
        ]);
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>Files of the answer ISO: autounattend.xml and wilco-setup.ps1 (UTF-8).</summary>
    public static IReadOnlyList<IsoImageFile> AnswerFiles(WindowsUnattendOptions options) =>
    [
        new(AnswerFile, Encoding.UTF8.GetBytes(Autounattend(options))),
        new(SetupScript, Encoding.UTF8.GetBytes(Script(options)))
    ];

    private static XElement Pass(string name, params object[] components) => new(_Ns + "settings", new XAttribute("pass", name), components);

    private static XElement Component(string name, params object?[] content) =>
        new(_Ns + "component", new XAttribute("name", name), new XAttribute("processorArchitecture", "amd64"),
            new XAttribute("publicKeyToken", "31bf3856ad364e35"), new XAttribute("language", "neutral"), new XAttribute("versionScope", "nonSxS"), content);

    private static object[] Locales(string locale) =>
    [
        new XElement(_Ns + "InputLocale", locale), new XElement(_Ns + "SystemLocale", locale), new XElement(_Ns + "UILanguage", locale),
        new XElement(_Ns + "UserLocale", locale)
    ];

    private static XAttribute Add() => new(_Wcm + "action", "add");
}
