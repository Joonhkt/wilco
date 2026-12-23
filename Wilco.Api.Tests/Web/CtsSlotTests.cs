extern alias WilcoWeb;

using CtsSlot = WilcoWeb::Wilco.Services.CtsSlot;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Slot for a cancellation token: never a cancellation after release, Dispose can be replayed without exception (Inventory: leaving the page
///     raised ObjectDisposedException in Dispose and killed the circuit, "reload the page").
/// </summary>
[TestFixture]
public sealed class CtsSlotTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Cancel_WhenCalledAfterDispose_ShouldNotThrow", Cancel_WhenCalledAfterDispose_ShouldNotThrow),
            ("Dispose_WhenCalledTwice_ShouldNotThrowAndCancelTheToken", Dispose_WhenCalledTwice_ShouldNotThrowAndCancelTheToken),
            ("Renew_WhenCalled_ShouldCancelThePreviousTokenOnly", Renew_WhenCalled_ShouldCancelThePreviousTokenOnly),
            ("Renew_WhenTheSlotIsDisposed_ShouldGiveACancelledToken", Renew_WhenTheSlotIsDisposed_ShouldGiveACancelledToken),
            ("Renew_WhenACallbackOfThePreviousTokenRenewsOrThrows_ShouldNotThrow", Renew_WhenACallbackOfThePreviousTokenRenewsOrThrows_ShouldNotThrow),
            ("Token_WhenReadTwice_ShouldBeTheSameUntilCancel", Token_WhenReadTwice_ShouldBeTheSameUntilCancel));

        void Cancel_WhenCalledAfterDispose_ShouldNotThrow()
        {
            var slot = new CtsSlot();
            var token = slot.Renew();
            slot.Dispose();
            Assert.Multiple(() =>
            {
                Assert.DoesNotThrow(slot.Cancel);
                Assert.That(token.IsCancellationRequested, Is.True);
            });
        }

        void Dispose_WhenCalledTwice_ShouldNotThrowAndCancelTheToken()
        {
            var slot = new CtsSlot();
            var token = slot.Token;
            slot.Dispose();
            Assert.Multiple(() =>
            {
                Assert.DoesNotThrow(slot.Dispose);
                Assert.That(token.IsCancellationRequested, Is.True);
                Assert.That(slot.Token.IsCancellationRequested, Is.True);
            });
        }

        void Renew_WhenCalled_ShouldCancelThePreviousTokenOnly()
        {
            using var slot = new CtsSlot();
            var first = slot.Renew();
            var second = slot.Renew();
            Assert.Multiple(() =>
            {
                Assert.That(first.IsCancellationRequested, Is.True);
                Assert.That(second.IsCancellationRequested, Is.False);
                Assert.That(slot.Token, Is.EqualTo(second));
            });
        }

        void Renew_WhenTheSlotIsDisposed_ShouldGiveACancelledToken()
        {
            var slot = new CtsSlot();
            slot.Dispose();
            Assert.That(slot.Renew().IsCancellationRequested, Is.True);
        }

        // Renewing during cancellation: the callback of the old token renews the slot, or throws; nothing propagates, the slot stays sound.
        void Renew_WhenACallbackOfThePreviousTokenRenewsOrThrows_ShouldNotThrow()
        {
            using var slot = new CtsSlot();
            var renewedInside = CancellationToken.None;
            slot.Renew().Register(() => renewedInside = slot.Renew());
            slot.Token.Register(() => throw new InvalidOperationException("rappel fautif"));
            CancellationToken last = default;
            Assert.DoesNotThrow(() => last = slot.Renew());
            Assert.DoesNotThrow(slot.Dispose);
            Assert.Multiple(() =>
            {
                Assert.That(renewedInside.IsCancellationRequested, Is.True);
                Assert.That(last.IsCancellationRequested, Is.True);
            });
        }

        void Token_WhenReadTwice_ShouldBeTheSameUntilCancel()
        {
            using var slot = new CtsSlot();
            var first = slot.Token;
            Assert.That(slot.Token, Is.EqualTo(first));
            slot.Cancel();
            Assert.Multiple(() =>
            {
                Assert.That(first.IsCancellationRequested, Is.True);
                Assert.That(slot.Token.IsCancellationRequested, Is.False);
            });
        }
    }
}
