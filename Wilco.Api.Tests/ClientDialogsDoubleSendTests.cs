namespace Wilco.Api.Tests;

/// <summary>
///     Clients dialogs that save: a second click sent before the greyed button is rendered must not send the request again
///     (two actions of the circuit arrive one after the other, the second while the first is still awaiting).
/// </summary>
[TestFixture]
public sealed class ClientDialogsDoubleSendTests
{
    [TestCase("ClientFormDialog")]
    [TestCase("PartnerFormDialog")]
    [TestCase("PartnerAttachDialog")]
    [TestCase("PartnerDetachDialog")]
    [TestCase("ProbeDialog")]
    [TestCase("ServerRangeDialog")]
    public void SaveAsync_WhenASaveIsAlreadyRunning_ShouldReturnBeforeSendingAgain(string dialog)
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", dialog + ".razor"));
        var save = source[source.IndexOf("async Task SaveAsync()", StringComparison.Ordinal)..];

        var guard = save.IndexOf("if (_Busy)", StringComparison.Ordinal);
        var busy = save.IndexOf("_Busy = true;", StringComparison.Ordinal);

        Assert.That(guard, Is.GreaterThan(0).And.LessThan(busy), $"{dialog} : « if (_Busy) return; » avant « _Busy = true; »");
    }
}
