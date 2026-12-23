using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     docs/labo-mcp.md and docs/mcp-outils.md (and their docs/en twins) keep the list of the MCP server's tools up to date with the code:
///     each lab and infrastructure tool has its line in a table ("| `tool` | effect |"), and no line names a tool
///     that no longer exists.
/// </summary>
[TestFixture]
public sealed partial class McpDocsTests
{
    [TestCase("docs/labo-mcp.md", "docs/mcp-outils.md")]
    [TestCase("docs/en/labo-mcp.md", "docs/en/mcp-outils.md")]
    public void LaboMcp_ShouldListEveryToolOfTheServerAndNoOther(string page, string byArea)
    {
        // First tools in labo-mcp.md, tools added later filed by area in mcp-outils.md: the list is the union of both.
        var listed = new[] { page, byArea }
            .SelectMany(p => ToolRow().Matches(ReadSource(Path.Combine(RepositoryRoot(), p))))
            .SelectMany(m => ToolName().Matches(m.Groups[1].Value).Select(n => n.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var tools = McpToolClasses.All
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(tools.Except(listed).Order(), Is.Empty, $"{page} : outil sans sa ligne dans les tableaux « Ce que Claude peut faire »");
            Assert.That(listed.Except(tools).Order(), Is.Empty, $"{page} : ligne d'un outil qui n'existe plus");
        });
    }

    /// <summary>
    ///     A single list of the tool classes (module guide): every class marked [McpServerToolType] is in it, and the server
    ///     registered by AddLaboMcp serves exactly the tools of this list (a class added to the list but not to the server fails here).
    /// </summary>
    [Test]
    public void McpToolClasses_WhenComparedToTheAssemblyAndTheServer_ShouldListEveryToolClassOnce()
    {
        var marked = typeof(McpToolClasses).Assembly.GetTypes().Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null).ToList();
        var declared = McpToolClasses.All
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        using var provider = new ServiceCollection().AddLogging().AddLaboMcp().BuildServiceProvider();
        var served = provider.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(McpToolClasses.All, Is.EquivalentTo(marked).And.Unique, "classes [McpServerToolType] absentes de McpToolClasses.All (ou en double)");
            Assert.That(served, Is.EquivalentTo(declared), "outils servis par AddLaboMcp (LaboMcpExtensions.WithTools) ≠ outils de McpToolClasses.All");
        });
    }

    /// <summary>First cell of a table line that names tools: "| `start_guest` · `shutdown_guest` |".</summary>
    [GeneratedRegex(@"^\| (`[a-z_]+`[^|]*)\|", RegexOptions.Multiline)]
    private static partial Regex ToolRow();

    [GeneratedRegex(@"`([a-z_]+)`")]
    private static partial Regex ToolName();
}
