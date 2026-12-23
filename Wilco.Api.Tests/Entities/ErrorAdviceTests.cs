using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>An error says what to do.</summary>
[TestFixture]
public sealed class ErrorAdviceTests
{
    [TestCase(ApiErrorCodes.ProxmoxUnreachable)]
    [TestCase(ApiErrorCodes.Forbidden)]
    [TestCase(ApiErrorCodes.ProxmoxError)]
    [TestCase(ApiErrorCodes.GuestBusy)]
    public void For_WhenTheCodeIsKnown_ShouldSayWhatToDo(string code) =>
        Assert.That(ErrorAdvice.For(code), Is.EqualTo(code switch
        {
            ApiErrorCodes.ProxmoxUnreachable => "Vérifiez que le serveur répond, puis réessayez.",
            ApiErrorCodes.Forbidden => "Demandez ce droit à un administrateur.",
            ApiErrorCodes.ProxmoxError => "Lisez les détails techniques, corrigez, puis relancez le geste.",
            _ => "La VM est occupée : attendez la fin de sa tâche, puis relancez."
        }));

    [TestCase(ApiErrorCodes.ValidationError)]
    [TestCase(ApiErrorCodes.LocalError)]
    [TestCase(null)]
    public void For_WhenTheMessageAloneIsEnough_ShouldAddNothing(string? code) =>
        Assert.That(ErrorAdvice.For(code), Is.Null);

    [TestCase("Il vous manque la fonction « X ». Demandez-la à un administrateur (page Droits).")]
    [TestCase("You do not have the function. Ask an administrator for it.")]
    public void For_WhenTheMessageAlreadySaysWhoToAsk_ShouldNotRepeatIt(string message) =>
        Assert.That(ErrorAdvice.For(ApiErrorCodes.Forbidden, message), Is.Null);

    [Test]
    public void For_WhenTheMessageDoesNotSayWhoToAsk_ShouldKeepTheAdvice() =>
        Assert.That(ErrorAdvice.For(ApiErrorCodes.Forbidden, "Accès refusé."), Is.EqualTo("Demandez ce droit à un administrateur."));
}
