using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Artefacts FOG écrits à la fin du plan sous <c>{output}\FOG</c> : kit de capture (fichier de réponses de sysprep,
/// script de préparation, définition d'image), entrée de menu iPXE (wimboot) et paquets de snapins.
/// </summary>
internal static class FogArtifactsPlanner
{
    /// <summary>Script lancé par les snapins générés (dans le dossier extrait par le client FOG).</summary>
    public const string SnapinWrapperFileName = "ntlike-install.cmd";

    /// <summary>Étapes des artefacts FOG (aucune si l'intégration est désactivée).</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context, NetworkKitInfo kit)
    {
        var fog = context.Preset.Deployment.Fog;
        if (!fog.Enabled)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        if (fog.GenerateCaptureKit && CaptureKit(context, fog) is { } capture)
        {
            steps.Add(capture);
        }

        if (fog.GenerateIpxeMenu && IpxeMenu(context, fog, kit) is { } ipxe)
        {
            steps.Add(ipxe);
        }

        if (fog.GenerateSnapins)
        {
            steps.AddRange(Snapins(context, fog));
        }

        return steps;
    }

    // ----- Kit de capture -----

    private static PlanStep? CaptureKit(PlanContext context, FogOptions fog)
    {
        var directory = DeploymentLayout.FogCaptureKitDirectory(context.Layout);
        var answer = DeploymentSupport.CreateAnswerFile(context, UnattendScenario.Sysprep, "NTL-FOG-028", includeContributions: false, DeploymentSupport.DeployedEdition(context, finalIndex: null));
        if (answer is null)
        {
            return null;
        }

        if (!FogServerAddress.TryParse(fog.ServerUrl, out var server) && !context.Issues.Any(i => i.Code == "NTL-FOG-001"))
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-001", $"URL du serveur FOG invalide : « {fog.ServerUrl} » ; le kit de capture demandera -FogServer pour créer la tâche de capture.", "Deployment.Fog.ServerUrl");
        }
        var definition = FogImageDefinition.FromOptions(fog, context.Preset.Name, DeploymentSupport.Build(context), DeploymentSupport.IsServer(context));
        foreach (var error in definition.ValidateForCreate())
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-019", $"Définition de l'image FOG ({DeploymentLayout.FogImageDefinitionFileName}) : {error}", "Deployment.Fog.ImageName");
        }

        var imageName = definition.Name ?? context.Preset.Name;
        var script = ScriptText.Render("Fog-PrepareCapture.ps1", new Dictionary<string, string>
        {
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["FOG_SERVER"] = ScriptText.PsQuote(server?.ServerUrl ?? fog.ServerUrl),
            ["FOG_IMAGE"] = ScriptText.PsQuote(imageName),
            ["ALLOW_HTTP"] = ScriptText.PsBool(fog.AllowInsecureHttp),
            ["PRESET_NAME"] = ScriptText.PsQuote(context.Preset.Name),
            ["DELAY_CLIENT"] = ScriptText.PsBool(fog.DelayClientUntilSetupComplete),
            ["ANSWER_SENSITIVE"] = ScriptText.PsBool(answer.MayContainSecrets),
            ["CLEAN_ANSWER_FILES"] = ScriptText.PsBool(context.Preset.PostSetup.CleanupAnswerFiles),
            ["SYSPREP_FILE"] = ScriptText.PsQuote(DeploymentLayout.SysprepAnswerFileName),
        });

        if (answer.MayContainSecrets)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-021", $"Le fichier de réponses du kit de capture {answer.SecretsClause} : conservez le kit sur un support protégé et non sur le disque capturé.", "Unattend");
        }

        return new PlanStep
        {
            Id = context.StepId("fog-capture-kit"),
            Title = "FOG : kit de capture (sysprep et tâche de capture)",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new CreateDirectoryAction(directory) { Description = "Dossier du kit de capture FOG" },
                answer.ToAction(WinPath.Combine(directory, DeploymentLayout.SysprepAnswerFileName), "Fichier de réponses de sysprep (generalize, specialize, oobeSystem)"),
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.CaptureScriptFileName), ScriptText.Crlf(script))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Script de préparation de la machine de référence",
                },
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.FogImageDefinitionFileName), definition.ToJsonString() + "\n")
                {
                    Description = "Définition de l'image FOG (POST /fog/api/v1/image)",
                },
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.ReadmeFileName), CaptureReadme(context, fog, imageName, definition.OsId, answer))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi du kit de capture",
                },
            ],
        };
    }

    /// <summary>Pourquoi sysprep ne doit pas être lancé sous le compte SYSTEM (celui des snapins).</summary>
    private const string SysprepAsSystemWarning =
        "Microsoft ne prend pas en charge sysprep sous le compte système local : sur Windows 11 24H2 et 25H2 et sur Windows Server 2025, "
        + "l'inscription de certains paquets AppX est ignorée, puis `explorer.exe`, le menu Démarrer ou Paramètres peuvent échouer.";

    private static string CaptureReadme(PlanContext context, FogOptions fog, string imageName, int? osId, AnswerFile answer)
    {
        var s = new StringBuilder();
        s.Append("# Kit de capture FOG — ").Append(context.Preset.Name).Append("\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("## Contenu\n\n");
        s.Append("- `").Append(DeploymentLayout.CaptureScriptFileName).Append("` : prépare la machine de référence (client FOG, tâche de capture facultative) puis lance sysprep.\n");
        s.Append("- `").Append(DeploymentLayout.SysprepAnswerFileName).Append("` : fichier de réponses passé à `sysprep /generalize /oobe /shutdown /unattend:`.\n");
        s.Append("- `").Append(DeploymentLayout.FogImageDefinitionFileName).Append("` : définition de l'image FOG « ").Append(imageName).Append(" » (`POST /fog/api/v1/image`), créée par le script si elle n'existe pas.\n\n");
        s.Append("## Procédure\n\n");
        s.Append("1. Déployez l'image NTLike sur une machine de référence enregistrée dans FOG, puis personnalisez-la.\n");
        s.Append("2. Copiez ce dossier sur une clé USB ou un partage : **pas sur le disque système**, qui serait capturé avec l'image.\n");
        s.Append("3. Créez la tâche de capture : dans FOG (hôte, tâches de base, Capture) ou avec `-CreateCaptureTask` ; le jeton d'API FOG (Administration > API > API Tokens) est alors demandé, ou lu dans la variable `NTLIKE_FOG_TOKEN`, et n'est jamais écrit sur disque. L'API exige HTTPS.\n");
        s.Append("4. Ouvrez une session d'administrateur sur la machine puis, dans une console PowerShell **ouverte en tant qu'administrateur** : `powershell.exe -ExecutionPolicy Bypass -File .\\").Append(DeploymentLayout.CaptureScriptFileName).Append(" -CreateCaptureTask`.\n");
        s.Append("5. La machine s'arrête (`-Reboot` pour redémarrer) : démarrez-la sur le réseau (PXE) ; FOG capture le disque dans l'image « ").Append(imageName).Append(" ».\n\n");
        s.Append("**Ne lancez jamais ce script, ni sysprep, depuis un snapin FOG, une tâche planifiée SYSTEM ou `SetupComplete.cmd`.** ").Append(SysprepAsSystemWarning).Append(" Le script refuse alors de lancer sysprep.\n\n");
        s.Append("## Client FOG\n\n");
        s.Append("- Agent FOG (`fog-agent`) : le service est arrêté et son identité (`%ProgramData%\\FOG\\agent\\key.pem`, `cert.pem`) supprimée, pour que chaque clone se réinscrive avec sa propre identité.\n");
        s.Append("- Client historique (`FOGService`) : le service est arrêté avant sysprep.\n");
        if (fog.DelayClientUntilSetupComplete)
        {
            s.Append("- Le service est **désactivé** avant sysprep puis réactivé par `%WINDIR%\\Setup\\Scripts\\SetupComplete.cmd` (lignes ajoutées à la fin du fichier, avant son dernier `exit`), pour éviter un renommage ou une jonction avec l'identité de la machine de référence : `start= auto` pour `fog-agent`, `start= delayed-auto` pour `FOGService`, comme à leur installation.\n");
            s.Append("- Windows n'exécute pas `SetupComplete.cmd` quand la clé de produit relève du canal OEM (éditions clientes hors Enterprise) : le client FOG resterait désactivé. Installez avec une clé de vente au détail, MAK ou KMS cliente.\n");
        }

        s.Append('\n');
        s.Append("## Post-installation\n\n");
        s.Append(context.Preset.PostSetup.DeletePayloadWhenDone
            ? "- Logiciels, scripts et réglages ont été appliqués à la machine de référence : ils font partie de l'image et ne sont pas exécutés de nouveau sur les postes déployés, sauf ceux de la phase `everyUserFirstLogon`.\n"
            : "- Le preset conserve les scripts de post-installation (`postSetup.deletePayloadWhenDone` désactivé) : `SetupComplete.cmd` les exécutera de nouveau sur chaque poste déployé. Pour l'éviter, supprimez `" + PostSetupPaths.ScriptOnTarget(PostSetupPaths.PostSetupScriptName) + "` de la machine de référence.\n");
        if (context.Preset.Domain.Mode == DomainJoinMode.PostSetup)
        {
            s.Append("- **Jonction au domaine : les postes déployés ne seront pas joints.** Ce preset ne joint que la machine de référence (`domain.mode` = `postSetup`) ; confiez la jonction au client FOG (`fogClient`) ou au fichier de réponses (`unattend`).\n");
        }

        s.Append('\n');
        s.Append("## Nom des postes déployés\n\n");
        if (context.Preset.Unattend is { Enabled: true, ComputerNameMode: ComputerNameMode.Pattern } && context.Preset.PostSetup.DeletePayloadWhenDone)
        {
            s.Append("- Le modèle de nom du preset n'est appliqué qu'à la machine de référence : les postes déployés reçoivent un nom aléatoire, puis celui de leur hôte FOG si le client est installé.\n");
        }

        s.Append("- Si `FOG_CHANGE_HOSTNAME_EARLY` est actif sur le serveur (valeur par défaut), FOG écrit le nom de l'hôte dans le registre du disque déployé, avant le premier démarrage. Il ne l'écrit que dans `ControlSet001` (`CurrentControlSet` n'existe pas hors ligne) et seulement pour une image enregistrée avec un système Windows.\n");
        s.Append("- Avec le système « Other » (99), il n'écrit rien et refuse les images redimensionnables : enregistrez l'image avec 9 (Windows 10), 10 (Windows 11) ou 11 (Windows Server).");
        s.Append(osId == FogOperatingSystems.Other ? " **Ce preset demande le système 99** : corrigez `deployment.fog.osId` ou `" + DeploymentLayout.FogImageDefinitionFileName + "` avant de créer l'image.\n" : "\n");
        s.Append("- Il n'est pas vérifié que ce nom survive à la phase specialize d'une image généralisée, qui applique le nom du fichier de réponses : contrôlez le nom d'un premier poste déployé, ou laissez le client FOG le renommer.\n\n");
        s.Append("## Vérifications avant sysprep\n\n");
        s.Append("- BitLocker doit être désactivé sur le volume système (le script le vérifie).\n");
        s.Append("- En cas d'échec de sysprep, consultez `%WINDIR%\\System32\\Sysprep\\Panther\\setupact.log` (applications Microsoft Store installées pour un seul utilisateur, notamment).\n\n");
        s.Append("## Fichier de réponses\n\n");
        if (answer.MayContainSecrets)
        {
            s.Append("- Il ").Append(answer.SecretsClause).Append(", en clair ou simplement encodés : protégez ce kit.\n");
        }

        s.Append("- Avant sysprep, le script supprime les anciennes copies présentes sur la machine de référence : elles seraient capturées avec l'image.\n");
        if (context.Preset.PostSetup.CleanupAnswerFiles)
        {
            s.Append("- Windows garde une copie du fichier dans `%WINDIR%\\Panther` de chaque poste déployé. PostSetup.ps1 ne la supprime pas (il a été exécuté, puis supprimé, sur la machine de référence) : le script ajoute cette suppression à `SetupComplete.cmd`. Si le fichier ouvre une session automatiquement ou contient des commandes de première ouverture de session, une tâche planifiée la fait 30 minutes après l'ouverture de session.\n");
            s.Append("- Supprimez cette copie vous-même si `SetupComplete.cmd` n'est pas exécuté (clé du canal OEM) ou si vous lancez sysprep à la main (`-SkipSysprep`).\n");
        }
        else
        {
            s.Append("- Windows garde une copie du fichier dans `%WINDIR%\\Panther` de chaque poste déployé. Le preset a désactivé son nettoyage (`postSetup.cleanupAnswerFiles`) : elle reste sur le disque, avec les secrets qu'elle contient.\n");
        }

        return s.ToString();
    }

    // ----- Menu iPXE -----

    private static PlanStep? IpxeMenu(PlanContext context, FogOptions fog, NetworkKitInfo kit)
    {
        var baseUrl = string.IsNullOrWhiteSpace(fog.IpxeFilesBaseUrl) ? null : fog.IpxeFilesBaseUrl.Trim();
        if (baseUrl is not null && !FogIpxe.IsValidBaseUrl(baseUrl))
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Error, "NTL-FOG-016", $"URL des fichiers du kit pour iPXE invalide : « {baseUrl} » (http(s):// ou variable iPXE ${{…}}, ASCII sans espace).", "Deployment.Fog.IpxeFilesBaseUrl");
            return null;
        }

        var script = FogIpxe.WimbootScript(baseUrl);
        var definition = new FogPxeMenuEntryDefinition
        {
            Name = fog.IpxeMenuEntryName?.Trim() ?? string.Empty,
            Description = fog.IpxeMenuDescription,
            Params = script,
        };
        var errors = definition.Validate();
        foreach (var error in errors)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Error, "NTL-FOG-017", "Entrée du menu iPXE : " + error, "Deployment.Fog.IpxeMenuEntryName");
        }

        if (errors.Count > 0)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(fog.IpxeMenuDescription) && !ScriptText.IsAscii(fog.IpxeMenuDescription))
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-018", "Le libellé du menu iPXE contient des caractères non ASCII, que la console iPXE peut mal afficher.", "Deployment.Fog.IpxeMenuDescription");
        }

        if (kit.Enabled && kit.Architecture == ImageArchitecture.Arm64)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-029", "Le WinPE du kit est ARM64 : le démarrage par le wimboot de FOG n'est pas vérifié sur ARM64 (l'entrée iPXE vise les postes x64) ; démarrez plutôt le kit par son ISO ou une clé USB.", "Deployment.Fog.GenerateIpxeMenu");
        }

        if (!kit.Enabled)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-022", "L'entrée iPXE démarre le WinPE du kit de déploiement réseau, qui n'est pas activé (Deployment.Network) : fournissez vous-même BCD, boot.sdi et boot.wim.", "Deployment.Fog.GenerateIpxeMenu");
        }

        var directory = DeploymentLayout.FogIpxeDirectory(context.Layout);
        return new PlanStep
        {
            Id = context.StepId("fog-ipxe"),
            Title = "FOG : entrée de menu iPXE (wimboot) du kit de déploiement",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new CreateDirectoryAction(directory) { Description = "Dossier de l'entrée de menu iPXE" },
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.IpxeScriptFileName), ScriptText.Lf(script))
                {
                    Encoding = TextFileEncoding.Ascii,
                    Description = "Script iPXE (paramètres de l'entrée de menu)",
                },
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.PxeMenuEntryFileName), definition.ToJsonString() + "\n")
                {
                    Description = "Définition de l'entrée de menu (POST /fog/api/v1/pxemenuoptions)",
                },
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.ReadmeFileName), IpxeReadme(context, definition, baseUrl, kit))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi de l'entrée de menu iPXE",
                },
            ],
        };
    }

    private static string IpxeReadme(PlanContext context, FogPxeMenuEntryDefinition definition, string? baseUrl, NetworkKitInfo kit)
    {
        var s = new StringBuilder();
        s.Append("# Démarrage du kit NTLike depuis le menu iPXE de FOG\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("Le kit de déploiement réseau (WinPE) est démarré par wimboot, fourni et signé pour Secure Boot par FOG 1.8 (`${boot-url}/service/ipxe/wimboot`).\n\n");
        s.Append("## Fichiers à héberger\n\n");
        s.Append("| Fichier servi | Source |\n|---|---|\n");
        foreach (var (file, _) in FogIpxe.HostedFiles)
        {
            s.Append("| `").Append(file).Append("` | ");
            s.Append(kit.Enabled ? "`" + kit.HostedFileSource(file) + "`" : "votre WinPE").Append(" |\n");
        }

        s.Append('\n');
        s.Append("wimboot ne lit que les WIM compressés en LZX ou XPRESS (`/Compress:max` ou `fast`) : n'exportez pas boot.wim en `recovery`.\n\n");
        s.Append("## Méthode 1 : média WinPE de FOG (recommandée)\n\n");
        s.Append("1. Dans FOG : Imaging > Boot > WinPE Boot Media, téléversez `BCD`, `boot.sdi` et `boot.wim` (téléversement possible uniquement par l'interface web).\n");
        s.Append("2. Créez l'entrée de menu `").Append(definition.Name).Append("` en choisissant ce média : FOG écrit lui-même le script wimboot. Par l'API : `POST /fog/api/v1/pxemenuoptions` avec `{\"name\":\"").Append(definition.Name).Append("\",\"regMenu\":2,\"winpeID\":<n° du média>}`.\n\n");
        s.Append("## Méthode 2 : fichiers sur un serveur web\n\n");
        s.Append("1. Copiez les fichiers dans le dossier servi à l'adresse `").Append(baseUrl ?? FogIpxe.DefaultFilesBaseUrl).Append("`");
        if (baseUrl is null)
        {
            s.Append(" (dossier `ntlike` sous la racine web de FOG, par exemple `/var/www/html/fog/ntlike` ou `/var/www/fog/ntlike` selon la distribution)");
        }

        s.Append(".\n");
        s.Append("2. Créez l'entrée de menu (FOG Configuration > iPXE New Menu Entry, ou Imaging > Boot > iPXE Menu en 1.8.1) avec le nom `").Append(definition.Name).Append("` et, comme paramètres, le contenu de `").Append(DeploymentLayout.IpxeScriptFileName).Append("`. Par l'API : envoyez `").Append(DeploymentLayout.PxeMenuEntryFileName).Append("` à `POST /fog/api/v1/pxemenuoptions`.\n");
        s.Append("3. Le script doit se terminer par `boot || goto MENU` : FOG ajoute ses propres lignes après lui.\n\n");
        s.Append("```\n").Append(ScriptText.Lf(definition.Params ?? string.Empty)).Append("```\n");
        _ = context;
        return s.ToString();
    }

    // ----- Snapins -----

    private static IEnumerable<PlanStep> Snapins(PlanContext context, FogOptions fog)
    {
        var root = DeploymentLayout.FogSnapinsDirectory(context.Layout);
        var manifest = new JsonArray();
        var steps = new List<PlanStep>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in context.Preset.PostSetup.Software.Where(s => s.Enabled).OrderBy(s => s.Order))
        {
            var snapin = SnapinFor(context, item, root, names);
            if (snapin is null)
            {
                continue;
            }

            steps.Add(snapin.Value.Step);
            manifest.Add(snapin.Value.Entry);
        }

        if (manifest.Count == 0)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-023", "Aucun logiciel de la post-installation ne peut devenir un snapin FOG (MSI, EXE, script PowerShell ou commande avec un fichier local).", "Deployment.Fog.GenerateSnapins");
            return steps;
        }

        if (!fog.InstallClient)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Info, "NTL-FOG-024", "Les snapins FOG sont exécutés par le client FOG, dont l'installation n'est pas demandée (InstallClient).", "Deployment.Fog.InstallClient");
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("fog-snapins-manifest"),
            Title = "FOG : manifeste des snapins",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new WriteTextFileAction(WinPath.Combine(root, DeploymentLayout.SnapinManifestFileName), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n")
                {
                    Description = "Champs du formulaire snapin/createwithfile pour chaque paquet",
                },
                new WriteTextFileAction(WinPath.Combine(root, DeploymentLayout.ReadmeFileName), SnapinsReadme(manifest.Count))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi des snapins",
                },
            ],
        });
        return steps;
    }

    private static (PlanStep Step, JsonObject Entry)? SnapinFor(PlanContext context, SoftwareItem item, string root, HashSet<string> names)
    {
        void Skip(string reason) => DeploymentSupport.IssueOnce(context, IssueSeverity.Info, "NTL-FOG-020", $"Logiciel « {item.Name} » non converti en snapin FOG : {reason}.", "PostSetup.Software");

        if (item.Kind is not (SoftwareKind.Msi or SoftwareKind.Exe or SoftwareKind.PowerShell or SoftwareKind.Command))
        {
            Skip("type non pris en charge (MSI, EXE, PowerShell ou commande uniquement)");
            return null;
        }

        string? source = null;
        if (!string.IsNullOrWhiteSpace(item.Source))
        {
            if (Uri.TryCreate(item.Source.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                Skip("la source est une URL (un snapin contient les fichiers d'installation)");
                return null;
            }

            source = DeploymentSupport.ExpandPath(context, item.Source, "NTL-FOG-025", "PostSetup.Software");
            if (source is null)
            {
                return null;
            }
        }
        else if (item.Kind != SoftwareKind.Command)
        {
            Skip("aucun fichier source");
            return null;
        }

        var fileName = source is null ? null : WinPath.GetFileName(source);
        var arguments = item.Arguments?.Trim() ?? string.Empty;
        if (item.Kind == SoftwareKind.Command && arguments.Length == 0 && fileName is null)
        {
            Skip("commande vide");
            return null;
        }

        if (PostSetupAnalyzer.LaunchesSysprep(fileName + " " + arguments))
        {
            Skip("sysprep n'est pas pris en charge sous le compte SYSTEM, celui des snapins ; lancez-le depuis la session d'un administrateur");
            return null;
        }

        if ((fileName is not null && !ScriptText.IsBatchSafe(fileName)) || !arguments.All(c => c is >= ' ' and <= '~'))
        {
            Skip("le nom du fichier ou les arguments contiennent des caractères non ASCII, interdits dans le script cmd du snapin");
            return null;
        }

        var safeName = ScriptText.SafeFileName(item.Name, "snapin");
        var unique = safeName;
        for (var i = 2; !names.Add(unique); i++)
        {
            unique = safeName + "-" + ScriptText.Int(i);
        }

        var directory = WinPath.Combine(root, unique);
        var actions = new List<PlanAction> { new CreateDirectoryAction(directory) { Description = $"Dossier du snapin « {item.Name} »" } };
        if (source is not null)
        {
            if (item.CopyWholeFolder && WinPath.GetDirectoryName(source) is { } folder)
            {
                actions.Add(new CopyAction(folder, directory) { Description = $"Copie du dossier d'installation de « {item.Name} »" });
            }
            else
            {
                actions.Add(new CopyAction(source, WinPath.Combine(directory, fileName!)) { Recurse = false, Description = $"Copie de {fileName}" });
            }

            if (context.Inputs.IsAvailable && !context.Inputs.FileExists(source))
            {
                DeploymentSupport.IssueOnce(context, IssueSeverity.Error, "NTL-FOG-025", $"Fichier du snapin « {item.Name} » introuvable : {source}.", "PostSetup.Software");
            }
        }

        actions.Add(new WriteTextFileAction(WinPath.Combine(directory, SnapinWrapperFileName), SnapinWrapper(item, fileName, arguments))
        {
            Encoding = TextFileEncoding.Ascii,
            Description = "Script d'installation du snapin",
        });
        var zip = WinPath.Combine(root, unique + ".zip");
        actions.Add(new PowerShellAction(SnapinZipScript(directory, zip))
        {
            Description = $"Paquet zip du snapin « {item.Name} »",
        });

        var entry = new JsonObject
        {
            ["name"] = item.Name,
            ["description"] = $"Généré par NTLike ({context.Preset.Name})",
            ["file"] = unique + ".zip",
            ["packtype"] = 1,
            ["rw"] = "cmd.exe",
            ["rwa"] = "/c \"[FOG_SNAPIN_PATH]\\" + SnapinWrapperFileName + "\"",
            ["timeout"] = Math.Max(0, item.TimeoutMinutes) * 60,
            ["successExitCodes"] = new JsonArray(item.SuccessExitCodes.Select(c => (JsonNode)c).ToArray()),
        };

        var step = new PlanStep
        {
            Id = context.StepId("fog-snapin"),
            Title = $"FOG : snapin « {item.Name} »",
            Phase = PlanPhase.Artifacts,
            OnFailure = FailurePolicy.Continue,
            Actions = actions,
        };
        return (step, entry);
    }

    /// <summary>
    /// Script PowerShell 5.1 qui crée le paquet zip du snapin (contenu du dossier, fichiers cachés compris). Chemins
    /// littéraux : <c>Compress-Archive -Path</c> interpréterait les crochets comme des caractères génériques.
    /// </summary>
    internal static string SnapinZipScript(string directory, string zip)
    {
        var q = ScriptText.PsQuote;
        return "$ErrorActionPreference = 'Stop'\r\n"
            + "Add-Type -AssemblyName System.IO.Compression.FileSystem\r\n"
            + "$ntlZip = " + q(zip) + "\r\n"
            + "if (Test-Path -LiteralPath $ntlZip) { Remove-Item -LiteralPath $ntlZip -Force }\r\n"
            + "[System.IO.Compression.ZipFile]::CreateFromDirectory(" + q(directory) + ", $ntlZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)\r\n";
    }

    /// <summary>Script cmd (ASCII, CRLF) lancé par le client FOG dans le dossier extrait du paquet.</summary>
    internal static string SnapinWrapper(SoftwareItem item, string? fileName, string arguments)
    {
        var lines = new List<string>
        {
            "@echo off",
            "rem " + ScriptText.ToAscii(ScriptText.GeneratedHeader()),
            "rem Snapin FOG : " + ScriptText.ToAscii(item.Name).Replace('%', '_'),
            "setlocal",
            "cd /d \"%~dp0\"",
            "rem Le client historique FOG est 32 bits : Sysnative donne acces aux outils 64 bits.",
            "set \"NTL_SYS=%SystemRoot%\\System32\"",
            "if exist \"%SystemRoot%\\Sysnative\\cmd.exe\" set \"NTL_SYS=%SystemRoot%\\Sysnative\"",
        };
        var args = arguments.Length == 0 ? string.Empty : " " + arguments;
        switch (item.Kind)
        {
            case SoftwareKind.Msi:
                lines.Add("\"%NTL_SYS%\\msiexec.exe\" /i \"%~dp0" + fileName + "\" /qn /norestart" + args);
                break;
            case SoftwareKind.Exe:
                lines.Add("\"%~dp0" + fileName + "\"" + args);
                break;
            case SoftwareKind.PowerShell:
                lines.Add("\"%NTL_SYS%\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -ExecutionPolicy Bypass -File \"%~dp0" + fileName + "\"" + args);
                break;
            default:
                lines.Add(fileName is null ? arguments : "\"%~dp0" + fileName + "\"" + args);
                break;
        }

        lines.Add("set \"NTL_EXIT=%ERRORLEVEL%\"");
        lines.Add("exit /b %NTL_EXIT%");
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static string SnapinsReadme(int count)
    {
        var s = new StringBuilder();
        s.Append("# Snapins FOG générés par NTLike\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append(ScriptText.Int(count)).Append(" paquet(s) de snapin (type « Snapin Pack ») : un dossier et un fichier `.zip` par logiciel. ");
        s.Append("Le client FOG extrait le paquet puis lance `cmd.exe /c \"[FOG_SNAPIN_PATH]\\").Append(SnapinWrapperFileName).Append("\"`.\n\n");
        s.Append("## Création dans FOG\n\n");
        s.Append("- Interface : Snapins > Create New Snapin, modèle « Batch Script » en mode « Snapin Pack », fichier `.zip`, puis les valeurs `rw` (Snapin Run With) et `rwa` (Snapin Run With Argument) de `").Append(DeploymentLayout.SnapinManifestFileName).Append("`.\n");
        s.Append("- API : `POST /fog/api/v1/snapin/createwithfile` (formulaire multipart : champ `snapinfile` pour le `.zip`, champs `snapin`, `description`, `packtype`, `rw`, `rwa`, `timeout`). Le serveur calcule l'empreinte SHA-512 exigée par le client.\n\n");
        s.Append("Associez ensuite les snapins aux hôtes ou aux groupes (`POST /fog/api/v1/snapinassociation`). `successExitCodes` est indicatif : FOG enregistre le code de sortie tel quel.\n\n");
        s.Append("## Compte d'exécution\n\n");
        s.Append("Le client FOG exécute les snapins sous le compte SYSTEM. **N'y lancez jamais sysprep**, ni le script `").Append(DeploymentLayout.CaptureScriptFileName).Append("` du kit de capture. ").Append(SysprepAsSystemWarning).Append(" Lancez-les depuis la session d'un administrateur, dans une console élevée.\n");
        return s.ToString();
    }
}
