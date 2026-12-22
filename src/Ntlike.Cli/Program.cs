using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands;
using Ntlike.Cli.Commands.AnswerFiles;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Commands.Host;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Commands.Presets;
using Ntlike.Cli.Commands.Secret;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var errors = new ErrorConsole(ConsoleFactory.CreateError());
        var app = CreateApp(CliServices.Create(), errors);
        app.Configure(config => config.ConfigureConsole(ConsoleFactory.CreateOutput()));
        if (CheckArguments(args, errors) is { } refused)
        {
            return refused;
        }

        using var cancellation = new ConsoleCancellation(message =>
        {
            // Une saisie ou une progression peut occuper la ligne en cours.
            errors.Console.WriteRawLine();
            errors.Console.WriteWarning(message);
        });
        return await app.RunAsync(args, cancellation.Token).ConfigureAwait(false);
    }

    /// <summary>Contrôle préalable des arguments (<see cref="ArgumentGuard"/>) ; à appeler avant toute exécution.</summary>
    /// <returns>Code de sortie si la ligne de commande est refusée (erreur affichée) ; null sinon.</returns>
    internal static int? CheckArguments(IReadOnlyList<string> arguments, ErrorConsole errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return ArgumentGuard.FindProblem(arguments) is { } problem
            ? ExceptionHandler.Handle(new CliException(ExitCodes.InvalidArguments, problem, ParserMessages.HelpHint), errors.Console, debug: false)
            : null;
    }

    /// <param name="services">Services des commandes ; <see cref="CliServices.Create"/> par défaut.</param>
    /// <param name="errors">Console d'erreur ; celle du processus par défaut.</param>
    internal static CommandApp CreateApp(IServiceCollection? services = null, ErrorConsole? errors = null)
    {
        services ??= CliServices.Create();
        if (errors is not null)
        {
            services.AddSingleton(errors);
        }

        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config => Configure(config, errors));
        return app;
    }

    /// <summary>
    /// Déclare toutes les commandes (aussi utilisé par les tests via <c>CommandAppTester</c>).
    /// Les commandes écrivent via l'<c>IAnsiConsole</c> injecté (jamais <c>AnsiConsole</c> statique) pour être testables.
    /// </summary>
    internal static void Configure(IConfigurator config) => Configure(config, errors: null);

    /// <summary>Déclare toutes les commandes ; <paramref name="errors"/> reçoit les erreurs survenues avant la création des services (arguments invalides).</summary>
    internal static void Configure(IConfigurator config, ErrorConsole? errors)
    {
        config.SetApplicationName("ntlike");
        config.SetApplicationVersion(AppInfo.Version);
        config.SetApplicationCulture(FrenchCulture());
        config.CancellationExitCode(ExitCodes.Cancelled);

        // Une option mal orthographiée (« --what-iff ») doit être refusée, jamais ignorée.
        config.UseStrictParsing();
        config.SetExceptionHandler((exception, resolver) => ExceptionHandler.Handle(exception, resolver, errors));

        config.AddCommand<PlanCommand>("plan")
            .WithDescription("Construit le plan d'un preset et l'affiche, sans rien exécuter.")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--commands")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--json", "-o", "plan.json");

        config.AddCommand<BuildCommand>("build")
            .WithDescription("Construit l'image décrite par un preset (Windows, administrateur) ; --what-if simule.")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6", "--iso", @"D:\ISO\Win11-perso.iso")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--yes", "--log", @"D:\Journaux\build.log")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--what-if");

        config.AddCommand<ExportScriptCommand>("export-script")
            .WithDescription("Exporte le plan d'un preset en script Windows PowerShell 5.1 autonome (.ps1).")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1", "--portable", "--preset-dir", @"D:\Presets")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1", "--sensitive-dir", @"E:\Secrets");

        config.AddCommand<ValidateCommand>("validate")
            .WithDescription("Contrôle un preset et, avec --source, le plan qu'il produit.")
            .WithExample("validate", "poste.ntlike.json")
            .WithExample("validate", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--strict")
            .WithExample("validate", "poste.ntlike.json", "--json");

        config.AddBranch("preset", preset =>
        {
            preset.SetDescription("Crée, résume et met à niveau les presets (*.ntlike.json).");
            preset.AddCommand<PresetNewCommand>("new")
                .WithDescription("Crée un preset, vide ou à partir d'un modèle.")
                .WithExample("preset", "new", "-o", "poste.ntlike.json", "--name", "\"Poste de travail\"")
                .WithExample("preset", "new", "--template", "windows11-pro-allege", "-o", "poste.ntlike.json");
            preset.AddCommand<PresetTemplatesCommand>("templates")
                .WithDescription("Liste les modèles de presets fournis.")
                .WithExample("preset", "templates", "--json");
            preset.AddCommand<PresetShowCommand>("show")
                .WithDescription("Résume ce que change un preset, sans afficher ses secrets.")
                .WithExample("preset", "show", "poste.ntlike.json")
                .WithExample("preset", "show", "poste.ntlike.json", "--json");
            preset.AddCommand<PresetUpgradeCommand>("upgrade")
                .WithDescription("Convertit un preset à la version actuelle du format.")
                .WithExample("preset", "upgrade", "ancien.ntlike.json")
                .WithExample("preset", "upgrade", "ancien.ntlike.json", "-o", "nouveau.ntlike.json");
            preset.AddCommand<PresetSchemaCommand>("schema")
                .WithDescription("Produit le schéma JSON des presets, pour les éditeurs et les contrôles automatiques.")
                .WithExample("preset", "schema", "-o", "presets.schema.json");
        });

        config.AddBranch("catalog", catalog =>
        {
            catalog.SetDescription("Consulte les catalogues intégrés : réglages, services, composants de Windows et logiciels.");
            catalog.AddCommand<CatalogListCommand>("list")
                .WithDescription("Liste les entrées d'un catalogue.")
                .WithExample("catalog", "list", "tweaks", "--category", "confidentialité")
                .WithExample("catalog", "list", "services", "--search", "télémétrie")
                .WithExample("catalog", "list", "software", "--json");
            catalog.AddCommand<CatalogShowCommand>("show")
                .WithDescription("Affiche une entrée et ce qu'il faut écrire dans un preset pour l'utiliser.")
                .WithExample("catalog", "show", "tweaks", "privacy.disable-telemetry")
                .WithExample("catalog", "show", "services", "DiagTrack");
        });

        config.AddBranch("unattend", unattend =>
        {
            unattend.SetDescription("Génère les fichiers de réponses de Windows (autounattend.xml, unattend.xml).");
            unattend.AddCommand<UnattendGenerateCommand>("generate")
                .WithDescription("Génère le fichier de réponses d'un preset, sans construire d'image.")
                .WithExample("unattend", "generate", "poste.ntlike.json", "-o", "autounattend.xml")
                .WithExample("unattend", "generate", "poste.ntlike.json", "--scenario", "sysprep", "--build", "26100", "-o", "sysprep.xml")
                .WithExample("unattend", "generate", "poste.ntlike.json", "--no-secrets");
        });

        config.AddBranch("fog", fog =>
        {
            fog.SetDescription("FOG Project : artefacts de déploiement d'un preset, consultation et tâches du serveur.");
            fog.AddCommand<FogTestCommand>("test")
                .WithDescription("Teste la connexion au serveur FOG : réponse, version, chiffrement et validité du jeton.")
                .WithExample("fog", "test", "poste.ntlike.json")
                .WithExample("fog", "test", "--server", "https://fog.exemple.local/fog", "--token-env", "FOG_JETON");
            fog.AddCommand<FogPublishCommand>("publish")
                .WithDescription("Publie un preset sur le serveur FOG : image, snapins, groupes, WinPE, inscription, menu.")
                .WithExample("fog", "publish", "poste.ntlike.json", "--what-if")
                .WithExample("fog", "publish", "poste.ntlike.json", "--output", @"C:\NTLike\Output", "--yes");
            fog.AddCommand<FogCaptureCommand>("capture")
                .WithDescription("Capture par FOG l'image déjà construite (Hyper-V, administrateur).")
                .WithExample("fog", "capture", "poste.ntlike.json", "--yes");
            fog.AddCommand<FogDriversCommand>("drivers")
                .WithDescription("Envoie les pilotes par modèle au serveur FOG (SSH).")
                .WithExample("fog", "drivers", "poste.ntlike.json", "--what-if")
                .WithExample("fog", "drivers", "poste.ntlike.json", "--host-key", "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU", "--yes");
            fog.AddCommand<FogSshKeyCommand>("ssh-key")
                .WithDescription("Affiche l'empreinte de la clé SSH du serveur.")
                .WithExample("fog", "ssh-key", "poste.ntlike.json")
                .WithExample("fog", "ssh-key", "fog.exemple.local");
            fog.AddCommand<FogImagesCommand>("images")
                .WithDescription("Liste les images du serveur FOG.")
                .WithExample("fog", "images", "poste.ntlike.json")
                .WithExample("fog", "images", "--server", "https://fog.exemple.local/fog", "--token-env", "FOG_JETON", "--json");
            fog.AddCommand<FogHostsCommand>("hosts")
                .WithDescription("Liste les hôtes du serveur FOG, ou trouve celui qui porte une adresse MAC.")
                .WithExample("fog", "hosts", "poste.ntlike.json", "--search", "PC-")
                .WithExample("fog", "hosts", "poste.ntlike.json", "--mac", "AA-BB-CC-DD-EE-FF", "--json");
            fog.AddBranch("task", task =>
            {
                task.SetDescription("Crée, suit et annule les tâches de capture et de déploiement du serveur FOG.");
                task.AddCommand<FogTaskListCommand>("list")
                    .WithDescription("Liste les tâches actives.")
                    .WithExample("fog", "task", "list", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskShowCommand>("show")
                    .WithDescription("Affiche l'état et l'avancement d'une tâche.")
                    .WithExample("fog", "task", "show", "45", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskCaptureCommand>("capture")
                    .WithDescription("Crée une tâche de capture : l'image de l'hôte est remplacée par le contenu de son disque.")
                    .WithExample("fog", "task", "capture", "PC-REFERENCE", "--preset", "poste.ntlike.json", "--wait");
                task.AddCommand<FogTaskDeployCommand>("deploy")
                    .WithDescription("Crée une tâche de déploiement : le disque de l'hôte est effacé et remplacé par son image.")
                    .WithExample("fog", "task", "deploy", "PC-001", "--preset", "poste.ntlike.json")
                    .WithExample("fog", "task", "deploy", "AA-BB-CC-DD-EE-FF", "--preset", "poste.ntlike.json", "--no-snapins", "--yes");
                task.AddCommand<FogTaskWaitCommand>("wait")
                    .WithDescription("Attend la fin d'une tâche ; le code de sortie est 8 si elle échoue ou si elle est annulée.")
                    .WithExample("fog", "task", "wait", "45", "--preset", "poste.ntlike.json", "--timeout", "120");
                task.AddCommand<FogTaskCancelCommand>("cancel")
                    .WithDescription("Annule une tâche, ou la tâche active d'un hôte.")
                    .WithExample("fog", "task", "cancel", "45", "--preset", "poste.ntlike.json")
                    .WithExample("fog", "task", "cancel", "--host", "PC-001", "--preset", "poste.ntlike.json");
            });
            fog.AddCommand<FogArtifactsCommand>("artifacts")
                .WithDescription("Génère le kit de capture, l'entrée de menu iPXE et les snapins FOG d'un preset, sans construire d'image.")
                .WithExample("fog", "artifacts", "poste.ntlike.json", "-o", "fog")
                .WithExample("fog", "artifacts", "poste.ntlike.json", "-o", "fog", "--only", "capture-kit");
        });

        config.AddBranch("wds", wds =>
        {
            wds.SetDescription("Windows Deployment Services : scripts d'un preset et état du serveur.");
            wds.AddCommand<WdsStatusCommand>("status")
                .WithDescription("Affiche l'état d'un serveur WDS, sans rien modifier : service, mode mains libres, images (Windows).")
                .WithExample("wds", "status")
                .WithExample("wds", "status", "--server", "wds01.exemple.local", "--json");
            wds.AddCommand<WdsScriptsCommand>("scripts")
                .WithDescription("Génère les scripts et fichiers de réponses WDS d'un preset, sans construire d'image.")
                .WithExample("wds", "scripts", "poste.ntlike.json", "-o", "wds")
                .WithExample("wds", "scripts", "poste.ntlike.json", "-o", "wds", "--target-dir", @"D:\NTLike\WDS");
        });

        config.AddBranch("network-kit", kit =>
        {
            kit.SetDescription("Kit de déploiement réseau : WinPE qui applique l'image depuis un partage.");
            kit.AddCommand<NetworkKitCommand>("generate")
                .WithDescription("Génère le partage et les scripts du kit de déploiement réseau d'un preset, sans construire d'image.")
                .WithExample("network-kit", "generate", "poste.ntlike.json", "-o", "kit");
        });

        config.AddBranch("download", download =>
        {
            download.SetDescription("Télécharge des images Windows 10, 11 et Server.");
            download.AddCommand<DownloadListCommand>("list")
                .WithDescription("Liste les images proposées.")
                .WithExample("download", "list", "windows11", "--language", "fr-FR")
                .WithExample("download", "list", "server", "--json");
            download.AddCommand<DownloadGetCommand>("get")
                .WithDescription("Télécharge, vérifie et prépare une image.")
                .WithExample("download", "get", "windows11-25h2-enterprise", "--language", "fr-FR", "-o", @"D:\ISO");
            download.AddCommand<DownloadUrlCommand>("url")
                .WithDescription("Télécharge une image à partir de son adresse.")
                .WithExample("download", "url", "https://serveur.exemple.local/Win11.iso", "-o", @"D:\ISO\Win11.iso");
            download.AddCommand<DownloadPageCommand>("page")
                .WithDescription("Affiche l'adresse de la page officielle.")
                .WithExample("download", "page", "windows11");
        });

        config.AddCommand<InfoCommand>("info")
            .WithDescription("Affiche les éditions d'une source : ISO, dossier de support, WIM, ESD ou SWM (Windows, administrateur).")
            .WithExample("info", @"D:\ISO\Win11.iso")
            .WithExample("info", @"E:\", "--index", "6", "--json");

        config.AddBranch("image", image =>
        {
            image.SetDescription("Lit, monte et démonte les images d'un fichier WIM (Windows, administrateur).");
            image.AddCommand<ImageListCommand>("list")
                .WithDescription("Affiche les images d'un fichier WIM, ESD, SWM, VHD ou VHDX.")
                .WithExample("image", "list", @"D:\Support\sources\boot.wim", "--details");
            image.AddCommand<ImageMountCommand>("mount")
                .WithDescription("Monte une image dans un dossier vide.")
                .WithExample("image", "mount", @"D:\Images\install.wim", "--index", "6", "--dir", @"C:\Montage")
                .WithExample("image", "mount", @"D:\Images\install.wim", "--index", "6", "--dir", @"C:\Montage", "--read-only");
            image.AddCommand<ImageUnmountCommand>("unmount")
                .WithDescription("Démonte une image, en enregistrant (--commit) ou en abandonnant (--discard) les modifications.")
                .WithExample("image", "unmount", "--dir", @"C:\Montage", "--commit");
            image.AddCommand<ImageMountedCommand>("mounted")
                .WithDescription("Affiche les images montées et leur état.")
                .WithExample("image", "mounted", "--json");
            image.AddCommand<ImageRemountCommand>("remount")
                .WithDescription("Remonte une image signalée « à remonter » (ordinateur redémarré pendant un montage).")
                .WithExample("image", "remount", "--dir", @"C:\Montage");
            image.AddCommand<ImageCleanupCommand>("cleanup")
                .WithDescription("Supprime les points de montage orphelins ou endommagés.")
                .WithExample("image", "cleanup");
        });

        config.AddBranch("iso", iso =>
        {
            iso.SetDescription("Crée des ISO d'installation de Windows.");
            iso.AddCommand<IsoCreateCommand>("create")
                .WithDescription("Crée un ISO amorçable à partir d'un dossier de support Windows (Windows, administrateur).")
                .WithExample("iso", "create", @"D:\Support", "-o", @"D:\ISO\Win11-perso.iso", "--label", "WIN11_PERSO")
                .WithExample("iso", "create", @"D:\Support", "-o", @"D:\ISO\Win11-perso.iso", "--boot", "uefi", "--certificate", "uefica2023");
        });

        config.AddBranch("secret", secret =>
        {
            secret.SetDescription("Chiffre les secrets des presets et vérifie leur disponibilité, sans jamais les afficher.");
            secret.AddCommand<SecretProtectCommand>("protect")
                .WithDescription("Chiffre un secret (DPAPI, Windows) et affiche l'objet JSON à coller dans un preset.")
                .WithExample("secret", "protect")
                .WithExample("secret", "protect", "--stdin");
            secret.AddCommand<SecretCheckCommand>("check")
                .WithDescription("Liste les secrets d'un preset, leur mode de stockage et leur disponibilité.")
                .WithExample("secret", "check", "poste.ntlike.json", "--decrypt")
                .WithExample("secret", "check", "poste.ntlike.json", "--strict", "--json");
        });

        config.AddCommand<ToolsCommand>("tools")
            .WithDescription("Affiche les outils détectés (DISM, ADK, oscdimg, PowerShell), les droits et le système.")
            .WithExample("tools", "--json");

        config.AddCommand<VersionCommand>("version")
            .WithDescription("Affiche la version de NTLike et l'environnement d'exécution.")
            .WithExample("version");
    }

    /// <summary>Culture de l'aide (titres « UTILISATION », « OPTIONS »…) ; culture neutre si l'hôte n'a pas de données de localisation.</summary>
    private static CultureInfo FrenchCulture()
    {
        try
        {
            return CultureInfo.GetCultureInfo("fr-FR");
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
