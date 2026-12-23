using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Main button of an armed dialog: a double click only launches the action once. In the Lab, a double click on
///     "Save" of the cluster options wrote twice to Proxmox, with two audit lines: the second click reaches the server
///     before the browser has greyed out the button.
/// </summary>
[TestFixture]
public sealed class ArmedSubmitDoubleClickTests
{
    [Test]
    public async Task Click_WhenTheActionIsStillRunning_ShouldNotStartItAgain()
    {
        var type = Assembly.Load("Wilco.Web").GetTypes().Single(t => t.Name == "ArmedSubmit");
        var button = Activator.CreateInstance(type)!;
        var (runs, gate) = (0, new TaskCompletionSource());
        type.GetProperty("OnClick")!.SetValue(button, new EventCallback(null, () =>
        {
            runs++;
            return gate.Task;
        }));
        var click = type.GetMethod("ClickAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var first = (Task)click.Invoke(button, null)!;
        var second = (Task)click.Invoke(button, null)!;
        gate.SetResult();
        await Task.WhenAll(first, second);
        await (Task)click.Invoke(button, null)!;

        Assert.That(runs, Is.EqualTo(2), "le second clic du double clic est ignoré ; un clic après la fin relance");
    }

    /// <summary>
    ///     "Prepare a ready-to-use template" wizard: the button disappears (step 4) during its own click; its "finally" must not
    ///     declare the wait again, otherwise the big loading spinner covered the job view forever.
    /// </summary>
    [Test]
    public async Task Click_WhenTheButtonIsRemovedWhileRunning_ShouldNotLeaveTheDialogWaiting()
    {
        var type = Assembly.Load("Wilco.Web").GetTypes().Single(t => t.Name == "ArmedSubmit");
        var scopeType = Assembly.Load("Wilco.Web").GetTypes().Single(t => t.Name == "DialogBusyScope");
        var scope = Activator.CreateInstance(scopeType, [null])!;
        bool Waiting() => (bool)scopeType.GetProperty("Waiting")!.GetValue(scope)!;
        var button = Activator.CreateInstance(type)!;
        type.GetProperty("BusyScope")!.SetValue(button, scope);
        type.GetProperty("Busy")!.SetValue(button, true);
        var gate = new TaskCompletionSource();
        type.GetProperty("OnClick")!.SetValue(button, new EventCallback(null, () => gate.Task));

        var click = (Task)type.GetMethod("ClickAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null)!;
        Assert.That(Waiting(), Is.True, "l'attente est déclarée pendant le clic");
        ((IDisposable)button).Dispose();
        gate.SetResult();
        await click;

        Assert.That(Waiting(), Is.False, "un bouton retiré ne laisse pas la fenêtre en attente");
    }
}
