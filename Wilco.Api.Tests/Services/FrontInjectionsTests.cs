using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: each <c>@inject</c> of a page or component targets a service registered in <c>Wilco.Web/Program.cs</c>
///     (or provided by the framework). A concrete type injected instead of its interface ("@inject DialogService") compiles, but the page
///     crashes at render; the test project does not reference the interface, hence this reading of the files.
/// </summary>
[TestFixture]
public sealed partial class FrontInjectionsTests
{
    /// <summary>Services provided by ASP.NET Core / Blazor without registration in Program.cs.</summary>
    private static readonly HashSet<string> _Framework = new(StringComparer.Ordinal)
    {
        "NavigationManager", "IJSRuntime", "IConfiguration", "IWebHostEnvironment", "IHttpClientFactory", "PersistentComponentState",
        "IServiceProvider", "IHttpContextAccessor"
    };

    [Test]
    public void Injections_ShouldTargetRegisteredServices()
    {
        var root = RepositoryRoot();
        // Program.cs, and the sign-in registration (authentication state provider: a single mode outside Dev).
        var program = ReadSource(Path.Combine(root, "Wilco.Web", "Program.cs"))
                      + ReadSource(Path.Combine(root, "Wilco.Web", "Services", "Auth", "LocalAuthentication.cs"));
        var registered = RegistrationRegex().Matches(program).Select(m => m.Groups["service"].Value.Split('.').Last()).ToHashSet(StringComparer.Ordinal);

        var missing = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            foreach (Match match in InjectRegex().Matches(File.ReadAllText(file)))
            {
                var type = match.Groups["type"].Value;
                var name = type.Split('<')[0].Split('.').Last();
                if (name is "IOptions" or "ILogger" || _Framework.Contains(name) || registered.Contains(name))
                    continue;
                missing.Add($"{Path.GetRelativePath(root, file)} : @inject {type}");
            }
        }

        Assert.That(missing, Is.Empty, "service injecté mais jamais enregistré (injecter l'interface enregistrée)");
    }

    [GeneratedRegex(@"^@inject\s+(?<type>[\w.]+(?:<[\w.<>, ]+>)?)\s+\w+", RegexOptions.Multiline)]
    private static partial Regex InjectRegex();

    [GeneratedRegex(@"Add(?:Scoped|Singleton|Transient|HttpClient)<(?<service>[\w.]+)")]
    private static partial Regex RegistrationRegex();
}
