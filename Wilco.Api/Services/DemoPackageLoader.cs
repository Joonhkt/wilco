using Wilco.Api.Auth;

namespace Wilco.Api.Services;

/// <summary>
///     Demo: at the first startup on an empty database, the demo image ("Demo" badge, <c>wilco-demo.zip</c> package present)
///     loads its data through the configuration import, like the "Load the demo data" button.
/// </summary>
internal sealed class DemoPackageLoader(IConfigurationTransferService transfer, IConfiguration configuration, ILogger<DemoPackageLoader> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!string.Equals(configuration["Ui:Edition"], AiExplainService.DemoEdition, StringComparison.Ordinal)
            || !(await transfer.DemoAsync(cancellationToken)).Available)
            return;
        await transfer.LoadDemoAsync(AppUser.System, cancellationToken);
        logger.LogWarning("Démo : données chargées depuis le paquet de démo");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
