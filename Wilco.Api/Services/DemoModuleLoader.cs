using System.Reflection;
using System.Runtime.Loader;

namespace Wilco.Api.Services;

/// <summary>
///     Demo code outside the production API: <c>Wilco.Demo.dll</c> (data generator, fake Docker) is only copied
///     into the demo image (Dockerfile, "demo" stage) and into the tests; when present next to the API, its <c>DemoModule.AddDemo</c> is called.
/// </summary>
internal static class DemoModuleLoader
{
    internal const string AssemblyName = "Wilco.Demo";

    public static void AddDemoModule(IServiceCollection services)
    {
        var assembly = Load();
        assembly?.GetType("Wilco.Demo.DemoModule", throwOnError: true)!.GetMethod("AddDemo", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [services]);
    }

    private static Assembly? Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, AssemblyName + ".dll");
        if (!File.Exists(path))
            return null;
        // Tests: already listed by the host; demo image: loaded from /app, its dependencies being those of the API.
        try
        {
            return Assembly.Load(new AssemblyName(AssemblyName));
        }
        catch (FileNotFoundException)
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        }
    }
}
