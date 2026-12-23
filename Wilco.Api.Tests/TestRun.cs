using Wilco.Api.Tests.Integration;

// Test classes in parallel; the tests of a same class stay one after the other, a [NonParallelizable] class runs alone.
// Number of classes at the same time: "dotnet test" takes it from WILCO_TEST_WORKERS (8 by default, Wilco.Api.Tests.csproj);
// the attribute below only serves runners without this setting (editor). Everything sequential:
// dotnet test Wilco.slnx -- NUnit.NumberOfTestWorkers=0
[assembly: Parallelizable(ParallelScope.Fixtures)]
[assembly: LevelOfParallelism(16)]
// Tests in French whatever the machine (translated messages, Messages.en.resx): a workstation or a VM in English
// (LANG=en_US) would otherwise read the English texts.
[assembly: SetCulture("fr-FR")]
[assembly: SetUICulture("fr-FR")]

namespace Wilco.Api.Tests;

/// <summary>
///     Start of the run: the address names of datacenters are turned off (several APIs, same names: links keep the identifier).
///     End: the template database of the integration tests (<see cref="ApiFactory" />) is deleted.
/// </summary>
[SetUpFixture]
public sealed class TestRun
{
    [OneTimeSetUp]
    public void KeepIdsInLinks() => global::Entities.Services.RouteNames.Enabled = false;

    /// <summary>
    ///     File watchers in polling mode for all test hosts (WebApplicationFactory, reloaded appsettings): without this each test
    ///     API takes inotify instances, whose machine limit (shared between sessions) makes tests fail at startup.
    ///     A value already set by the environment is respected.
    /// </summary>
    [OneTimeSetUp]
    public void UsePollingFileWatcher()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER") is null)
            Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "true");
    }

    /// <summary>
    ///     Application name: shared by the whole process, hence by all test APIs. Only a
    ///     <see cref="ChangesAppNameAttribute" /> class (which runs alone) changes it; elsewhere, the change is refused at the source.
    /// </summary>
    [OneTimeSetUp]
    public void GuardAppName() => global::Entities.Localization.AppIdentity.Changed += ChangesAppNameAttribute.Guard;

    [OneTimeTearDown]
    public void ReleaseAppName() => global::Entities.Localization.AppIdentity.Changed -= ChangesAppNameAttribute.Guard;

    [OneTimeTearDown]
    public void DropTemplate() => ApiFactory.DropTemplate();
}
