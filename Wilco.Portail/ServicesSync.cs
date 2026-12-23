using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Wilco.Portail;

/// <summary>Services of the /sync link, registered with or without the client screens (the link never depends on the screens).</summary>
internal static class ServicesSync
{
    public static void Ajouter(IServiceCollection services, ReglagesPortail reglages, string donnees)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new MagasinPortail(donnees));
        services.AddSingleton(reglages);
        services.TryAddSingleton<ReglagesPoussesPortail>();
        services.TryAddSingleton<ThemeActifPortail>();
        services.TryAddSingleton<AnnuairePortail>();
        services.AddSingleton(sp => new ServeurSync(sp.GetRequiredService<MagasinPortail>(), TimeProvider.System, reglages.ValiditeDemande, reglages.Conservation,
            sp.GetRequiredService<AnnuairePortail>(), sp.GetRequiredService<ThemeActifPortail>(), sp.GetRequiredService<ReglagesPoussesPortail>(),
            reglages.ValiditeRestauration));
        services.AddSingleton<LienSync>();
    }
}
