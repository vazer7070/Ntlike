using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands;
using Ntlike.Cli.Commands.AnswerFiles;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Cli.Commands.Compose;
using Ntlike.Cli.Commands.Conversion;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Commands.Drivers;
using Ntlike.Cli.Commands.Host;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Commands.Languages;
using Ntlike.Cli.Commands.Linux;
using Ntlike.Cli.Commands.Mcp;
using Ntlike.Cli.Commands.Online;
using Ntlike.Cli.Commands.Presets;
using Ntlike.Cli.Commands.Queue;
using Ntlike.Cli.Commands.Report;
using Ntlike.Cli.Commands.Secret;
using Ntlike.Cli.Commands.SecureBoot;
using Ntlike.Cli.Commands.Trials;
using Ntlike.Cli.Commands.Usb;
using Ntlike.Core.Utilities;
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
        return await app.RunAsync(Expand(args), cancellation.Token).ConfigureAwait(false);
    }

    /// <summary><c>ntlike compose NOM</c> est <c>ntlike compose build NOM</c> ; une composition nommée comme une commande (« list ») demande la forme longue.</summary>
    internal static string[] Expand(string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments is ["compose", var first, ..] && first is not ("build" or "set" or "list" or "show" or "check" or "delete" or "-h" or "--help" or "-?")
            ? ["compose", "build", .. arguments[1..]]
            : arguments;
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
        config.SetApplicationVersion(NtlikeVersion.Current);
        config.SetApplicationCulture(FrenchCulture());
        config.CancellationExitCode(ExitCodes.Cancelled);

        // Une option mal orthographiée (« --what-iff ») doit être refusée, jamais ignorée.
        config.UseStrictParsing();
        config.SetExceptionHandler((exception, resolver) => ExceptionHandler.Handle(exception, resolver, errors));

        config.AddCommand<PlanCommand>("plan")
            .WithDescription("Affiche le plan d'un preset, sans rien exécuter.")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--commands")
            .WithExample("plan", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--json", "-o", "plan.json");

        config.AddCommand<BuildCommand>("build")
            .WithDescription("Construit l'image décrite par un preset ; --what-if simule.")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6", "--iso", @"D:\ISO\Win11-perso.iso")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--yes", "--log", @"D:\Journaux\build.log")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--what-if")
            .WithExample("build", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--resume");

        config.AddCommand<ExportScriptCommand>("export-script")
            .WithDescription("Exporte le plan d'un preset en script autonome, PowerShell ou bash.")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1", "--portable", "--preset-dir", @"D:\Presets")
            .WithExample("export-script", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "-o", "construction.ps1", "--sensitive-dir", @"E:\Secrets")
            .WithExample("export-script", "serveur.ntlike.json", "--source", @"D:\ISO\ubuntu.iso", "-o", "construction.sh");

        config.AddCommand<ValidateCommand>("validate")
            .WithDescription("Contrôle un preset et, avec --source, le plan qu'il produit.")
            .WithExample("validate", "poste.ntlike.json")
            .WithExample("validate", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--strict")
            .WithExample("validate", "poste.ntlike.json", "--json");

        config.AddBranch("preset", preset =>
        {
            preset.SetDescription("Crée, importe, compare et réunit les presets (*.ntlike.json).");
            preset.AddCommand<PresetNewCommand>("new")
                .WithDescription("Crée un preset, vide ou à partir d'un modèle.")
                .WithExample("preset", "new", "-o", "poste.ntlike.json", "--name", "\"Poste de travail\"")
                .WithExample("preset", "new", "--template", "windows11-pro-allege", "-o", "poste.ntlike.json")
                .WithExample("preset", "new", "--source", @"D:\ISO\ubuntu.iso", "-o", "serveur.ntlike.json");
            preset.AddCommand<PresetTemplatesCommand>("templates")
                .WithDescription("Liste les modèles de presets fournis.")
                .WithExample("preset", "templates", "--source", @"D:\ISO\ubuntu.iso")
                .WithExample("preset", "templates", "--json");
            preset.AddCommand<PresetShowCommand>("show")
                .WithDescription("Résume ce que change un preset, sans afficher ses secrets.")
                .WithExample("preset", "show", "poste.ntlike.json")
                .WithExample("preset", "show", "poste.ntlike.json", "--json");
            preset.AddCommand<PresetImportCommand>("import")
                .WithDescription("Reprend un fichier de réponses, un autre preset, des règles MDT, une liste de logiciels ou cet ordinateur.")
                .WithExample("preset", "import", "autounattend.xml", "-o", "poste.ntlike.json")
                .WithExample("preset", "import", "CustomSettings.ini", "--into", "poste.ntlike.json")
                .WithExample("preset", "import", "--this-computer", "--parts", "unattend,additions", "-o", "poste.ntlike.json");
            preset.AddCommand<PresetMergeCommand>("merge")
                .WithDescription("Réunit deux presets et montre les conflits.")
                .WithExample("preset", "merge", "base.ntlike.json", "atelier.ntlike.json", "-o", "poste.ntlike.json");
            preset.AddCommand<PresetDiffCommand>("diff")
                .WithDescription("Compare deux presets, partie par partie.")
                .WithExample("preset", "diff", "base.ntlike.json", "poste.ntlike.json", "--parts", "unattend");
            preset.AddCommand<PresetHistoryCommand>("history")
                .WithDescription("Versions précédentes d'un preset : liste, différences, reprise.")
                .WithExample("preset", "history", "poste.ntlike.json")
                .WithExample("preset", "history", "poste.ntlike.json", "--restore", "2");
            preset.AddCommand<PresetExportCommand>("export")
                .WithDescription("Copie un preset sans ses données privées.")
                .WithExample("preset", "export", "poste.ntlike.json", "--anonymous", "-o", "partage.ntlike.json");
            preset.AddCommand<PresetUpgradeCommand>("upgrade")
                .WithDescription("Convertit un preset à la version actuelle du format.")
                .WithExample("preset", "upgrade", "ancien.ntlike.json")
                .WithExample("preset", "upgrade", "ancien.ntlike.json", "-o", "nouveau.ntlike.json");
            preset.AddCommand<PresetSchemaCommand>("schema")
                .WithDescription("Écrit le schéma JSON des presets.")
                .WithExample("preset", "schema", "-o", "presets.schema.json");
        });

        config.AddBranch("updates", updates =>
        {
            updates.SetDescription("Cherche et télécharge les mises à jour du catalogue Microsoft Update.");
            updates.AddCommand<UpdateListCommand>("list")
                .WithDescription("Mises à jour à ajouter aux éditions d'une source Windows.")
                .WithExample("updates", "list", @"D:\ISO\Win11.iso", "--index", "6");
            updates.AddCommand<UpdateSearchCommand>("search")
                .WithDescription("Cherche un texte, un numéro KB ou un identifiant matériel.")
                .WithExample("updates", "search", "KB5072033")
                .WithExample("updates", "search", @"PCI\VEN_8086&DEV_15BB", "--json");
            updates.AddCommand<UpdateGetCommand>("get")
                .WithDescription("Télécharge les mises à jour d'une source, d'un numéro KB ou d'un identifiant du catalogue.")
                .WithExample("updates", "get", @"D:\ISO\Win11.iso", "--output", @"D:\MAJ")
                .WithExample("updates", "get", "KB5072033", "--architecture", "amd64", "--output", @"D:\MAJ");
            updates.AddCommand<UpdateCacheCommand>("cache")
                .WithDescription("Montre ou supprime les mises à jour gardées entre deux constructions.")
                .WithExample("updates", "cache", "--clear", "--older-than", "60");
        });

        config.AddBranch("languages", languages =>
        {
            languages.SetDescription("Langues et fonctionnalités à la demande : contenu d'une image, sources et supports de Microsoft.");
            languages.AddCommand<LanguageListCommand>("list")
                .WithDescription("Liste les langues d'une version de Windows.")
                .WithExample("languages", "list", "--build", "26100")
                .WithExample("languages", "list", "--windows-server", "--json");
            languages.AddCommand<LanguageFeaturesCommand>("features")
                .WithDescription("Liste les fonctionnalités à la demande, leur taille et ce dont elles dépendent.")
                .WithExample("languages", "features", "--build", "26100");
            languages.AddCommand<LanguageImageCommand>("image")
                .WithDescription("Liste les langues d'un Windows monté.")
                .WithExample("languages", "image", @"D:\Mount");
            languages.AddCommand<LanguageSourcesCommand>("sources")
                .WithDescription("Dit ce que contiennent des dossiers et des ISO de langues, et les retient.")
                .WithExample("languages", "sources", @"D:\ISO\LanguagesAndOptionalFeatures.iso")
                .WithExample("languages", "sources", "--json");
            languages.AddCommand<LanguageMediaCommand>("media")
                .WithDescription("Liste les supports de langues que Microsoft publie.")
                .WithExample("languages", "media", "--build", "26100");
            languages.AddCommand<LanguageGetCommand>("get")
                .WithDescription("Télécharge un support de Microsoft et contrôle ses signatures.")
                .WithExample("languages", "get", "windows-11-24h2", "--output", @"D:\ISO");
        });

        config.AddBranch("drivers", drivers =>
        {
            drivers.SetDescription("Pilotes : matériel relevé, couverture, export et packs des constructeurs.");
            drivers.AddExample("drivers", "packs", "search", "\"Latitude 5450\"");
            drivers.AddBranch("hardware", hardware =>
            {
                hardware.SetDescription("Listes de matériel des ordinateurs à équiper.");
                hardware.AddCommand<HardwareExportCommand>("export")
                    .WithDescription("Relève le matériel de cet ordinateur (Windows).")
                    .WithExample("drivers", "hardware", "export")
                    .WithExample("drivers", "hardware", "export", "--output", @"\\serveur\Materiel\accueil.materiel.json");
                hardware.AddCommand<HardwareScriptCommand>("script")
                    .WithDescription("Écrit le script PowerShell qui relève le matériel d'un autre ordinateur.")
                    .WithExample("drivers", "hardware", "script", "--output", @"D:\Export-NtlikeHardware.ps1");
                hardware.AddCommand<HardwareImportCommand>("import")
                    .WithDescription("Convertit des relevés pnputil, PowerShell, msinfo32 ou NTLite en une liste NTLike.")
                    .WithExample("drivers", "hardware", "import", @"D:\Releves", "--output", @"D:\parc.materiel.json");
                hardware.AddCommand<HardwareShowCommand>("show")
                    .WithDescription("Montre les ordinateurs d'une liste, leurs disques et leurs périphériques.")
                    .WithExample("drivers", "hardware", "show", @"D:\parc.materiel.json", "--missing")
                    .WithExample("drivers", "hardware", "show", @"D:\parc.materiel.json", "--preset", "poste.ntlike.json");
            });
            drivers.AddCommand<DriverCoverageCommand>("coverage")
                .WithDescription("Dit, par modèle, quels périphériques resteront sans pilote.")
                .WithExample("drivers", "coverage", "poste.ntlike.json", "--mounted", @"D:\Mount")
                .WithExample("drivers", "coverage", "--hardware", @"D:\parc.materiel.json", "--drivers", @"D:\Pilotes", "--build", "26100");
            drivers.AddCommand<DriverExportCommand>("export")
                .WithDescription("Copie les pilotes tiers de cet ordinateur ou d'une image, rangés par classe (administrateur).")
                .WithExample("drivers", "export", "--output", @"D:\Pilotes\Poste", "--used")
                .WithExample("drivers", "export", @"D:\Images\reference.vhdx", "--output", @"D:\Pilotes\Reference");
            drivers.AddCommand<DriverSignatureCommand>("signature")
                .WithDescription("Contrôle la signature des pilotes d'un dossier.")
                .WithExample("drivers", "signature", @"D:\Pilotes");
            drivers.AddBranch("packs", packs =>
            {
                packs.SetDescription("Packs de pilotes de Dell, HP et Lenovo : recherche, téléchargement et ménage du disque.");
                packs.AddCommand<DriverPackSearchCommand>("search")
                    .WithDescription("Cherche un modèle dans les catalogues des constructeurs.")
                    .WithExample("drivers", "packs", "search", "\"Latitude 5450\"")
                    .WithExample("drivers", "packs", "search", "21ML", "--os", "\"11 24H2\"", "--json")
                    .WithExample("drivers", "packs", "search", "--this-computer");
                packs.AddCommand<DriverPackGetCommand>("get")
                    .WithDescription("Télécharge, vérifie et extrait le pack d'un modèle.")
                    .WithExample("drivers", "packs", "get", "\"Latitude 5450\"", "--os", "\"11 24H2\"", "--output", @"D:\Pilotes")
                    .WithExample("drivers", "packs", "get", "--manufacturer", "Dell", "--os", "\"PE 11\"", "--output", @"D:\Pilotes");
                packs.AddCommand<DriverPackListCommand>("list")
                    .WithDescription("Liste les packs gardés sur le disque, leur taille et leur dernier emploi.")
                    .WithExample("drivers", "packs", "list");
                packs.AddCommand<DriverPackDeleteCommand>("delete")
                    .WithDescription("Supprime du disque le pack d'un modèle.")
                    .WithExample("drivers", "packs", "delete", "\"Latitude 5450\"", "--yes");
                packs.AddCommand<DriverPackPruneCommand>("prune")
                    .WithDescription("Supprime du disque les anciennes révisions ou les packs inutilisés.")
                    .WithExample("drivers", "packs", "prune", "--old-revisions")
                    .WithExample("drivers", "packs", "prune", "--not-in", @"D:\Presets", "--unused-for", "180", "--yes");
            });
        });

        config.AddBranch("software", software =>
        {
            software.SetDescription("Logiciels qu'un preset intègre à l'image.");
            software.AddCommand<SoftwareDownloadCommand>("download")
                .WithDescription("Récupère les logiciels que le preset intègre à l'image.")
                .WithExample("software", "download", "poste.ntlike.json", "--yes")
                .WithExample("software", "download", "poste.ntlike.json", "--item", "2", "--dir", @"D:\Logiciels\7-Zip");
        });

        config.AddBranch("catalog", catalog =>
        {
            catalog.SetDescription("Réglages, services, composants et logiciels connus de NTLike.");
            catalog.AddCommand<CatalogListCommand>("list")
                .WithDescription("Liste les entrées d'un catalogue.")
                .WithExample("catalog", "list", "tweaks", "--category", "confidentialité")
                .WithExample("catalog", "list", "services", "--search", "télémétrie")
                .WithExample("catalog", "list", "protections")
                .WithExample("catalog", "list", "software", "--json")
                .WithExample("catalog", "list", "linux-remove", "--distribution", "\"ubuntu 24.04\"");
            catalog.AddCommand<CatalogShowCommand>("show")
                .WithDescription("Affiche une entrée et ce qu'il faut écrire dans un preset pour l'utiliser.")
                .WithExample("catalog", "show", "tweaks", "privacy.disable-telemetry")
                .WithExample("catalog", "show", "services", "DiagTrack")
                .WithExample("catalog", "show", "linux-software", "microsoft-edge", "--distribution", "debian");
        });

        config.AddBranch("unattend", unattend =>
        {
            unattend.SetDescription("Génère les fichiers de réponses de Windows (autounattend.xml, unattend.xml).");
            unattend.AddCommand<UnattendGenerateCommand>("generate")
                .WithDescription("Génère le fichier de réponses d'un preset Windows.")
                .WithExample("unattend", "generate", "poste.ntlike.json", "-o", "autounattend.xml")
                .WithExample("unattend", "generate", "poste.ntlike.json", "--scenario", "sysprep", "--build", "26100", "-o", "sysprep.xml")
                .WithExample("unattend", "generate", "poste.ntlike.json", "--no-secrets");
        });

        config.AddBranch("answer", answer =>
        {
            answer.SetDescription("Réponses d'installation de Linux : autoinstall, preseed, kickstart, AutoYaST, Agama et archinstall.");
            answer.AddCommand<AnswerGenerateCommand>("generate")
                .WithDescription("Écrit le fichier de réponses d'un preset Linux.")
                .WithExample("answer", "generate", "poste.ntlike.json", @"D:\ISO\ubuntu.iso", "-o", "autoinstall.yaml")
                .WithExample("answer", "generate", "poste.ntlike.json", "--format", "preseed", "--no-secrets");
            answer.AddCommand<AnswerValidateCommand>("validate")
                .WithDescription("Contrôle un fichier de réponses.")
                .WithExample("answer", "validate", "autoinstall.yaml", @"D:\ISO\ubuntu.iso");
        });

        config.AddBranch("fog", fog =>
        {
            fog.SetDescription("FOG Project : publication d'un preset, hôtes, tâches, menu et réglages du serveur.");
            fog.AddCommand<FogTestCommand>("test")
                .WithDescription("Teste la connexion au serveur FOG et le jeton.")
                .WithExample("fog", "test", "poste.ntlike.json")
                .WithExample("fog", "test", "--server", "https://fog.exemple.local/fog", "--token-env", "FOG_JETON");
            fog.AddCommand<FogStatusCommand>("status")
                .WithDescription("Affiche la version, les services et le stockage du serveur FOG.")
                .WithExample("fog", "status", "poste.ntlike.json");
            fog.AddCommand<FogPublishCommand>("publish")
                .WithDescription("Publie un preset sur le serveur FOG : image, snapins, groupes, WinPE, inscription, menu.")
                .WithExample("fog", "publish", "poste.ntlike.json", "--what-if")
                .WithExample("fog", "publish", "poste.ntlike.json", "--output", @"C:\NTLike\Output", "--yes");
            fog.AddCommand<FogCaptureCommand>("capture")
                .WithDescription("Capture par FOG l'image déjà construite (Hyper-V, administrateur), ou envoie l'image faite sans machine (SSH).")
                .WithExample("fog", "capture", "poste.ntlike.json", "--yes");
            fog.AddCommand<FogHostNameCommand>("hostname")
                .WithDescription("Installe sur le serveur FOG le script qui donne au poste déployé son nom d'hôte (SSH).")
                .WithExample("fog", "hostname", "postes-linux.ntlike.json", "--yes");
            fog.AddCommand<FogDriversCommand>("drivers")
                .WithDescription("Envoie les pilotes par modèle au serveur FOG (SSH).")
                .WithExample("fog", "drivers", "poste.ntlike.json", "--what-if")
                .WithExample("fog", "drivers", "poste.ntlike.json", "--host-key", "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU", "--yes");
            fog.AddCommand<FogModelsCommand>("models")
                .WithDescription("Compare les modèles des postes de FOG aux pilotes par modèle du preset.")
                .WithExample("fog", "models", "poste.ntlike.json")
                .WithExample("fog", "models", "poste.ntlike.json", "--hardware", @"D:\Materiel", "--json");
            fog.AddCommand<FogSshKeyCommand>("ssh-key")
                .WithDescription("Affiche l'empreinte de la clé SSH du serveur.")
                .WithExample("fog", "ssh-key", "poste.ntlike.json")
                .WithExample("fog", "ssh-key", "fog.exemple.local");
            fog.AddCommand<FogImagesCommand>("images")
                .WithDescription("Liste les images du serveur FOG.")
                .WithExample("fog", "images", "poste.ntlike.json")
                .WithExample("fog", "images", "--server", "https://fog.exemple.local/fog", "--token-env", "FOG_JETON", "--json");
            fog.AddCommand<FogGroupsCommand>("groups")
                .WithDescription("Liste les groupes.")
                .WithExample("fog", "groups", "poste.ntlike.json");
            fog.AddCommand<FogSnapinsCommand>("snapins")
                .WithDescription("Liste les snapins.")
                .WithExample("fog", "snapins", "poste.ntlike.json");
            fog.AddBranch("hosts", hosts =>
            {
                hosts.SetDescription("Hôtes du serveur FOG.");
                hosts.SetDefaultCommand<FogHostsCommand>();
                hosts.AddCommand<FogHostsCommand>("list")
                    .WithDescription("Liste les hôtes, ou trouve celui qui porte une adresse MAC.")
                    .WithExample("fog", "hosts", "list", "poste.ntlike.json", "--search", "PC-")
                    .WithExample("fog", "hosts", "list", "poste.ntlike.json", "--mac", "AA-BB-CC-DD-EE-FF", "--json");
                hosts.AddCommand<FogHostImportCommand>("import")
                    .WithDescription("Enregistre les hôtes d'un fichier CSV.")
                    .WithExample("fog", "hosts", "import", "postes.csv", "--preset", "poste.ntlike.json", "--what-if")
                    .WithExample("fog", "hosts", "import", "postes.csv", "--preset", "poste.ntlike.json", "--group", "\"Salle 12\"", "--update", "--yes");
                hosts.AddCommand<FogHostSyncCommand>("sync")
                    .WithDescription("Corrige les hôtes des groupes d'un preset : image, domaine, nom, docks.")
                    .WithExample("fog", "hosts", "sync", "poste.ntlike.json", "--what-if")
                    .WithExample("fog", "hosts", "sync", "poste.ntlike.json", "--rename", "--yes");
                hosts.AddCommand<FogHostCreateCommand>("create")
                    .WithDescription("Enregistre un hôte.")
                    .WithExample("fog", "hosts", "create", "PC-001", "--mac", "AA-BB-CC-DD-EE-FF", "--image", "Win11", "--preset", "poste.ntlike.json");
                hosts.AddCommand<FogHostEditCommand>("edit")
                    .WithDescription("Modifie un hôte : seules les options données changent.")
                    .WithExample("fog", "hosts", "edit", "PC-001", "--image", "Win11", "--group", "\"Salle 12\"", "--preset", "poste.ntlike.json");
                hosts.AddCommand<FogHostDeleteCommand>("delete")
                    .WithDescription("Supprime des hôtes.")
                    .WithExample("fog", "hosts", "delete", "PC-001", "--preset", "poste.ntlike.json", "--yes");
            });
            fog.AddBranch("report", report =>
            {
                report.SetDescription("Rapports des ordinateurs déployés.");
                report.AddCommand<FogReportListCommand>("list")
                    .WithDescription("Liste les ordinateurs déployés et leur verdict ; code de sortie 10 si l'un n'est pas conforme.")
                    .WithExample("fog", "report", "list", "--preset", "poste.ntlike.json", "--problems")
                    .WithExample("fog", "report", "list", "--folder", @"\\serveur\rapports", "--json");
                report.AddCommand<FogReportShowCommand>("show")
                    .WithDescription("Affiche le rapport d'un ordinateur.")
                    .WithExample("fog", "report", "show", "PC-001", "--preset", "poste.ntlike.json");
                report.AddCommand<FogReportExportCommand>("export")
                    .WithDescription("Écrit les rapports dans un fichier CSV, HTML ou JSON.")
                    .WithExample("fog", "report", "export", "ordinateurs.csv", "--preset", "poste.ntlike.json")
                    .WithExample("fog", "report", "export", "PC-001.html", "--computer", "PC-001", "--folder", @"\\serveur\rapports");
                report.AddCommand<FogReportRequestCommand>("request")
                    .WithDescription("Demande un nouveau rapport par le client FOG.")
                    .WithExample("fog", "report", "request", "PC-001", "--preset", "poste.ntlike.json");
            });
            fog.AddBranch("task", task =>
            {
                task.SetDescription("Tâches du serveur FOG.");
                task.AddCommand<FogTaskListCommand>("list")
                    .WithDescription("Liste les tâches actives.")
                    .WithExample("fog", "task", "list", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskShowCommand>("show")
                    .WithDescription("Affiche l'état et l'avancement d'une tâche.")
                    .WithExample("fog", "task", "show", "45", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskCaptureCommand>("capture")
                    .WithDescription("Capture le disque d'un hôte dans son image.")
                    .WithExample("fog", "task", "capture", "PC-REFERENCE", "--preset", "poste.ntlike.json", "--wait");
                task.AddCommand<FogTaskDeployCommand>("deploy")
                    .WithDescription("Déploie une image sur un hôte ou un groupe, dont les disques sont effacés.")
                    .WithExample("fog", "task", "deploy", "PC-001", "--preset", "poste.ntlike.json")
                    .WithExample("fog", "task", "deploy", "--group", "\"Salle 12\"", "--at", "\"2026-12-24 22:00\"", "--preset", "poste.ntlike.json", "--yes");
                task.AddCommand<FogTaskStartCommand>("start")
                    .WithDescription("Lance n'importe quelle tâche de FOG sur un hôte ou un groupe.")
                    .WithExample("fog", "task", "start", "inventory", "PC-001", "--preset", "poste.ntlike.json")
                    .WithExample("fog", "task", "start", "multicast", "--group", "\"Salle 12\"", "--preset", "poste.ntlike.json", "--yes")
                    .WithExample("fog", "task", "start", "snapin", "PC-001", "--snapin", "7-Zip", "--cron", "\"0 22 * * 1-5\"", "--preset", "poste.ntlike.json", "--yes");
                task.AddCommand<FogTaskWaitCommand>("wait")
                    .WithDescription("Attend la fin d'une tâche ; code de sortie 8 en cas d'échec ou d'annulation.")
                    .WithExample("fog", "task", "wait", "45", "--preset", "poste.ntlike.json", "--timeout", "120");
                task.AddCommand<FogTaskCancelCommand>("cancel")
                    .WithDescription("Annule une tâche, celles d'un hôte ou d'un groupe, ou une tâche planifiée.")
                    .WithExample("fog", "task", "cancel", "45", "--preset", "poste.ntlike.json", "--yes")
                    .WithExample("fog", "task", "cancel", "--host", "PC-001", "--preset", "poste.ntlike.json")
                    .WithExample("fog", "task", "cancel", "--scheduled", "7", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskScheduledCommand>("scheduled")
                    .WithDescription("Liste les tâches planifiées.")
                    .WithExample("fog", "task", "scheduled", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskMulticastCommand>("multicast")
                    .WithDescription("Liste les sessions multicast en cours.")
                    .WithExample("fog", "task", "multicast", "--preset", "poste.ntlike.json");
                task.AddCommand<FogTaskHistoryCommand>("history")
                    .WithDescription("Affiche les derniers changements d'état des tâches.")
                    .WithExample("fog", "task", "history", "--preset", "poste.ntlike.json", "--count", "100");
            });
            fog.AddBranch("menu", menu =>
            {
                menu.SetDescription("Menu PXE du serveur FOG.");
                menu.AddCommand<FogMenuListCommand>("list")
                    .WithDescription("Liste les entrées du menu PXE.")
                    .WithExample("fog", "menu", "list", "poste.ntlike.json");
                menu.AddCommand<FogMenuSetCommand>("set")
                    .WithDescription("Crée ou modifie une entrée du menu PXE.")
                    .WithExample("fog", "menu", "set", "winpe", "--label", "\"WinPE de secours\"", "--script", "winpe.ipxe", "--visible", "tous", "--preset", "poste.ntlike.json");
                menu.AddCommand<FogMenuDeleteCommand>("delete")
                    .WithDescription("Supprime une entrée du menu PXE.")
                    .WithExample("fog", "menu", "delete", "winpe", "--preset", "poste.ntlike.json", "--yes");
            });
            fog.AddBranch("registration", registration =>
            {
                registration.SetDescription("Inscription des postes inconnus.");
                registration.AddCommand<FogRegistrationListCommand>("list")
                    .WithDescription("Liste les profils d'inscription.")
                    .WithExample("fog", "registration", "list", "poste.ntlike.json");
                registration.AddCommand<FogRegistrationSetCommand>("set")
                    .WithDescription("Crée ou modifie un profil d'inscription.")
                    .WithExample("fog", "registration", "set", "salle12", "--mask", "S12-***", "--image", "Win11", "--deploy", "oui", "--preset", "poste.ntlike.json");
                registration.AddCommand<FogRegistrationDeleteCommand>("delete")
                    .WithDescription("Supprime un profil d'inscription.")
                    .WithExample("fog", "registration", "delete", "salle12", "--preset", "poste.ntlike.json", "--yes");
            });
            fog.AddCommand<FogPluginCommand>("plugin")
                .WithDescription("Montre l'extension d'inscription du serveur FOG, ou retire la règle d'un preset (SSH).")
                .WithExample("fog", "plugin", "poste.ntlike.json")
                .WithExample("fog", "plugin", "poste.ntlike.json", "--remove", "--yes");
            fog.AddCommand<FogApiCommand>("api")
                .WithDescription("Envoie une requête à l'API de FOG et affiche la réponse JSON.")
                .WithExample("fog", "api", "get", "host", "--filter", "name=PC-001", "--preset", "poste.ntlike.json")
                .WithExample("fog", "api", "put", "setting", "12", "--data", "@reglage.json", "--preset", "poste.ntlike.json");
            fog.AddCommand<FogArtifactsCommand>("artifacts")
                .WithDescription("Génère le kit de capture, l'entrée de menu iPXE, les snapins et l'extension d'inscription d'un preset.")
                .WithExample("fog", "artifacts", "poste.ntlike.json", "-o", "fog")
                .WithExample("fog", "artifacts", "poste.ntlike.json", "-o", "fog", "--only", "registration");
        });

        config.AddBranch("wds", wds =>
        {
            wds.SetDescription("Windows Deployment Services : scripts d'un preset et état du serveur.");
            wds.AddCommand<WdsStatusCommand>("status")
                .WithDescription("Affiche l'état et les images d'un serveur WDS (Windows).")
                .WithExample("wds", "status")
                .WithExample("wds", "status", "--server", "wds01.exemple.local", "--json");
            wds.AddCommand<WdsScriptsCommand>("scripts")
                .WithDescription("Génère les scripts et fichiers de réponses WDS d'un preset Windows.")
                .WithExample("wds", "scripts", "poste.ntlike.json", "-o", "wds")
                .WithExample("wds", "scripts", "poste.ntlike.json", "-o", "wds", "--target-dir", @"D:\NTLike\WDS");
        });

        config.AddBranch("pxe", pxe =>
        {
            pxe.SetDescription("Démarrage réseau : configuration du DHCP et de WDS, installation de Linux et diagnostic.");
            pxe.AddCommand<PxeConfigCommand>("config")
                .WithDescription("Écrit la configuration PXE des serveurs DHCP (Windows, ISC, Kea, dnsmasq) et le script de WDS.")
                .WithExample("pxe", "config", "poste.ntlike.json", "-o", "pxe")
                .WithExample("pxe", "config", "poste.ntlike.json", "-o", "pxe", "--dhcp", "dnsmasq", "--tftp", "192.168.1.10")
                .WithExample("pxe", "config", "serveur.ntlike.json", "-o", "pxe", "--dhcp", "wds");
            pxe.AddCommand<PxeFilesCommand>("files")
                .WithDescription("Réunit les programmes iPXE que WDS doit servir.")
                .WithExample("pxe", "files", "serveur.ntlike.json", "-o", @"pxe\ipxe")
                .WithExample("pxe", "files", "serveur.ntlike.json", "-o", @"pxe\ipxe", "--from", "tftp://192.168.1.10");
            pxe.AddCommand<PxeLinuxCommand>("linux")
                .WithDescription("Prépare l'installation par le réseau d'une ISO Linux (HTTP ou NFS, script iPXE).")
                .WithExample("pxe", "linux", "serveur.ntlike.json")
                .WithExample("pxe", "linux", "serveur.ntlike.json", "--iso", "serveur.iso", "-o", "pxe", "--url", "http://192.168.1.10/serveur");
            pxe.AddCommand<PxeTestCommand>("test")
                .WithDescription("Joue le démarrage réseau de chaque type de poste ; code de sortie 1 en cas de problème.")
                .WithExample("pxe", "test", "poste.ntlike.json")
                .WithExample("pxe", "test", "--tftp", "192.168.1.10", "--client", "uefi-x64", "--json");
        });

        config.AddBranch("network-kit", kit =>
        {
            kit.SetDescription("Kit de déploiement réseau : WinPE qui applique l'image depuis un partage.");
            kit.AddCommand<NetworkKitCommand>("generate")
                .WithDescription("Génère le partage et les scripts du kit d'un preset Windows.")
                .WithExample("network-kit", "generate", "poste.ntlike.json", "-o", "kit");
        });

        config.AddBranch("compose", compose =>
        {
            compose.SetDescription("Fait une image à jour en une demande, et la tient à jour. « ntlike compose NOM » : « ntlike compose build NOM ».");
            compose.AddCommand<ComposeBuildCommand>("build")
                .WithDescription("Construit ou met à jour une composition : téléchargement, mises à jour, essai et publication.")
                .WithExample("compose", "build", "--system", "windows11", "--edition", "Professional", "--language", "fr-FR")
                .WithExample("compose", "build", "\"Windows 11 Pro fr-FR\"", "--if-newer")
                .WithExample("compose", "build", "Bureautique", "--preset", "poste.ntlike.json", "--trial", "required")
                .WithExample("compose", "build", "--all", "--if-newer");
            compose.AddCommand<ComposeSetCommand>("set")
                .WithDescription("Garde une composition ou change ses choix, sans construire.")
                .WithExample("compose", "set", "Serveur", "--system", "ubuntu", "--release", "24.04", "--edition", "live-server")
                .WithExample("compose", "set", "Bureautique", "--updates", "26100.4349");
            compose.AddCommand<ComposeListCommand>("list")
                .WithDescription("Liste les compositions.")
                .WithExample("compose", "list");
            compose.AddCommand<ComposeShowCommand>("show")
                .WithDescription("Affiche une composition et son image.")
                .WithExample("compose", "show", "Bureautique");
            compose.AddCommand<ComposeCheckCommand>("check")
                .WithDescription("Dit ce qui a été publié depuis l'image gardée, sans rien télécharger.")
                .WithExample("compose", "check", "Bureautique");
            compose.AddCommand<ComposeDeleteCommand>("delete")
                .WithDescription("Oublie une composition ; son image reste.")
                .WithExample("compose", "delete", "Bureautique");
        });

        config.AddBranch("download", download =>
        {
            download.SetDescription("Télécharge des images Windows et Linux.");
            download.AddCommand<DownloadListCommand>("list")
                .WithDescription("Liste les images proposées.")
                .WithExample("download", "list", "windows11", "--language", "fr-FR")
                .WithExample("download", "list", "ubuntu", "--release", "24.04", "--edition", "serveur");
            download.AddCommand<DownloadGetCommand>("get")
                .WithDescription("Télécharge, vérifie et prépare une image.")
                .WithExample("download", "get", "windows11-consumer", "--language", "fr-FR", "-o", @"D:\ISO")
                .WithExample("download", "get", "ubuntu/24.04/serveur");
            download.AddCommand<DownloadUrlCommand>("url")
                .WithDescription("Télécharge une image à partir de son adresse.")
                .WithExample("download", "url", "https://serveur.exemple.local/Win11.iso", "-o", @"D:\ISO\Win11.iso");
            download.AddCommand<DownloadPageCommand>("page")
                .WithDescription("Affiche l'adresse de la page officielle.")
                .WithExample("download", "page", "windows11");
        });

        config.AddCommand<InfoCommand>("info")
            .WithDescription("Affiche les éditions d'une source, ou décrit une image Linux.")
            .WithExample("info", @"D:\ISO\Win11.iso")
            .WithExample("info", @"E:\", "--index", "6", "--json")
            .WithExample("info", @"D:\ISO\ubuntu.iso");

        config.AddBranch("image", image =>
        {
            image.SetDescription("Lit, convertit, modifie, réunit et monte des images, sans preset.");
            image.AddCommand<ImageListCommand>("list")
                .WithDescription("Affiche les images d'un fichier WIM, ESD, SWM, VHD ou VHDX, ou les couches d'une image Linux.")
                .WithExample("image", "list", @"D:\Support\sources\boot.wim", "--details");
            image.AddCommand<ImageMountCommand>("mount")
                .WithDescription("Monte une image dans un dossier vide.")
                .WithExample("image", "mount", @"D:\Images\install.wim", "--index", "6", "--dir", @"C:\Montage")
                .WithExample("image", "mount", @"D:\Images\install.wim", "--index", "6", "--dir", @"C:\Montage", "--read-only");
            image.AddCommand<ImageInventoryCommand>("inventory")
                .WithDescription("Liste le contenu d'un Windows monté ou d'une image Linux : paquets, applications, services, comptes ou fichiers.")
                .WithExample("image", "inventory", @"C:\Montage", "--only", "apps,services")
                .WithExample("image", "inventory", @"C:\Montage", "--search", "xbox", "--json")
                .WithExample("image", "inventory", @"D:\ISO\ubuntu.iso", "--only", "packages,snaps", "--search", "firefox");
            image.AddCommand<ImageDependenciesCommand>("dependencies")
                .WithDescription("Montre qui a besoin de quoi dans un Windows monté.")
                .WithExample("image", "dependencies", @"C:\Montage", "Spooler")
                .WithExample("image", "dependencies", @"C:\Montage", "printing", "--all", "--json")
                .WithExample("image", "dependencies", @"C:\Montage", "--preset", "poste.ntlike.json");
            image.AddCommand<ImageVerifyCommand>("verify")
                .WithDescription("Contrôle les fonctions protégées d'un preset dans un Windows monté.")
                .WithExample("image", "verify", "poste.ntlike.json", "--mounted", @"C:\Montage")
                .WithExample("image", "verify", "poste.ntlike.json", "--mounted", @"C:\Montage", "--before");
            image.AddCommand<ImageSearchCommand>("search")
                .WithDescription("Cherche un paquet dans les dépôts d'une image Linux.")
                .WithExample("image", "search", @"D:\ISO\ubuntu.iso", "libreoffice")
                .WithExample("image", "search", @"D:\ISO\ubuntu.iso", "code", "--preset", "poste.ntlike.json", "--json");
            image.AddCommand<ImageUnmountCommand>("unmount")
                .WithDescription("Démonte une image, avec (--commit) ou sans (--discard) ses modifications.")
                .WithExample("image", "unmount", "--dir", @"C:\Montage", "--commit");
            image.AddCommand<ImageMountedCommand>("mounted")
                .WithDescription("Affiche les images montées et leur état.")
                .WithExample("image", "mounted", "--json");
            image.AddCommand<ImageRemountCommand>("remount")
                .WithDescription("Remonte une image signalée « à remonter » (ordinateur redémarré pendant un montage).")
                .WithExample("image", "remount", "--dir", @"C:\Montage");
            image.AddCommand<ImageCleanupCommand>("cleanup")
                .WithDescription("Abandonne la construction interrompue et supprime les points de montage orphelins ou endommagés.")
                .WithExample("image", "cleanup")
                .WithExample("image", "cleanup", "--workspace", @"D:\NTLike");
            image.AddCommand<ImageConvertCommand>("convert")
                .WithDescription("Convertit une image, un support ou un disque ; capture un disque virtuel.")
                .WithExample("image", "convert", @"D:\ISO\Win11.iso", "-o", @"D:\Images\install.wim", "--index", "6")
                .WithExample("image", "convert", @"D:\Support", "-o", @"D:\Support", "--format", "swm", "--force")
                .WithExample("image", "convert", @"D:\VM\modele.vhdx", "-o", @"D:\Images\modele.wim", "--name", "Modèle 2026")
                .WithExample("image", "convert", @"D:\ISO\noble.img", "-o", @"D:\VM\noble.vhdx");
            image.AddCommand<ImageEditCommand>("edit")
                .WithDescription("Renomme, range, copie et supprime les éditions d'une image.")
                .WithExample("image", "edit", @"D:\Images\install.wim", "--name", "1=Atelier", "--delete", "3")
                .WithExample("image", "edit", @"D:\Images\install.wim", "--order", "6", "--duplicate", "6=Salle 12", "-o", @"D:\Images\postes.wim");
            image.AddCommand<ImageMergeCommand>("merge")
                .WithDescription("Réunit les éditions de plusieurs sources.")
                .WithExample("image", "merge", @"D:\ISO\Win11.iso", @"D:\ISO\Win10.iso", "-o", @"D:\ISO\Postes.iso", "--index", "1:6", "--index", "2:6");
        });

        config.AddBranch("queue", queue =>
        {
            queue.SetDescription("Constructions faites l'une après l'autre.");
            queue.AddCommand<QueueAddCommand>("add")
                .WithDescription("Ajoute une construction à la liste.")
                .WithExample("queue", "add", "poste.ntlike.json", "--source", @"D:\ISO\Win11.iso", "--index", "6");
            queue.AddCommand<QueueListCommand>("list")
                .WithDescription("Affiche la liste, ses résultats et ses échecs.")
                .WithExample("queue", "list", "--json");
            queue.AddCommand<QueueRemoveCommand>("remove")
                .WithDescription("Retire des constructions de la liste, sans toucher à leurs fichiers.")
                .WithExample("queue", "remove", "2")
                .WithExample("queue", "remove", "--done");
            queue.AddCommand<QueueRunCommand>("run")
                .WithDescription("Exécute les constructions en attente ; code de sortie de la plus grave.")
                .WithExample("queue", "run", "--yes")
                .WithExample("queue", "run", "2", "3", "--stop-on-error");
        });

        config.AddBranch("host", host =>
        {
            host.SetDescription("Windows installé : cet ordinateur, un autre volume ou un disque virtuel.");
            host.AddCommand<HostInfoCommand>("info")
                .WithDescription("Affiche l'identité du Windows installé, et les autres de cet ordinateur.")
                .WithExample("host", "info")
                .WithExample("host", "info", "--target", @"E:\", "--json");
            host.AddCommand<HostCheckCommand>("check")
                .WithDescription("Compare un Windows installé à un preset ; code de sortie 10 s'il diffère.")
                .WithExample("host", "check", "poste.ntlike.json")
                .WithExample("host", "check", "poste.ntlike.json", "--users", "-o", "poste.html")
                .WithExample("host", "check", "poste.ntlike.json", "--target", @"D:\VM\poste.vhdx", "--json");
            host.AddCommand<HostApplyCommand>("apply")
                .WithDescription("Applique un preset à un Windows installé ; --what-if simule.")
                .WithExample("host", "apply", "poste.ntlike.json", "--what-if")
                .WithExample("host", "apply", "poste.ntlike.json", "--restore-point", "--users")
                .WithExample("host", "apply", "poste.ntlike.json", "--target", @"E:\", "--yes");
            host.AddCommand<HostScriptCommand>("script")
                .WithDescription("Écrit le script qui compare ou corrige un poste sans NTLike.")
                .WithExample("host", "script", "poste.ntlike.json", "-o", "poste.ps1");
            host.AddCommand<HostKeepCommand>("keep")
                .WithDescription("Refait les retraits d'un preset après chaque mise à jour de Windows.")
                .WithExample("host", "keep")
                .WithExample("host", "keep", "poste.ntlike.json")
                .WithExample("host", "keep", "--remove", "--yes");
            host.AddCommand<HostRepairCommand>("repair")
                .WithDescription("Vérifie et répare un Windows installé, étape par étape.")
                .WithExample("host", "repair", "--check")
                .WithExample("host", "repair", "store", "--source", @"D:\Win11.iso", "--limit-access")
                .WithExample("host", "repair", "boot", "--target", @"E:\", "--yes");
            host.AddCommand<HostUpgradeCommand>("upgrade")
                .WithDescription("Met à niveau ou répare sur place, en gardant applications et fichiers.")
                .WithExample("host", "upgrade", @"D:\ISO\Win11-perso.iso", "--scan")
                .WithExample("host", "upgrade", @"\\nas\win11", "--preset", "poste.ntlike.json", "--yes")
                .WithExample("host", "upgrade", "--result");
            host.AddCommand<HostUpdatesCommand>("updates")
                .WithDescription("Cherche et installe les mises à jour de l'ordinateur, ou lit leur historique.")
                .WithExample("host", "updates")
                .WithExample("host", "updates", "KB5072033", "--yes")
                .WithExample("host", "updates", "--history", "--json");
            host.AddCommand<HostDraftCommand>("draft")
                .WithDescription("Écrit un preset d'après un Windows installé et son image d'origine.")
                .WithExample("host", "draft", @"D:\Win11\sources\install.wim", "-o", "poste.ntlike.json");
        });

        config.AddBranch("secureboot", secureBoot =>
        {
            secureBoot.SetDescription("Secure Boot : signature des fichiers de démarrage, et PC qui les acceptent.");
            secureBoot.AddCommand<SecureBootCheckCommand>("check")
                .WithDescription("Dit qui a signé les fichiers de démarrage d'une source, et sur quels PC elle démarre.")
                .WithExample("secureboot", "check", @"D:\ISO\Win11.iso")
                .WithExample("secureboot", "check", @"E:\", "--require", "2011")
                .WithExample("secureboot", "check", @"D:\ISO\Win11.iso", "--preset", "poste.ntlike.json")
                .WithExample("secureboot", "check", "tftp://192.168.1.10", "--cert", "site.cer", "--json");
            secureBoot.AddCommand<SecureBootLoaderCommand>("loader")
                .WithDescription("Change le chargeur UEFI d'une clé ou d'un support : 2011, 2023 ou les deux.")
                .WithExample("secureboot", "loader", @"E:\", "--use", "both");
            secureBoot.AddCommand<SecureBootHostCommand>("host")
                .WithDescription("Affiche Secure Boot de cet ordinateur : certificats, révocations, avancement vers 2023.")
                .WithExample("secureboot", "host", "--json");
            secureBoot.AddCommand<SecureBootPrepareCommand>("prepare")
                .WithDescription("Fait une étape vers 2023 sur cet ordinateur ; relancée, elle reprend où elle en est.")
                .WithExample("secureboot", "prepare", "deploy")
                .WithExample("secureboot", "prepare", "revoke", "--what-if");
        });

        config.AddBranch("report", report =>
        {
            report.SetDescription("Constructions faites, et leurs rapports.");
            report.AddCommand<ReportListCommand>("list")
                .WithDescription("Liste les constructions d'un espace de travail.")
                .WithExample("report", "list")
                .WithExample("report", "list", "--workspace", @"D:\NTLike", "--json");
            report.AddCommand<ReportShowCommand>("show")
                .WithDescription("Affiche un rapport : demandé, fait, échecs, fichiers produits.")
                .WithExample("report", "show")
                .WithExample("report", "show", @"D:\ISO\Poste.rapport.json", "--json");
            report.AddCommand<ReportCompareCommand>("compare")
                .WithDescription("Compare deux constructions : demandes, applications, paquets, services, tailles.")
                .WithExample("report", "compare", "avant.rapport.json", "apres.rapport.json")
                .WithExample("report", "compare", "20261228-143012-3F2A91", "20261229-091500-B81D07", "-o", "differences.html");
            report.AddCommand<ReportDeleteCommand>("delete")
                .WithDescription("Efface le journal et le rapport d'une construction ; les images restent.")
                .WithExample("report", "delete", "20261228-143012-3F2A91", "--yes");
        });

        config.AddBranch("trial", trial =>
        {
            trial.SetDescription("Essaie une image dans une machine virtuelle.");
            trial.AddCommand<TrialRunCommand>("run")
                .WithDescription("Installe l'image, seule, dans une machine virtuelle et la contrôle ; code 10 si un contrôle échoue.")
                .WithExample("trial", "run", "poste.ntlike.json")
                .WithExample("trial", "run", "poste.ntlike.json", @"D:\ISO\Poste.iso", "--scenario", "twoDisks", "--scenario", "powerCut");
            trial.AddCommand<TrialListCommand>("list")
                .WithDescription("Liste les essais d'un espace de travail.")
                .WithExample("trial", "list");
            trial.AddCommand<TrialShowCommand>("show")
                .WithDescription("Affiche ou exporte le résultat d'un essai.")
                .WithExample("trial", "show")
                .WithExample("trial", "show", "20261229-221503-4F2A9C", "-o", "essai.html");
            trial.AddCommand<TrialCompareCommand>("compare")
                .WithDescription("Compare deux essais ; code 10 si le second est moins bon.")
                .WithExample("trial", "compare", "20261228-201500-1B7D30", "20261229-221503-4F2A9C", "-o", "avant-apres.html");
            trial.AddCommand<TrialDeleteCommand>("delete")
                .WithDescription("Efface le rapport d'un essai.")
                .WithExample("trial", "delete", "20261229-221503-4F2A9C");
            trial.AddCommand<TrialCleanCommand>("clean")
                .WithDescription("Efface les machines laissées par un essai coupé.")
                .WithExample("trial", "clean", "--what-if")
                .WithExample("trial", "clean", "--kept", "--yes");
            trial.AddCommand<TrialHostCommand>("host")
                .WithDescription("Dit si cet ordinateur peut faire des essais ; active Hyper-V sur demande.")
                .WithExample("trial", "host")
                .WithExample("trial", "host", "--enable");
        });

        config.AddBranch("iso", iso =>
        {
            iso.SetDescription("Crée des ISO d'installation de Windows.");
            iso.AddCommand<IsoCreateCommand>("create")
                .WithDescription("Crée un ISO Windows amorçable.")
                .WithExample("iso", "create", @"D:\Support", "-o", @"D:\ISO\Win11-perso.iso", "--label", "WIN11_PERSO")
                .WithExample("iso", "create", @"D:\Support", "-o", @"D:\ISO\Win11-perso.iso", "--boot", "uefi", "--certificate", "uefica2023");
        });

        config.AddBranch("usb", usb =>
        {
            usb.SetDescription("Crée des clés USB amorçables.");
            usb.AddCommand<UsbListCommand>("list")
                .WithDescription("Liste les clés USB et les cartes SD (Windows).")
                .WithExample("usb", "list")
                .WithExample("usb", "list", "--all", "--json");
            usb.AddCommand<UsbCreateCommand>("create")
                .WithDescription("Efface un disque et en fait une clé d'installation (Windows, administrateur).")
                .WithExample("usb", "create", @"D:\ISO\Win11.iso", "--disk", "2")
                .WithExample("usb", "create", @"C:\NTLike\Media", "--disk", "2", "--layout", "ntfs", "--label", "WIN11", "--yes");
        });

        config.AddBranch("secret", secret =>
        {
            secret.SetDescription("Chiffre et contrôle les secrets des presets.");
            secret.AddCommand<SecretProtectCommand>("protect")
                .WithDescription("Chiffre un secret (DPAPI, Windows) et affiche l'objet JSON à coller dans un preset.")
                .WithExample("secret", "protect")
                .WithExample("secret", "protect", "--stdin");
            secret.AddCommand<SecretCheckCommand>("check")
                .WithDescription("Liste les secrets d'un preset, leur mode de stockage et leur disponibilité.")
                .WithExample("secret", "check", "poste.ntlike.json", "--decrypt")
                .WithExample("secret", "check", "poste.ntlike.json", "--strict", "--json");
        });

        config.AddBranch("linux", linux =>
        {
            linux.SetDescription("Système Linux qui construit les images Linux : WSL 2, cet ordinateur ou une machine SSH.");
            linux.AddCommand<LinuxStatusCommand>("status")
                .WithDescription("Affiche l'état du système Linux ; code de sortie 1 s'il n'est pas prêt.")
                .WithExample("linux", "status")
                .WithExample("linux", "status", "--linux-host", "root@srv-linux", "--json");
            linux.AddCommand<LinuxInstallCommand>("install")
                .WithDescription("Installe ce qui manque : WSL, la distribution NTLike, les programmes.")
                .WithExample("linux", "install")
                .WithExample("linux", "install", "--distribution", @"D:\NTLike\ntlike.tar.gz", "--wsl-package", @"D:\NTLike\wsl.2.6.3.0.x64.msi", "--yes");
            linux.AddCommand<LinuxRepairCommand>("repair")
                .WithDescription("Refait la distribution NTLike, ou réinstalle les programmes d'une autre machine.")
                .WithExample("linux", "repair", "--yes");
            linux.AddCommand<LinuxRemoveCommand>("remove")
                .WithDescription("Retire la distribution NTLike et son disque ; ailleurs, le dossier de travail.")
                .WithExample("linux", "remove", "--yes");
            linux.AddCommand<LinuxCleanCommand>("clean")
                .WithDescription("Vide le cache et efface ce qu'ont laissé des constructions interrompues.")
                .WithExample("linux", "clean");
            linux.AddCommand<LinuxExportCommand>("export")
                .WithDescription("Enregistre la distribution NTLike pour un ordinateur sans Internet.")
                .WithExample("linux", "export", "-o", @"D:\NTLike\ntlike.tar.gz");
            linux.AddCommand<LinuxSetCommand>("set")
                .WithDescription("Affiche ou change les réglages du système Linux, communs avec la fenêtre.")
                .WithExample("linux", "set", "--linux-host", "admin@srv-linux:2222", "--linux-key", @"C:\Users\admin\.ssh\id_ed25519")
                .WithExample("linux", "set", "--linux-host", "auto", "--cache-limit", "40");
        });

        config.AddBranch("mcp", mcp =>
        {
            mcp.SetDescription("Assistants (Model Context Protocol) : sert une application, et règle ses droits.");
            mcp.SetDefaultCommand<McpServeCommand>();
            mcp.AddCommand<McpListCommand>("list")
                .WithDescription("Liste les applications inscrites et leurs droits.")
                .WithExample("mcp", "list");
            mcp.AddCommand<McpAddCommand>("add")
                .WithDescription("Inscrit une application, ou change ses droits, et affiche sa configuration.")
                .WithExample("mcp", "add", "Bureau")
                .WithExample("mcp", "add", "Bureau", "--allow-changes");
            mcp.AddCommand<McpRemoveCommand>("remove")
                .WithDescription("Oublie une application.")
                .WithExample("mcp", "remove", "Bureau");
        });

        config.AddCommand<ToolsCommand>("tools")
            .WithDescription("Affiche les outils détectés (DISM, ADK, oscdimg, PowerShell, programmes Linux), les droits et le système.")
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
