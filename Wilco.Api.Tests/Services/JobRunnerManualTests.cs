using Wilco.Api.Auth;
using Wilco.Api.Services;
using Entities.Models;

namespace Wilco.Api.Tests.Services;

/// <summary>Question of a job with choices: the expired delay and a person's answer at the same instant.</summary>
[TestFixture]
public sealed class JobRunnerManualTests
{
    private static readonly AppUser _Owner = new("user:owner", "owner@example.com", [], null, "semaphore-1");
    private static readonly AppUser _Person = new("user:alice", "alice@example.com", [], null, "semaphore-2");

    [Test]
    public void ReponseEtDelaiSimultanesGardentLaReponse()
    {
        var answered = new TaskCompletionSource<(JobManualResolution Resolution, AppUser By)>();
        answered.SetResult((JobManualResolution.Done, _Person));

        var taken = JobRunner.TakeDefault(answered, _Owner);

        Assert.Multiple(() =>
        {
            Assert.That(taken.Defaulted, Is.False, "la personne a répondu : pas de défaut écrit par-dessus");
            Assert.That(taken.Answer.By, Is.SameAs(_Person));
        });
    }

    [Test]
    public void TakeDefault_WhenNobodyAnswered_ShouldCompleteTheWaiterWithTheDefault()
    {
        var waiter = new TaskCompletionSource<(JobManualResolution Resolution, AppUser By)>();

        var taken = JobRunner.TakeDefault(waiter, _Owner);

        Assert.Multiple(() =>
        {
            Assert.That(taken.Defaulted, Is.True);
            Assert.That(waiter.Task.IsCompletedSuccessfully, Is.True, "une réponse tardive trouve la question déjà tranchée");
            Assert.That(waiter.TrySetResult((JobManualResolution.Done, _Person)), Is.False);
        });
    }
}
