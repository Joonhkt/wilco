using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Capture" of the VNC console: PNG name.</summary>
[TestFixture]
public sealed class ConsoleCaptureRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FileName_WhenNormalName_ShouldAppendDateAndTime", FileName_WhenNormalName_ShouldAppendDateAndTime),
            ("FileName_WhenUnsafeCharacters_ShouldReplaceThem", FileName_WhenUnsafeCharacters_ShouldReplaceThem),
            ("FileName_WhenEmptyName_ShouldFallBackToVm", FileName_WhenEmptyName_ShouldFallBackToVm));

        void FileName_WhenNormalName_ShouldAppendDateAndTime() =>
            Assert.That(ConsoleCaptureRules.FileName("web-01", new DateTime(2026, 11, 1, 9, 5, 7)), Is.EqualTo("web-01-2026-11-01-090507.png"));

        void FileName_WhenUnsafeCharacters_ShouldReplaceThem() =>
            Assert.That(ConsoleCaptureRules.FileName("srv/a b:c", new DateTime(2026, 11, 1, 9, 5, 7)), Is.EqualTo("srv-a-b-c-2026-11-01-090507.png"));

        void FileName_WhenEmptyName_ShouldFallBackToVm() =>
            Assert.That(ConsoleCaptureRules.FileName(" ", new DateTime(2026, 11, 1, 0, 0, 0)), Is.EqualTo("vm-2026-11-01-000000.png"));
    }
}
