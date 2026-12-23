using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Docker hosts and actions, shared by the UI and the API (which always revalidates): each value goes into a shell command
///     (quoted on top, <see cref="DockerCommands.Quote" />).
/// </summary>
public static class DockerValidator
{
    /// <summary>SSH address: host name or IP (v4, v6).</summary>
    public static string? Address(string? value) =>
        value is not null && RegexPatterns.DockerAddress().IsMatch(value.Trim()) ? null : Messages.Validation_DockerAddress;

    public static string? Port(int value) => value is > 0 and <= 65535 ? null : Messages.Validation_DockerPort;

    /// <summary>Linux account (of the docker group).</summary>
    public static string? User(string? value) =>
        value is not null && RegexPatterns.LinuxUser().IsMatch(value.Trim()) ? null : Messages.Validation_DockerUser;

    /// <summary>Absolute folder, without ".." or special characters ("/opt/stacks").</summary>
    public static string? Directory(string? value) =>
        value is not null && RegexPatterns.DockerDirectory().IsMatch(value.Trim()) && !value.Split('/').Contains("..") ? null : Messages.Validation_DockerDirectory;

    /// <summary>Name of a Compose stack (project name: lowercase, digits, "-", "_").</summary>
    public static string? Stack(string? value) =>
        value is not null && RegexPatterns.DockerStack().IsMatch(value) ? null : Messages.Validation_DockerStack;

    /// <summary>Name of a Docker container.</summary>
    public static string? Container(string? value) =>
        value is not null && RegexPatterns.DockerContainer().IsMatch(value) ? null : Messages.Validation_DockerContainer;

    public static string? Name(DockerTargetKind kind, string? value) => kind == DockerTargetKind.Stack ? Stack(value) : Container(value);

    public static string? Host(DockerHostRequest request) =>
        Address(request.Address) ?? Port(request.Port) ?? User(request.User) ?? Directory(request.StacksDir) ?? HostKey(request.HostKey);

    /// <summary>Fingerprint of a host key seen by "Try" ("SHA256:…"), optional.</summary>
    public static string? HostKey(string? value) =>
        value is null || RegexPatterns.DockerHostKey().IsMatch(value) ? null : Messages.Error_Validation_Data;

    /// <summary>compose.yaml not empty, and each file under the maximum size (setting "Docker: file size", in KB).</summary>
    public static string? Files(DockerStackFilesRequest request, long maxKilobytes)
    {
        if (string.IsNullOrWhiteSpace(request.Compose))
            return Messages.Validation_DockerComposeEmpty;
        var max = maxKilobytes * 1024;
        return System.Text.Encoding.UTF8.GetByteCount(request.Compose) > max || System.Text.Encoding.UTF8.GetByteCount(request.Env ?? "") > max
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Validation_DockerFileTooLarge, maxKilobytes)
            : null;
    }
}
