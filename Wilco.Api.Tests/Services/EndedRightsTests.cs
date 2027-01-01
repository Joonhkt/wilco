using Entities.Models;
using Entities.Settings;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Rights of the VMs deleted, or replaced under their number, while wilco was stopped.</summary>
[TestFixture]
public sealed class EndedRightsTests
{
    private static readonly DateTimeOffset _Now = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task RetainGuests_WhenVmsWereDeletedOrReplacedMeanwhile_ShouldSuspendTheRightsOlderThanEachEnd()
    {
        var rights = Substitute.For<IRightsService>();
        rights.GuestsWithRightsAsync("dc", Arg.Any<CancellationToken>()).Returns([101, 102, 103, 104]);
        var suspended = new List<string>();
        rights.WhenForAnyArgs(r => r.SuspendGuestsAsync(default!, default!, default, default))
            .Do(call => suspended.Add($"{string.Join(',', call.Arg<IReadOnlyCollection<int>>())}<{call.Arg<DateTimeOffset>():HH:mm}"));
        var guests = Substitute.For<IGuestOperationsService>();
        guests.GetCreationAsync("dc", 102, Arg.Any<CancellationToken>()).Returns(new GuestCreation(_Now.AddHours(-1), null));
        guests.GetCreationAsync("dc", 103, Arg.Any<CancellationToken>()).Returns(new GuestCreation(null, null));
        guests.GetCreationAsync("dc", 104, Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.NotFound("hidden"));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds).Returns(60);

        await new EndedRights(rights, guests, Substitute.For<IAccessContext>(), settings, new ManualTimeProvider(_Now))
            .RetainGuestsAsync("dc", new HashSet<int> { 102, 103, 104 }, CancellationToken.None);

        Assert.That(suspended, Is.EqualTo(new[] { "101<08:00", "102<06:59" }), "101 deleted, 102 born at 07:00; 103 of unknown birth, 104 hidden: untouched");
    }
}
