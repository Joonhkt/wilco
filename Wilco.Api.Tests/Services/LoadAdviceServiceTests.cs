using Entities.Models;
using Entities.Settings;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Ask the AI" of the Load report: the report is reread server side, the message is masked, the demo answers without a key.</summary>
[TestFixture]
public sealed class LoadAdviceServiceTests
{
    private static readonly AppUser _User = new("1", "a@b.c", [], null, null);

    private static LoadReportDto Report() => new()
    {
        Datacenters =
        [
            new LoadDatacenterDto
            {
                DatacenterId = "d1", DatacenterName = "Prod", Nodes = [new LoadVcpuDto { Node = "pve-node-11", Cores = 8 }],
                CpuGuests = [new LoadCpuGuestDto { VmId = 1, Name = "secret-vm", VCpus = 8, PeakCores = 1 }]
            }
        ]
    };

    private static (LoadAdviceService Service, IAiExplainService Ai, ILoadReportService Report) Create(string? answer)
    {
        var report = Substitute.For<ILoadReportService>();
        report.GetAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Report());
        var ai = Substitute.For<IAiExplainService>();
        ai.AskAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(answer);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ChargeSettings.RecoAiMaxTokens).Returns(1500);
        return (new LoadAdviceService(report, ai, settings, TimeProvider.System), ai, report);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("AdviseCapacityAsync_WhenAnswered_ShouldSendTheAxisFiguresAndRestoreNames", AdviseCapacityAsync_WhenAnswered_ShouldSendTheAxisFiguresAndRestoreNames),
            ("AdviseAsync_WhenAnswered_ShouldSendOnlyMaskedFiguresAndRestoreNamesInTheAnswer", AdviseAsync_WhenAnswered_ShouldSendOnlyMaskedFiguresAndRestoreNamesInTheAnswer),
            ("AdviseCapacityAsync_WhenAiNotConfigured_ShouldPropagateTheRefusalAndNoSection", AdviseCapacityAsync_WhenAiNotConfigured_ShouldPropagateTheRefusalAndNoSection),
            ("AdviseAsync_WhenModelRefuses_ShouldReturnRefused", AdviseAsync_WhenModelRefuses_ShouldReturnRefused),
            ("AdviseCapacityAsync_WhenDatacenterHasNoCapacity_ShouldRefuseWithoutCallingTheAi", AdviseCapacityAsync_WhenDatacenterHasNoCapacity_ShouldRefuseWithoutCallingTheAi),
            ("AdviseAsync_WhenNoAxis_ShouldRefuseBeforeAnyCall", AdviseAsync_WhenNoAxis_ShouldRefuseBeforeAnyCall),
            ("AdviseCapacityAsync_WhenNoDatacenter_ShouldRefuseBeforeAnyCall", AdviseCapacityAsync_WhenNoDatacenter_ShouldRefuseBeforeAnyCall),
            ("DemoAnswer_WhenAxesAsked_ShouldBeReadableByTheParser", () => { DemoAnswer_WhenAxesAsked_ShouldBeReadableByTheParser(); return Task.CompletedTask; }));

        async Task AdviseCapacityAsync_WhenAnswered_ShouldSendTheAxisFiguresAndRestoreNames()
        {
            var (service, ai, report) = Create("- Ajouter de la RAM sur node-1");
            report.GetAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new LoadReportDto
            {
                Datacenters =
                [
                    new LoadDatacenterDto
                    {
                        DatacenterId = "d1", DatacenterName = "Prod", Nodes = [new LoadVcpuDto { Node = "pve-node-11" }],
                        Capacity = new LoadCapacityDto { Axes = [new LoadFillDto { Axis = LoadAxis.Ram, P95 = 82, VerdictText = "Manque de RAM" }], Hosts = [new LoadCapacityHostDto { Node = "pve-node-11" }] }
                    }
                ]
            });

            var result = await service.AdviseCapacityAsync(new AiCapacityAdviceRequest { Datacenter = "d1", Axis = LoadAxis.Ram }, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.Items.Single(), Is.EqualTo("Ajouter de la RAM sur pve-node-11"));
                ai.Received(1).AskAsync(Arg.Any<string>(), Arg.Is<string>(p => p.Contains("Manque de RAM") && p.Contains("p95 82 %") && !p.Contains("Prod")),
                    1500, Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
            });
        }

        async Task AdviseAsync_WhenAnswered_ShouldSendOnlyMaskedFiguresAndRestoreNamesInTheAnswer()
        {
            var (service, ai, report) = Create("## Cpu\n- Réduire vm-1 de 8 à 2");

            var result = await service.AdviseAsync(new AiLoadAdviceRequest { Datacenter = "d1", Axes = [LoadRecAxis.Cpu] }, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.Sections.Single().Items.Single(), Is.EqualTo("Réduire secret-vm de 8 à 2"));
                Assert.That(report.ReceivedCalls().Count(), Is.EqualTo(1));
                ai.Received(1).AskAsync(Arg.Any<string>(), Arg.Is<string>(p => !p.Contains("secret-vm") && !p.Contains("pve-node-11") && !p.Contains("Prod") && p.Contains("vm-1")),
                    1500, Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
            });
        }

        async Task AdviseCapacityAsync_WhenAiNotConfigured_ShouldPropagateTheRefusalAndNoSection()
        {
            var (service, ai, report) = Create("- x");
            report.GetAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new LoadReportDto
            {
                Datacenters = [new LoadDatacenterDto { DatacenterId = "d1", DatacenterName = "Prod", Capacity = new LoadCapacityDto { Axes = [new LoadFillDto { Axis = LoadAxis.Cpu }] } }]
            });
            ai.AskAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns<Task<string?>>(_ => throw ApiException.Conflict("IA désactivée"));

            await Assert.ThatAsync(() => service.AdviseCapacityAsync(new AiCapacityAdviceRequest { Datacenter = "d1", Axis = LoadAxis.Cpu }, _User, CancellationToken.None), Throws.TypeOf<ApiException>());
        }

        async Task AdviseAsync_WhenModelRefuses_ShouldReturnRefused()
        {
            var (service, _, _) = Create(null);

            var result = await service.AdviseAsync(new AiLoadAdviceRequest { Axes = [LoadRecAxis.Ram] }, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.Refused, Is.True);
                Assert.That(result.Sections, Is.Empty);
            });
        }

        async Task AdviseCapacityAsync_WhenDatacenterHasNoCapacity_ShouldRefuseWithoutCallingTheAi()
        {
            var (service, ai, _) = Create("- x");

            var result = await service.AdviseCapacityAsync(new AiCapacityAdviceRequest { Datacenter = "d1", Axis = LoadAxis.Cpu }, _User, CancellationToken.None);

            Assert.That(result.Refused, Is.True);
            await ai.DidNotReceive().AskAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        async Task AdviseAsync_WhenNoAxis_ShouldRefuseBeforeAnyCall()
        {
            var (service, ai, _) = Create("x");

            await Assert.ThatAsync(() => service.AdviseAsync(new AiLoadAdviceRequest(), _User, CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(ai.ReceivedCalls(), Is.Empty);
        }

        async Task AdviseCapacityAsync_WhenNoDatacenter_ShouldRefuseBeforeAnyCall()
        {
            var (service, ai, report) = Create("- x");

            await Assert.ThatAsync(() => service.AdviseCapacityAsync(new AiCapacityAdviceRequest { Axis = LoadAxis.Cpu }, _User, CancellationToken.None), Throws.TypeOf<ApiException>());
            Assert.That(report.ReceivedCalls(), Is.Empty);
        }

        void DemoAnswer_WhenAxesAsked_ShouldBeReadableByTheParser()
        {
            var axes = new[] { LoadRecAxis.Cpu, LoadRecAxis.Hardware };

            var sections = LoadAdviceRules.Parse(DemoAiAnswers.LoadAdvice(axes), axes);

            Assert.That(sections.Select(s => s.Axis), Is.EqualTo(axes));
        }
    }
}
