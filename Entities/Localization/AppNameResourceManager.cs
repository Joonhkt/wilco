using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using Entities.Resources;

namespace Entities.Localization;

/// <summary>
///     Messages.resx read with the application name: each text read goes through <see cref="AppIdentity.Apply(string)" /> ("{app}"
///     replaced). The <c>Messages</c> class is generated at build time; its resource manager is replaced by this one when the assembly
///     loads, before any read (<c>AppIdentityTests</c> checks it).
/// </summary>
internal sealed class AppNameResourceManager(string baseName, Assembly assembly) : ResourceManager(baseName, assembly)
{
    public override string? GetString(string name, CultureInfo? culture) =>
        base.GetString(name, culture) is { } text ? AppIdentity.Apply(text) : null;

    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255", Justification = "Seul moyen de passer avant toute lecture de la classe Messages générée au build.")]
    internal static void Install() =>
        typeof(Messages).GetField("resourceMan", BindingFlags.NonPublic | BindingFlags.Static)
            ?.SetValue(null, new AppNameResourceManager("Entities.Resources.Messages", typeof(Messages).Assembly));
}
