using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Parts of the embedded maintenance script that the tests read or run on their own, cut out of its text.</summary>
internal static class NodeScriptParts
{
    public static string Script { get; } = NodeSshRules.NodeScript();

    /// <summary>Everything "pkg-update", "pkg-status" and "pkg-pending" send into a VM, then the Windows functions.</summary>
    public static string Packages { get; } = Between("pkg_launch='", "\ndist_files() ");

    public static string RebootCheck { get; } = Between("rb_try() {", "\n          rb_check;");

    /// <summary>awk programs of the end-of-life repositories, as the script writes them (between double quotes).</summary>
    public static string EolAwk { get; } = Awk("apt_eol() {");

    public static string ArchiveAwk { get; } = Awk("apt_archive() {");
    public static string YumEolAwk { get; } = Awk("yum_eol() {");
    public static string YumArchiveAwk { get; } = Awk("yum_archive() {");

    public static string WindowsHelpers { get; } = Between("        win_guest() {", "\ndist_files() ");
    public static string WindowsProbe { get; } = Base64(Encoding.Unicode, "--timeout 60 -- powershell .*-EncodedCommand ");
    public static string WindowsPending { get; } = Base64(Encoding.Unicode, "win_exec \"\\$guest\" 280 ");
    public static string WindowsRun { get; } = Base64(Encoding.UTF8, "\"\\$mode\" \"\\$pkgs\"; printf '%s' \"");
    public static string WindowsLaunch { get; } = Base64(Encoding.UTF8, "\"\\$run\" \"\\$b\"; printf '%s' \"");
    public static string WindowsStatus { get; } = Base64(Encoding.UTF8, "win_status\\(\\) .* printf '%s' \"");

    /// <summary>Text from <paramref name="from" /> (included) to the next <paramref name="to" /> (excluded).</summary>
    public static string Between(string from, string to)
    {
        var start = Script.IndexOf(from, StringComparison.Ordinal);
        var end = start < 0 ? -1 : Script.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        return end < 0 ? throw new InvalidOperationException($"« {from} » … « {to} » absent du script") : Script[start..end];
    }

    /// <summary>
    ///     The script played for one command, or its functions alone followed by <paramref name="call" />, as the node "pve1" whose folder is
    ///     <paramref name="root" />: its own tools in "bin", its paths <paramref name="moved" /> there.
    /// </summary>
    public static (int Exit, string Output, string Error) Run(string root, string command, string[] moved, string? call = null)
    {
        var script = (call is null ? Script : Between("#!/bin/sh", "\ncase \"$cmd\" in\n") + "\n" + call + "\n")
            .Replace("\nnode=$(hostname)\n", "\nnode=pve1\n", StringComparison.Ordinal)
            .Replace("\nsigning_key=", $"\nroot='{root}'\nsigning_key=", StringComparison.Ordinal);
        var file = Path.Combine(root, "wilco-maint");
        File.WriteAllText(file, moved.Aggregate(script, (text, path) => Regex.Replace(text, @"(?<![\w}])" + Regex.Escape(path), root + path)));
        var info = new ProcessStartInfo("/bin/sh", [file])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["SSH_ORIGINAL_COMMAND"] = command, ["PATH"] = $"{root}/bin:/usr/bin:/bin" }
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }

    /// <summary>Script sent into a VM, written "name='…'".</summary>
    public static string Quoted(string name) => Between(name + "='", "'\n")[(name.Length + 2)..];

    private static string Awk(string function) => Regex.Match(Between(function, "\n          }\n"), "awk (-v [a-z]+=\"[^\"]*\" )?\"(?<program>(\\\\.|[^\"\\\\])*)\"", RegexOptions.Singleline)
        .Groups["program"].Value;

    private static string Base64(Encoding encoding, string before) =>
        encoding.GetString(Convert.FromBase64String(Regex.Match(Script, before + "(?<text>[A-Za-z0-9+/=]{200,})").Groups["text"].Value));
}
