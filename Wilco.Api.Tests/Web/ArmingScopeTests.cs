extern alias WilcoWeb;

using ArmingScope = WilcoWeb::Wilco.Services.ArmingScope;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Closed windows of the VM page (otherwise 27 datacenter readings per load): the target of a window reads its
///     arming only when it opens.
/// </summary>
[TestFixture]
public sealed class ArmingScopeTests
{
    [Test]
    public void StartClosed_WhenOpenedThenClosed_ShouldSignalTheOpeningOnce()
    {
        var scope = ArmingScope.StartClosed();
        var opened = 0;
        scope.Opened += () => opened++;
        Assert.Multiple(() =>
        {
            Assert.That(scope.Closed, Is.True, "fermée : rien n'est lu");
            scope.Open();
            Assert.That((scope.Closed, opened), Is.EqualTo((false, 1)), "ouverte : les cibles lisent");
            scope.Close();
            Assert.That(scope.Closed, Is.True);
            Assert.That(new ArmingScope().Closed, Is.False, "ConfirmDialog, ArmingRegion : toujours ouvertes");
        });
    }

    [Test]
    public void DetailDialog_WhenRendered_ShouldStartItsTargetsClosed()
    {
        var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Wilco.slnx")))
            root = root.Parent;
        Assert.That(root, Is.Not.Null);
        var dialog = File.ReadAllText(Path.Combine(root!.FullName, "Wilco.Web", "Shared", "Components", "Dialog", "DetailDialog.razor"));
        var card = File.ReadAllText(Path.Combine(root.FullName, "Wilco.Web", "Shared", "Components", "Dialog", "OperationTargetCard.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("ArmingScope.StartClosed()").And.Contain("_Arming.Open();").And.Contain("_Arming.Close();"));
            Assert.That(card, Does.Contain("if (Scope is { Closed: true })").And.Contain("Scope.Opened += OnScopeOpened;"));
        });
    }
}
