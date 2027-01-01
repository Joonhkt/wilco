using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Launch without an answer: only a task of the same template, for the same target and created since then is taken for it.</summary>
[TestFixture]
public sealed class SemaphoreLaunchRulesTests
{
    private static readonly DateTimeOffset _Launched = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);

    private static SemaphoreTaskDto Task(int id, int minutes, int template = 7, string target = "acme") =>
        new() { Id = id, TemplateId = template, Created = _Launched.AddMinutes(minutes), ExtraVarsJson = target };

    private static int? Found(params SemaphoreTaskDto[] tasks) =>
        SemaphoreLaunchRules.Find(tasks, 7, _Launched, new HashSet<int> { 12 }, t => t.ExtraVarsJson == "acme")?.Id;

    [Test]
    public void Find_WhenSeveralTasksMatch_ShouldTakeTheFirstOneCreatedSinceTheLaunch() =>
        Assert.That(Found(Task(16, 3), Task(15, 0), Task(14, -5)), Is.EqualTo(15));

    [Test]
    public void Find_WhenTheTaskIsOldKnownOfAnotherTemplateOrTarget_ShouldFindNothing() =>
        Assert.That(Found(Task(11, -5), Task(12, 0), Task(13, 0, template: 8), Task(14, 0, target: "beta"), new SemaphoreTaskDto { Id = 15, TemplateId = 7, ExtraVarsJson = "acme" }), Is.Null);

    [TestCase(1, true)]
    [TestCase(30, false)]
    public void MayAppear_WhenTimePasses_ShouldStopWaiting(int minutes, bool expected) =>
        Assert.That(SemaphoreLaunchRules.MayAppear(_Launched, _Launched.AddMinutes(minutes)), Is.EqualTo(expected));
}
