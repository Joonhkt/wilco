using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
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
    private readonly Func<Host> _Host;

    private ComponentHarness(HtmlRenderer renderer, HtmlRootComponent root, Func<object> instance, Func<Host> host) =>
        (_Renderer, _Root, _Instance, _Host) = (renderer, root, instance, host);

    public static async Task<ComponentHarness<T>> CreateAsync(IServiceProvider services, IReadOnlyDictionary<string, object>? parameters = null)
    {
        var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        object? instance = null;
        Host? parent = null;
        var host = new Dictionary<string, object?>
        {
            ["Captured"] = (Action<object>)(c => instance = c), ["Parameters"] = parameters ?? new Dictionary<string, object>(),
            ["Mounted"] = (Action<Host>)(h => parent = h)
        };
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(host)));
        return new ComponentHarness<T>(renderer, root, () => instance!, () => parent!);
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

    /// <summary>Calls the action (private too) and returns its result.</summary>
    public Task<TResult> ResultAsync<TResult>(string method, params object?[] args) =>
        _Renderer.Dispatcher.InvokeAsync(() => (Task<TResult>)Method(_Instance(), method, args.Length).Invoke(_Instance(), args)!);

    /// <summary>Calls a private rule that returns a value right away.</summary>
    public object? Call(string method, params object?[] args) => Method(_Instance(), method, args.Length).Invoke(_Instance(), args);

    /// <summary>Calls an action of another rendered component (a child window kept by its parent).</summary>
    public Task InvokeOnAsync(object component, string method, params object?[] args) => _Renderer.Dispatcher.InvokeAsync(() => CallAsync(component, method, args));

    /// <summary>Clicks the button of the component (contents given to its windows included) that shows this text and is not disabled: its real action.</summary>
    public Task ClickAsync(string text) => PressedButton(text)();

    /// <summary>
    ///     The same button, as displayed now, clicked later: the click left the browser before the page displayed what changed since, and the
    ///     server runs the action of the button that was clicked.
    /// </summary>
    public Func<Task> PressedButton(string text)
    {
        if (_Renderer.Dispatcher.InvokeAsync(() => Buttons(Content)).GetAwaiter().GetResult().Where(b => b.Text == text && !b.Disabled).ToList() is not [{ } button])
            throw new InvalidOperationException($"not exactly one active button \"{text}\"");
        return () => PressAsync(button);
    }

    private Task PressAsync((string Text, bool Disabled, object? Click) button) => _Renderer.Dispatcher.InvokeAsync(async () =>
    {
        if (button.Click is EventCallback callback)
            await callback.InvokeAsync(new MouseEventArgs());
        else if (button.Click is Delegate action && action.DynamicInvoke(action.Method.GetParameters().Length == 0 ? [] : [new MouseEventArgs()]) is Task task)
            await task;
        Refresh();
    });

    /// <summary>Buttons of the component that show this text, in the order of the page: whether each one is disabled.</summary>
    public IReadOnlyList<bool> DisabledButtons(string text) => [.. Buttons(Content).Where(b => b.Text == text).Select(b => b.Disabled)];

    /// <summary>Elements of the component with this CSS class, in the order of the page: their tooltip, and their click.</summary>
    public IReadOnlyList<(string? Title, Func<Task> Click)> Clickable(string css) =>
        [.. Marked(Content, css).Select(e => (e.Title, (Func<Task>)(() => PressAsync(("", false, e.Click)))))];

    private void Content(RenderTreeBuilder builder) =>
        typeof(T).GetMethod("BuildRenderTree", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_Instance(), [builder]);

#pragma warning disable BL0006 // Frames read only here, by the tests: a click without a browser.
    private static List<(string Text, bool Disabled, object? Click)> Buttons(RenderFragment content)
    {
        using var builder = new RenderTreeBuilder();
        content(builder);
        var range = builder.GetFrames();
        var frames = range.Array.AsSpan(0, range.Count).ToArray();
        List<(string, bool, object?)> found = [];
        for (var i = 0; i < frames.Length; i++)
        {
            if (frames[i].FrameType == RenderTreeFrameType.Attribute && frames[i].AttributeValue is RenderFragment inner)
                found.AddRange(Buttons(inner));
            if (frames[i].FrameType != RenderTreeFrameType.Element || frames[i].ElementName != "button")
                continue;
            var own = frames.AsSpan(i, frames[i].ElementSubtreeLength).ToArray();
            object? Attribute(string name) => own.FirstOrDefault(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == name).AttributeValue;
            found.Add((string.Concat(own.Where(f => f.FrameType == RenderTreeFrameType.Text).Select(f => f.TextContent)).Trim(), Attribute("disabled") is true, Attribute("onclick")));
        }

        return found;
    }

    private static List<(string? Title, object? Click)> Marked(RenderFragment content, string css)
    {
        using var builder = new RenderTreeBuilder();
        content(builder);
        var range = builder.GetFrames();
        List<(string?, object?)> found = [];
        for (var i = 0; i < range.Count; i++)
        {
            if (range.Array[i].FrameType != RenderTreeFrameType.Element)
                continue;
            var own = range.Array.Skip(i + 1).TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToDictionary(f => f.AttributeName, f => f.AttributeValue);
            if (own.GetValueOrDefault("class") is string classes && classes.Split(' ').Contains(css))
                found.Add((own.GetValueOrDefault("title") as string, own.GetValueOrDefault("onclick")));
        }

        return found;
    }
#pragma warning restore BL0006

    /// <summary>The parent gives new parameters to the same component (page that moves to another object); does not wait for its readings.</summary>
    public Task SetParametersAsync(IReadOnlyDictionary<string, object> parameters) => _Renderer.Dispatcher.InvokeAsync(() => _Host().Show(parameters));

    /// <summary>The rendered component.</summary>
    public object Instance => _Instance();

    /// <summary>Renders the component again (after a field has been set).</summary>
    public Task RenderAsync() => _Renderer.Dispatcher.InvokeAsync(Refresh);

    public TField? Field<TField>(string name) => (TField?)Member(name).GetValue(_Instance());

    public void SetField(string name, object? value) => Member(name).SetValue(_Instance(), value);

    public ValueTask DisposeAsync() => _Renderer.DisposeAsync();

    private Task CallAsync(string method, object?[] args) => CallAsync(_Instance(), method, args);

    private static MethodInfo Method(object target, string method, int parameters) =>
        target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .First(m => m.Name == method && m.GetParameters().Length == parameters);

    private static async Task CallAsync(object target, string method, object?[] args)
    {
        var result = Method(target, method, args.Length).Invoke(target, args);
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

        [Parameter] public Action<Host> Mounted { get; set; } = null!;

        protected override void OnInitialized() => Mounted(this);

        public void Show(IReadOnlyDictionary<string, object> parameters)
        {
            Parameters = parameters;
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<T>(0);
            builder.AddMultipleAttributes(1, Parameters);
            builder.AddComponentReferenceCapture(2, Captured);
            builder.CloseComponent();
        }
    }
}
