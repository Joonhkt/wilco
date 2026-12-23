using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     A Razor component rendered for real (HtmlRenderer, no browser): its private actions are called like a click
///     (the component is rendered again afterwards), its fields read or set by name.
/// </summary>
internal sealed class ComponentHarness<T> : IAsyncDisposable where T : class, IComponent
{
    private readonly HtmlRenderer _Renderer;
    private readonly HtmlRootComponent _Root;
    private readonly Func<object> _Instance;

    private ComponentHarness(HtmlRenderer renderer, HtmlRootComponent root, Func<object> instance) => (_Renderer, _Root, _Instance) = (renderer, root, instance);

    public static async Task<ComponentHarness<T>> CreateAsync(IServiceProvider services, IReadOnlyDictionary<string, object>? parameters = null)
    {
        var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        object? instance = null;
        var host = new Dictionary<string, object?>
        {
            ["Captured"] = (Action<object>)(c => instance = c), ["Parameters"] = parameters ?? new Dictionary<string, object>()
        };
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(host)));
        return new ComponentHarness<T>(renderer, root, () => instance!);
    }

    public string Html => _Renderer.Dispatcher.InvokeAsync(() => System.Net.WebUtility.HtmlDecode(_Root.ToHtmlString())).GetAwaiter().GetResult();

    /// <summary>Calls the action (public or private, returning Task, ValueTask or void), then renders the component again.</summary>
    public Task InvokeAsync(string method, params object?[] args) => _Renderer.Dispatcher.InvokeAsync(async () =>
    {
        await CallAsync(method, args);
        Refresh();
    });

    /// <summary>Starts the action without waiting for it to end (two clicks in a row); the returned task ends with it.</summary>
    public Task Start(string method, params object?[] args) => _Renderer.Dispatcher.InvokeAsync(async () =>
    {
        await CallAsync(method, args);
        Refresh();
    });

    /// <summary>The rendered component.</summary>
    public object Instance => _Instance();

    /// <summary>Renders the component again (after a field has been set).</summary>
    public Task RenderAsync() => _Renderer.Dispatcher.InvokeAsync(Refresh);

    public TField? Field<TField>(string name) => (TField?)Member(name).GetValue(_Instance());

    public void SetField(string name, object? value) => Member(name).SetValue(_Instance(), value);

    public ValueTask DisposeAsync() => _Renderer.DisposeAsync();

    private async Task CallAsync(string method, object?[] args)
    {
        var target = _Instance();
        var found = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .First(m => m.Name == method && m.GetParameters().Length == args.Length);
        var result = found.Invoke(target, args);
        if (result is Task task)
            await task;
        else if (result is ValueTask valueTask)
            await valueTask;
    }

    private void Refresh() => _Instance().GetType().GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_Instance(), []);

    private FieldInfo Member(string name) => _Instance().GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(name);

    private sealed class Host : ComponentBase
    {
        [Parameter] public Action<object> Captured { get; set; } = null!;

        [Parameter] public IReadOnlyDictionary<string, object> Parameters { get; set; } = null!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<T>(0);
            builder.AddMultipleAttributes(1, Parameters);
            builder.AddComponentReferenceCapture(2, Captured);
            builder.CloseComponent();
        }
    }
}
