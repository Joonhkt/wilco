using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Shutdown with its timeout and forced stop: <c>status/shutdown</c> form, bounds, audit detail.</summary>
[TestFixture]
public sealed class ShutdownRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Form_WhenNothingIsChosen_ShouldSendTheSettingsTimeoutOnly", Form_WhenNothingIsChosen_ShouldSendTheSettingsTimeoutOnly),
            ("Form_WhenTimeoutAndForceAreChosen_ShouldSendTimeoutAndForceStop", Form_WhenTimeoutAndForceAreChosen_ShouldSendTimeoutAndForceStop),
            ("Refusal_WhenTheTimeoutIsOutOfBounds_ShouldRefuseBeforeAnySend", Refusal_WhenTheTimeoutIsOutOfBounds_ShouldRefuseBeforeAnySend),
            ("Refusal_WhenTheActionIsNotShutdown_ShouldRefuseAChoice", Refusal_WhenTheActionIsNotShutdown_ShouldRefuseAChoice),
            ("Of_WhenNothingIsChosen_ShouldReturnNullSoTheCallStaysAsBefore", Of_WhenNothingIsChosen_ShouldReturnNullSoTheCallStaysAsBefore),
            ("Detail_WhenChosen_ShouldNameTheTimeoutAndTheForce", Detail_WhenChosen_ShouldNameTheTimeoutAndTheForce),
            ("Bounds_ShouldBeThoseOfTheShutdownTimeoutSetting", Bounds_ShouldBeThoseOfTheShutdownTimeoutSetting));

        void Form_WhenNothingIsChosen_ShouldSendTheSettingsTimeoutOnly()
        {
            var form = ShutdownRules.Form(null, 180);
            Assert.That(form, Is.EqualTo(new Dictionary<string, string?> { ["timeout"] = "180" }));
        }

        void Form_WhenTimeoutAndForceAreChosen_ShouldSendTimeoutAndForceStop()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ShutdownRules.Form(new ShutdownOptions(60, true), 180),
                    Is.EqualTo(new Dictionary<string, string?> { ["timeout"] = "60", ["forceStop"] = "1" }));
                Assert.That(ShutdownRules.Form(new ShutdownOptions(null, true), 180),
                    Is.EqualTo(new Dictionary<string, string?> { ["timeout"] = "180", ["forceStop"] = "1" }));
                Assert.That(ShutdownRules.Form(new ShutdownOptions(30, false), 180), Does.Not.ContainKey("forceStop"));
            });
        }

        void Refusal_WhenTheTimeoutIsOutOfBounds_ShouldRefuseBeforeAnySend()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Shutdown, new ShutdownOptions(ShutdownRules.MinSeconds - 1)), Is.Not.Null);
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Shutdown, new ShutdownOptions(ShutdownRules.MaxSeconds + 1)), Is.Not.Null);
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Shutdown, new ShutdownOptions(ShutdownRules.MinSeconds)), Is.Null);
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Shutdown, new ShutdownOptions(ShutdownRules.MaxSeconds, true)), Is.Null);
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Shutdown, null), Is.Null);
            });
        }

        void Refusal_WhenTheActionIsNotShutdown_ShouldRefuseAChoice()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Stop, new ShutdownOptions(60)), Is.EqualTo(Messages.Validation_ShutdownOnly));
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Reboot, new ShutdownOptions(null, true)), Is.EqualTo(Messages.Validation_ShutdownOnly));
                Assert.That(ProxmoxValidator.Shutdown(PowerAction.Start, null), Is.Null);
            });
        }

        void Of_WhenNothingIsChosen_ShouldReturnNullSoTheCallStaysAsBefore()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ShutdownRules.Of(null, false), Is.Null);
                Assert.That(ShutdownRules.Of(90, false), Is.EqualTo(new ShutdownOptions(90, false)));
                Assert.That(ShutdownRules.Of(null, true), Is.EqualTo(new ShutdownOptions(null, true)));
            });
        }

        void Detail_WhenChosen_ShouldNameTheTimeoutAndTheForce()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ShutdownRules.Detail(null), Is.Null);
                Assert.That(ShutdownRules.Detail(new ShutdownOptions(60, true)), Does.Contain("60").And.Contain(Messages.Shutdown_Detail_Force));
                Assert.That(ShutdownRules.Detail(new ShutdownOptions(null, true)), Is.EqualTo(Messages.Shutdown_Detail_Force));
            });
        }

        void Bounds_ShouldBeThoseOfTheShutdownTimeoutSetting()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationsSettings.ShutdownTimeoutSeconds.Min, Is.EqualTo(ShutdownRules.MinSeconds));
                Assert.That(OperationsSettings.ShutdownTimeoutSeconds.Max, Is.EqualTo(ShutdownRules.MaxSeconds));
            });
        }
    }
}
