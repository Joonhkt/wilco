using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboHomeTests
{
    private static LaboEnvironmentDto Env(LaboState state = LaboState.Ready, LaboExtensionState? request = null, params string[] statuses) => new()
    {
        Id = "e1",
        Name = "combo-sso",
        State = state,
        Vms = [.. statuses.Select((s, i) => new LaboVmDto { VmId = 100 + i, Name = $"ab-combosso-{i + 1}", Status = s })],
        LastRequest = request is { } r ? new LaboExtensionRequestDto { State = r } : null
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Progress_WhenCreationIsHalfway_ShouldGiveDoneTotalCurrentStepAndSegments", Progress_WhenCreationIsHalfway_ShouldGiveDoneTotalCurrentStepAndSegments),
            ("Project_WhenCreationFillsTheQuota_ShouldGiveBeforeAfterAndOverflow", Project_WhenCreationFillsTheQuota_ShouldGiveBeforeAfterAndOverflow),
            ("CountAndFilter_WhenPoolMixesMineOthersAndShared_ShouldSplitThem", CountAndFilter_WhenPoolMixesMineOthersAndShared_ShouldSplitThem),
            ("Look_WhenStatesAndVmsVary_ShouldGiveTheCardLook", Look_WhenStatesAndVmsVary_ShouldGiveTheCardLook),
            ("Fits_WhenModelExceedsTheRemainingMemory_ShouldBeFalse", Fits_WhenModelExceedsTheRemainingMemory_ShouldBeFalse),
            ("Actions_WhenSelfServiceIsUsed_ShouldOfferTheRequestToItUnlessOneIsPending", Actions_WhenSelfServiceIsUsed_ShouldOfferTheRequestToItUnlessOneIsPending),
            ("Progress_WhenNoStepRunsAndOneFailed_ShouldNameTheNextPendingStep", Progress_WhenNoStepRunsAndOneFailed_ShouldNameTheNextPendingStep),
            ("Actions_WhenExpired_ShouldOnlyOfferTheExtension", Actions_WhenExpired_ShouldOnlyOfferTheExtension),
            ("Actions_WhenCreatingFailedOrDeleting_ShouldOfferNothing", Actions_WhenCreatingFailedOrDeleting_ShouldOfferNothing),
            ("Actions_WhenAVmIsStopped_ShouldPutStartFirstAndLeaveCleanStateToTheMenu", Actions_WhenAVmIsStopped_ShouldPutStartFirstAndLeaveCleanStateToTheMenu),
            ("Actions_WhenStoppedAndExpiringSoon_ShouldOfferExtendAsAnIcon", Actions_WhenStoppedAndExpiringSoon_ShouldOfferExtendAsAnIcon),
            ("Actions_WhenRunningAndExpiringSoon_ShouldPutExtendFirstAndShutdownAside", Actions_WhenRunningAndExpiringSoon_ShouldPutExtendFirstAndShutdownAside),
            ("Actions_WhenRunningAndFarFromExpiry_ShouldPutShutdownFirst", Actions_WhenRunningAndFarFromExpiry_ShouldPutShutdownFirst),
            ("Placement_WhenVmsShareANode_ShouldGroupThemInOrder", Placement_WhenVmsShareANode_ShouldGroupThemInOrder),
            ("""EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments (true, true, "/lab")""", () => EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments(true, true, "/lab")),
            ("""EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments (true, false, "/lab")""", () => EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments(true, false, "/lab")),
            ("""EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments (false, true, "/lab/all")""", () => EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments(false, true, "/lab/all")),
            ("EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments (false, false, null)", () => EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments(false, false, null)));

        void Progress_WhenCreationIsHalfway_ShouldGiveDoneTotalCurrentStepAndSegments()
        {
            var job = new JobDto
            {
                Id = "j", Tool = "labo", Title = "Création", DatacenterId = "dc", DatacenterName = "Lyon", RequestedBy = "AM",
                Steps =
                [
                    new JobStepDto { Label = "Cloner", State = JobState.Ok },
                    new JobStepDto { Label = "Configurer", State = JobState.Ok },
                    new JobStepDto { Label = "Démarrer", State = JobState.Ok },
                    new JobStepDto { Label = "Premier démarrage", State = JobState.Running, StartedAt = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero) },
                    new JobStepDto { Label = "État propre", State = JobState.Pending }
                ]
            };

            var progress = LaboHome.Progress(job);

            Assert.Multiple(() =>
            {
                Assert.That(progress.Since, Is.EqualTo(new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero)), "temps écoulé de l'étape en cours");
                Assert.That(progress.Done, Is.EqualTo(3));
                Assert.That(progress.Total, Is.EqualTo(5));
                Assert.That(progress.Current, Is.EqualTo("Premier démarrage"));
                Assert.That(progress.Segments, Is.EqualTo(new[]
                {
                    LaboStepLook.Done, LaboStepLook.Done, LaboStepLook.Done, LaboStepLook.Running, LaboStepLook.Pending
                }));
            });
        }

        void Project_WhenCreationFillsTheQuota_ShouldGiveBeforeAfterAndOverflow()
        {
            var quota = new LaboQuotaDto { MaxEnvironments = 4, MaxMemoryMb = 32 * 1024 };

            var full = LaboHome.Project(quota, 3, 22 * 1024, 10 * 1024);
            var over = LaboHome.Project(quota, 4, 30 * 1024, 4 * 1024);

            Assert.Multiple(() =>
            {
                Assert.That(full.EnvironmentsAfter, Is.EqualTo(4));
                Assert.That(full.MemoryAfterMb, Is.EqualTo(32 * 1024));
                Assert.That(full.EnvironmentsOver || full.MemoryOver, Is.False);
                Assert.That(full.EnvironmentsBeforeFraction, Is.EqualTo(0.75));
                Assert.That(full.MemoryAfterFraction, Is.EqualTo(1));
                Assert.That(over.EnvironmentsOver, Is.True);
                Assert.That(over.MemoryOver, Is.True);
                Assert.That(over.MemoryAfterFraction, Is.EqualTo(1), "bornée à la barre pleine");
                Assert.That(LaboHome.Project(new LaboQuotaDto { MaxEnvironments = 0, MaxMemoryMb = 0 }, 0, 0, 0).EnvironmentsBeforeFraction, Is.EqualTo(1));
            });
        }

        void CountAndFilter_WhenPoolMixesMineOthersAndShared_ShouldSplitThem()
        {
            LaboPoolVmDto[] vms =
            [
                new() { Name = "ab-combosso-1", Mine = true },
                new() { Name = "vm-build-1", Mine = true },
                new() { Name = "sd-recette-1" },
                new() { Name = "labo-dc01", Shared = true }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(LaboHome.Count(vms), Is.EqualTo(new LaboPoolCounts(4, 2, 1, 1)));
                Assert.That(LaboHome.Filter(vms, LaboPoolFilter.All), Has.Count.EqualTo(4));
                Assert.That(LaboHome.Filter(vms, LaboPoolFilter.Mine).Select(v => v.Name), Is.EqualTo(new[] { "ab-combosso-1", "vm-build-1" }));
                Assert.That(LaboHome.Filter(vms, LaboPoolFilter.Others), Has.Count.EqualTo(1));
                Assert.That(LaboHome.Filter(vms, LaboPoolFilter.Shared).Select(v => v.Name), Is.EqualTo(new[] { "labo-dc01" }));
            });
        }

        void Look_WhenStatesAndVmsVary_ShouldGiveTheCardLook()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboHome.Look(Env(LaboState.Ready, null, "running", "running")), Is.EqualTo(LaboLook.Running));
                Assert.That(LaboHome.Look(Env(LaboState.Ready, null, "running", "stopped")), Is.EqualTo(LaboLook.Partial));
                Assert.That(LaboHome.Look(Env(LaboState.Ready, null, "stopped")), Is.EqualTo(LaboLook.Stopped));
                Assert.That(LaboHome.Look(Env(LaboState.Ready)), Is.EqualTo(LaboLook.Stopped));
                Assert.That(LaboHome.Look(Env(LaboState.Creating, null, "running")), Is.EqualTo(LaboLook.Creating));
                Assert.That(LaboHome.Look(Env(LaboState.Failed)), Is.EqualTo(LaboLook.Failed));
                Assert.That(LaboHome.Look(Env(LaboState.Expired, null, "stopped")), Is.EqualTo(LaboLook.Expired));
                Assert.That(LaboHome.Look(Env(LaboState.Deleting)), Is.EqualTo(LaboLook.Deleting));
            });
        }

        void Fits_WhenModelExceedsTheRemainingMemory_ShouldBeFalse()
        {
            var quota = new LaboQuotaDto { MaxEnvironments = 4, MaxMemoryMb = 32 * 1024 };

            Assert.Multiple(() =>
            {
                Assert.That(LaboHome.RemainingMemoryMb(quota, 22 * 1024), Is.EqualTo(10 * 1024));
                Assert.That(LaboHome.Fits(quota, 22 * 1024, 10 * 1024), Is.True);
                Assert.That(LaboHome.Fits(quota, 22 * 1024, 14 * 1024), Is.False);
                Assert.That(LaboHome.RemainingMemoryMb(quota, 40 * 1024), Is.Zero);
            });
        }

        void Actions_WhenSelfServiceIsUsed_ShouldOfferTheRequestToItUnlessOneIsPending()
        {
            var request = LaboHome.Actions(Env(LaboState.Ready, null, "running"), expiresSoon: true, canExtend: false);
            var pending = LaboHome.Actions(Env(LaboState.Ready, LaboExtensionState.Pending, "running"), expiresSoon: true, canExtend: false);

            Assert.Multiple(() =>
            {
                Assert.That(request.Primary, Is.EqualTo(LaboCardAction.RequestExtension));
                Assert.That(pending.Primary, Is.EqualTo(LaboCardAction.Shutdown));
                Assert.That(pending.Secondary, Is.Empty);
            });
        }

        void Progress_WhenNoStepRunsAndOneFailed_ShouldNameTheNextPendingStep()
        {
            var job = new JobDto
            {
                Id = "j", Tool = "labo", Title = "Création", DatacenterId = "dc", DatacenterName = "Lyon", RequestedBy = "AM",
                Steps = [new JobStepDto { Label = "Cloner", State = JobState.Error }, new JobStepDto { Label = "Configurer" }]
            };

            var progress = LaboHome.Progress(job);

            Assert.That(progress.Current, Is.EqualTo("Configurer"));
            Assert.That(progress.Segments, Is.EqualTo(new[] { LaboStepLook.Failed, LaboStepLook.Pending }));
        }

        void Actions_WhenExpired_ShouldOnlyOfferTheExtension()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboHome.Actions(Env(LaboState.Expired, null, "stopped"), true, true), Is.EqualTo(new LaboCardActions(LaboCardAction.Extend, [])).Using(_Comparer));
                Assert.That(LaboHome.Actions(Env(LaboState.Expired, null, "stopped"), true, false).Primary, Is.EqualTo(LaboCardAction.RequestExtension));
                Assert.That(LaboHome.Actions(Env(LaboState.Expired, LaboExtensionState.Pending, "stopped"), true, false).Primary, Is.Null);
            });
        }

        void Actions_WhenCreatingFailedOrDeleting_ShouldOfferNothing()
        {
            foreach (var state in new[] { LaboState.Creating, LaboState.Failed, LaboState.Deleting })
            {
                var actions = LaboHome.Actions(Env(state, null, "running"), true, true);
                Assert.That(actions.Primary, Is.Null, state.ToString());
                Assert.That(actions.Secondary, Is.Empty, state.ToString());
            }
        }

        void Actions_WhenAVmIsStopped_ShouldPutStartFirstAndLeaveCleanStateToTheMenu()
        {
            var actions = LaboHome.Actions(Env(LaboState.Ready, null, "running", "stopped"), expiresSoon: false, canExtend: true);

            Assert.That(actions.Primary, Is.EqualTo(LaboCardAction.Start));
            Assert.That(actions.Secondary, Is.Empty);
        }

        void Actions_WhenStoppedAndExpiringSoon_ShouldOfferExtendAsAnIcon()
        {
            var actions = LaboHome.Actions(Env(LaboState.Ready, null, "stopped"), expiresSoon: true, canExtend: true);

            Assert.That(actions.Primary, Is.EqualTo(LaboCardAction.Start));
            Assert.That(actions.Secondary, Is.EqualTo(new[] { LaboCardAction.Extend }));
        }

        void Actions_WhenRunningAndExpiringSoon_ShouldPutExtendFirstAndShutdownAside()
        {
            var actions = LaboHome.Actions(Env(LaboState.Ready, null, "running", "running"), expiresSoon: true, canExtend: true);

            Assert.That(actions.Primary, Is.EqualTo(LaboCardAction.Extend));
            Assert.That(actions.Secondary, Is.EqualTo(new[] { LaboCardAction.Shutdown }));
        }

        void Actions_WhenRunningAndFarFromExpiry_ShouldPutShutdownFirst()
        {
            var actions = LaboHome.Actions(Env(LaboState.Ready, null, "running"), expiresSoon: false, canExtend: true);

            Assert.That(actions.Primary, Is.EqualTo(LaboCardAction.Shutdown));
            Assert.That(actions.Secondary, Is.Empty);
        }

        void Placement_WhenVmsShareANode_ShouldGroupThemInOrder()
        {
            var groups = LaboHome.Placement(["pve-lyon-01", "pve-lyon-02", "pve-lyon-01", ""]);

            Assert.That(groups, Is.EqualTo(new[] { new LaboPlacementGroup("pve-lyon-01", 2), new LaboPlacementGroup("pve-lyon-02", 1) }));
        }

        void EnvironmentNavHref_WhenTheEnvironmentIsSomeoneElses_ShouldNotLightMyEnvironments(bool mine, bool seesAll, string? expected) =>
            Assert.That(LaboHome.EnvironmentNavHref(mine, seesAll), Is.EqualTo(expected));
    }

    private static readonly IEqualityComparer<LaboCardActions> _Comparer = EqualityComparer<LaboCardActions>.Create(
        (a, b) => a is not null && b is not null && a.Primary == b.Primary && a.Secondary.SequenceEqual(b.Secondary));
}
