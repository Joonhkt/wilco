using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     What the node maintenance script does, in plain language for an administrator (Administration › Integrations › SSH key, "What
///     the script does"). A single source: the list of commands (<see cref="NodeSshCommand" />, their word and their read or write
///     nature come from <see cref="NodeSshRules" />) and that of the packages (<see cref="NodeSshRules.Dependencies" />); the text of
///     each command is the resource "NodeSshDoc_&lt;command&gt;" (French and English). One more command without its text makes a
///     test fail.
/// </summary>
public static class NodeSshCatalog
{
    /// <summary>Key of the resource that describes a command.</summary>
    public static string ResourceKey(NodeSshCommand command) => "NodeSshDoc_" + command;

    /// <summary>Text of a command in the given language (null: no text, which the test refuses).</summary>
    public static string? Text(NodeSshCommand command, CultureInfo? culture = null) =>
        Messages.ResourceManager.GetString(ResourceKey(command), culture ?? CultureInfo.CurrentUICulture) is { Length: > 0 } text ? text : null;

    /// <summary>The full description, in the given language (the person's by default).</summary>
    public static NodeSshScriptDocDto Build(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        string Resource(string key) => Messages.ResourceManager.GetString(key, culture) ?? key;
        return new NodeSshScriptDocDto
        {
            Version = NodeSshRules.ScriptVersion,
            Intro = Resource("NodeSshDoc_Intro"),
            PackagesIntro = Resource("NodeSshDoc_Packages"),
            Commands =
            [
                .. Enum.GetValues<NodeSshCommand>().Select(c => new NodeSshDocCommandDto
                {
                    Word = NodeSshRules.Wire(c), ReadOnly = !NodeSshRules.Modifies(c), Text = Text(c, culture) ?? NodeSshRules.Wire(c)
                })
            ],
            Packages =
            [
                .. NodeSshRules.Dependencies.Select(d => new NodeSshDocPackageDto
                {
                    Package = d.Package, WithScript = d.Install == NodeSshInstall.WithScript,
                    Text = string.Format(culture, Resource(d.Install == NodeSshInstall.WithScript ? "NodeSshDoc_Dep_WithScript" : "NodeSshDoc_Dep_OnDemand"),
                        d.Package, string.Join(Resource("NodeSshDoc_Or"), d.Tools), string.Join(", ", d.UsedBy.Select(NodeSshRules.Wire)))
                })
            ]
        };
    }
}
