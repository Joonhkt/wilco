using Wilco.FakePve;

// FAKEPVE_MODE=services: fake Odoo, Teams webhook, SMTP mailbox, Semaphore, Guacamole and Uptime Kuma (see FakeServicesOptions), port
// 8090.
if (FakeServicesOptions.IsServicesMode(Environment.GetEnvironmentVariable("FAKEPVE_MODE")))
{
    var services = FakeServicesOptions.FromEnvironment();
    var servicesApp = FakeServicesApp.Build(services, args, builder =>
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
            builder.WebHost.UseUrls("http://0.0.0.0:8090");
    });
    servicesApp.Logger.LogWarning(
        "Faux services de démonstration : Odoo (base {Database}), webhook Teams, boîte mail (SMTP {Port}), Semaphore (Proxmox visé : {SemaphorePve}), " +
        "Guacamole (compte {User}), Uptime Kuma",
        services.OdooDatabase, services.SmtpPort, services.SemaphorePveUrl ?? "aucun, journal seulement", services.GuacamoleUser);
    await servicesApp.RunAsync();
    return;
}

// Fake Proxmox VE for the demo and the tests. Settings: FAKEPVE_* variables (see FakePveOptions),
// listening port through ASPNETCORE_URLS (default http://0.0.0.0:8006).
var options = FakePveOptions.FromEnvironment();
var app = FakePveApp.Build(options, args, builder =>
{
    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
        builder.WebHost.UseUrls("http://0.0.0.0:8006");
});

app.Logger.LogWarning("Faux Proxmox « {Cluster} » : {Nodes} nœuds, jeton {TokenId}", options.ClusterName, options.NodeCount, options.TokenId);
await app.RunAsync();
