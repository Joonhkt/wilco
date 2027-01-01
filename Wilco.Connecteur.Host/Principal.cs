using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.MiseAJour;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Tunnel;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Connecteur.Host;

/// <summary>Entry point of the host (no top-level statements: a single <c>Program</c> visible to the tests, the core's).</summary>
internal static class Principal
{
    private static async Task<int> Main(string[] args)
    {
        // Connector host (wilco-connecteur image): no inbound port; opens the tunnel to the core and executes its signed orders.
        // Enrollment of the VM; revoquer-coeur.
        if (args.Length > 0 && args[0] == "enroler")
        {
            using var arret = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                arret.Cancel();
            };
            return await Enroleur.ExecuterAsync(args[1..], Console.Out, Console.Error, arret.Token, entree: Console.In);
        }

        // Served datacenters: before linking, without complete configuration; token secret from input.
        if (args.Length > 0 && args[0] == "datacenter")
            return DatacentersHote.Executer(args[1..], Console.In, Console.Out, Console.Error);

        // Update by signed images: called by the VM's tool (disposable container of the running image) or the operator.
        if (args.Length > 0 && args[0] == "maj")
        {
            var configuration = new ConfigurationBuilder().AddJsonFile("/etc/wilco-connecteur/connecteur.json", optional: true, reloadOnChange: false).Build();
            var maj = configuration.GetSection(OptionsHote.Section).Get<OptionsHote>()?.MiseAJour ?? new OptionsMiseAJour();
            return MiseAJourHote.Executer(args[1..], maj, Console.In, Console.Out, Console.Error, DateTimeOffset.Now);
        }

        if (args.Length > 0 && args[0] == "secret")
        {
            Console.Error.WriteLine($"Commande « {args[0]} » : pas encore disponible.");
            return 2;
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(args.Length > 0 && args[0] is "etat" or "revoquer-coeur" ? args[1..]
            : args.Length > 1 && args[0] == "jeton-provisionnement" ? args[2..] : args);
        builder.Configuration.AddJsonFile("/etc/wilco-connecteur/connecteur.json", optional: true, reloadOnChange: false);
        var options = builder.Configuration.GetSection(OptionsHote.Section).Get<OptionsHote>() ?? new OptionsHote();
        if (options.Manquants() is { Count: > 0 } manquants)
        {
            Console.Error.WriteLine($"Configuration incomplète : {string.Join(", ", manquants.Select(m => $"{OptionsHote.Section}:{m}"))}.");
            return 1;
        }

        if (!CertificatsTunnel.IdValide(options.Id))
        {
            Console.Error.WriteLine("Identifiant du connecteur invalide (a-z, 0-9, tiret).");
            return 1;
        }

        if (args.Length > 0 && args[0] == "etat")
        {
            Console.WriteLine($"Connecteur {options.Id} → {options.Coeur} ; {options.Datacenters.Count} datacenter(s).");
            return 0;
        }

        var dossier = Path.GetDirectoryName(Path.GetFullPath(options.Certificat!))!;
        using var journaux = LoggerFactory.Create(l => l.AddSimpleConsole());
        // Core keys (keyring, revocations): state folder specific to the enrollment, /etc read-only.
        var dossierCles = TrousseauHote.DossierEtat(options.Coffre, options.Certificat!, options.KidCoeur!, options.CleCoeur!);
        if (args.Length > 0 && args[0] == "revoquer-coeur")
            return TrousseauHote.Revoquer(dossier, dossierCles, options.KidCoeur!, options.CleCoeur!, Console.Out,
                journaux.CreateLogger("Wilco.Connecteur.Cles"));
        // VM vault (provisioning and personal tokens): its folder writable, never copied to the core.
        var coffre = new CoffreFichier(options.Coffre, journaux.CreateLogger("Wilco.Connecteur.Coffre"));
        if (args.Length > 1 && args[0] == "jeton-provisionnement")
        {
            // Typed for the address of the configuration: tied to it first, otherwise the next start would take it for that of a former address.
            if (options.Datacenters.FirstOrDefault(d => d.Id == args[1]) is { } servi)
                AdressesJetons.Lier(coffre, servi.Id, servi.Connexion("").EnteredUrls, 0, marquer: false);
            return CoffreHote.JetonProvisionnement(coffre, args[1], [.. options.Datacenters.Select(d => d.Id)], Console.In, Console.Out, Console.Error);
        }

        // Renewal cut between the certificate and its key: completed here, before the pair is read.
        if (Path.GetDirectoryName(Path.GetFullPath(options.Cle!)) == dossier
            && new FichiersConnecteur(dossier).ReprendrePaire(Path.GetFileName(options.Cle!), Path.GetFileName(options.Certificat!)))
            journaux.CreateLogger("Wilco.Connecteur.Tunnel").LogInformation("Renouvellement du certificat interrompu : terminé au démarrage");
        // Renewed pair (state folder) read first, that of the enrollment (/etc, read-only) as fallback.
        var paire = PaireTls.Choisir(options.Certificat!, options.Cle!, PaireTls.Dossier(options), journaux.CreateLogger("Wilco.Connecteur.Tunnel"));
        var certificat = X509Certificate2.CreateFromPemFile(paire.Certificat, paire.Cle);
        var ac = X509Certificate2.CreateFromPem(File.ReadAllText(options.Ac!));
        // Core keys kept on the VM: rotation through the tunnel, revocation by revoquer-coeur.
        var cles = TrousseauHote.Charger(dossier, dossierCles, options.KidCoeur!, options.CleCoeur!, TimeProvider.System, journaux.CreateLogger("Wilco.Connecteur.Cles"));
        var trousseau = cles.Trousseau;
        var reglages = new ReglagesHote(builder.Configuration.GetSection("Reglages").GetChildren().ToDictionary(c => c.Key, c => c.Value));

        // SSH keys of the nodes seen at the first connection, required afterwards; next to the vault, kept across restarts.
        var clesHotes = new ClesHotesFichier(Path.Combine(options.Coffre, "cles-hotes.json"), journaux.CreateLogger("Wilco.Connecteur.Ssh"));

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(sp => new DossierMiseAJour(options.MiseAJour.Dossier, options.MiseAJour.Fenetre,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Wilco.Connecteur.MiseAJour")));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(sp => new JournalOrdres(TimeProvider.System, ligne => sp.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Wilco.Connecteur.Journal")
            .LogInformation("Journal {Numero} : ordre {Ordre} ({Corps}) sur {Datacenter} → {Statut} {Code} ; {Empreinte}", ligne.Numero, ligne.Ordre,
                ligne.Corps, ligne.Datacenter, ligne.Statut, ligne.Code, ligne.Empreinte)));
        // Trusted passkeys of the production (public keys, passkeys.json next to the certificate, set by the production's admin): only they
        // sign a scope or the rotation of the core key; the scope counter lives in the data folder (never reset).
        var armement = new ArmementDistant(options.Id!, [.. options.Datacenters.Select(d => d.Id)],
            new StockPasskeysFichier(Path.Combine(dossier, "passkeys.json")), new VerificateurFido2(() => options.OriginePasskeys,
                journaux.CreateLogger("Wilco.Connecteur.Passkeys")), reglages,
            new CompteurPorteesFichier(Path.Combine(options.Coffre, "portees-comptees.json"), TimeProvider.System), TimeProvider.System,
            journaux.CreateLogger("Wilco.Connecteur.Passkeys"),
            // Scopes revoked by the core and seen (offline window), next to the counter: never lost on restart.
            new RevocationsPortees(Path.Combine(options.Coffre, "portees-revoquees.json"), TimeProvider.System));
        cles.Garde = annonce => armement.RotationSigneeAsync(annonce, CancellationToken.None).GetAwaiter().GetResult();
        builder.Services.AddSingleton(sp =>
        {
            var connecteur = new ConnecteurLocal(options.Id!, trousseau, new ProxmoxHttpHandlerFactory(reglages),
                armement, reglages, TimeProvider.System,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<ConnecteurLocal>(), coffre: coffre, cibles: new CiblesHote(options.Datacenters, cles: clesHotes),
                distant: true, miseAJour: sp.GetRequiredService<DossierMiseAJour>(),
                poolsClients: id => options.Datacenters.FirstOrDefault(d => d.Id == id)?.PoolsClients ?? []);
            foreach (var datacenter in options.Datacenters)
                connecteur.Ouvrir(datacenter.Connexion(File.ReadAllText(datacenter.FichierSecret).Trim(),
                    datacenter.FichierAc is { } ac ? File.ReadAllText(ac) : null));
            return connecteur;
        });
        builder.Services.AddSingleton(sp => new ServiceOrdres(sp.GetRequiredService<ConnecteurLocal>(), sp.GetRequiredService<JournalOrdres>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<ServiceOrdres>()) {
                AnnonceRecue = charge => cles.Recevoir(charge.Span),
                Lien = ouvert => ouvert ? armement.LienOuvertAsync(CancellationToken.None) : armement.LienFermeAsync(CancellationToken.None)
            });
        builder.Services.AddHostedService(_ => new SurveillanceRevocations(cles, TimeProvider.System));
        builder.Services.AddHostedService(sp => new ClientTunnel(options, certificat, ac, sp.GetRequiredService<ServiceOrdres>(),
            sp.GetRequiredService<JournalOrdres>(), TimeProvider.System, sp.GetRequiredService<ILogger<ClientTunnel>>(),
            sp.GetRequiredService<DossierMiseAJour>(), cles.SansCle));

        await builder.Build().RunAsync();
        return 0;
    }
}
