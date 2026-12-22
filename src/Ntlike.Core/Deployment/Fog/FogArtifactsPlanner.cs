using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Files;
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
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-001", $"Adresse du serveur FOG invalide : « {fog.ServerUrl} » ; le kit de capture demandera -FogServer.", "Deployment.Fog.ServerUrl");
        }
        var definition = FogImageDefinition.FromOptions(fog, context.Preset.Name, DeploymentSupport.Build(context), DeploymentSupport.IsServer(context));
        foreach (var error in definition.ValidateForCreate())
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-019", $"Définition de l'image FOG : {error}", "Deployment.Fog.ImageName");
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
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-021", $"Le fichier de réponses du kit de capture {answer.SecretsClause} : protégez ce kit.", "Unattend");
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

    private static string CaptureReadme(PlanContext context, FogOptions fog, string imageName, int? osId, AnswerFile answer)
    {
        var preset = context.Preset;
        var s = new StringBuilder();
        s.Append("# Kit de capture FOG — ").Append(preset.Name).Append("\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("1. Déployez l'image sur une machine de référence enregistrée dans FOG, puis personnalisez-la.\n");
        s.Append("2. Copiez ce dossier sur une clé USB ou un partage, **pas sur le disque capturé**.\n");
        s.Append("3. Dans une console PowerShell d'administrateur : `powershell.exe -ExecutionPolicy Bypass -File .\\").Append(DeploymentLayout.CaptureScriptFileName).Append(" -CreateCaptureTask`. ");
        s.Append("Le jeton d'API de FOG est demandé, ou lu dans `NTLIKE_FOG_TOKEN`. Sans `-CreateCaptureTask`, créez la tâche dans FOG.\n");
        s.Append("4. La machine s'arrête (`-Reboot` pour redémarrer) : démarrez-la par le réseau ; FOG capture l'image « ").Append(imageName).Append(" ».\n\n");
        s.Append("**Ne lancez jamais ce script, ni sysprep, depuis un snapin FOG, une tâche planifiée SYSTEM ou `SetupComplete.cmd`** : ");
        s.Append("sous le compte système, sysprep laisse des applications non inscrites sur Windows 11 24H2 et 25H2 et sur Windows Server 2025.\n\n");
        s.Append("| Fichier | Contenu |\n|---|---|\n");
        s.Append("| `").Append(DeploymentLayout.CaptureScriptFileName).Append("` | Prépare la machine puis lance sysprep |\n");
        s.Append("| `").Append(DeploymentLayout.SysprepAnswerFileName).Append("` | Réponses de `sysprep /generalize /oobe /shutdown /unattend:` |\n");
        s.Append("| `").Append(DeploymentLayout.FogImageDefinitionFileName).Append("` | Définition de l'image, créée par le script si elle manque |\n\n");

        s.Append("## Postes déployés\n\n");
        if (osId == FogOperatingSystems.Other)
        {
            s.Append("- **Ce preset demande le système 99** : FOG n'écrira aucun nom de poste et refusera une image redimensionnable ; corrigez `deployment.fog.osId`.\n");
        }

        s.Append("- FOG écrit le nom de l'hôte avant le premier démarrage si `FOG_CHANGE_HOSTNAME_EARLY` est actif ; sinon, le client FOG renomme le poste.\n");
        if (preset.Unattend is { Enabled: true, ComputerNameMode: ComputerNameMode.Pattern } && preset.PostSetup.DeletePayloadWhenDone)
        {
            s.Append("- Le modèle de nom du preset n'est appliqué qu'à la machine de référence.\n");
        }

        if (preset.Domain.Mode == DomainJoinMode.PostSetup)
        {
            s.Append("- **Jonction au domaine : les postes déployés ne seront pas joints** (`domain.mode` = `postSetup`) ; utilisez `fogClient` ou `unattend`.\n");
        }

        s.Append(preset.PostSetup.DeletePayloadWhenDone
            ? "- La post-installation fait partie de l'image : elle n'est pas exécutée de nouveau, sauf la phase `everyUserFirstLogon`.\n"
            : "- La post-installation sera exécutée de nouveau sur chaque poste ; pour l'éviter, supprimez `" + PostSetupPaths.ScriptOnTarget(PostSetupPaths.PostSetupScriptName) + "` de la machine de référence.\n");
        if (fog.DelayClientUntilSetupComplete)
        {
            s.Append("- Le client FOG est désactivé avant sysprep, puis réactivé par `SetupComplete.cmd` ; Windows n'exécute pas ce fichier avec une clé OEM.\n");
        }

        s.Append("\n## Fichier de réponses\n\n");
        if (answer.MayContainSecrets)
        {
            s.Append("- Il ").Append(answer.SecretsClause).Append(", en clair ou simplement encodés : protégez ce kit.\n");
        }

        s.Append(preset.PostSetup.CleanupAnswerFiles
            ? "- La copie que Windows garde dans `%WINDIR%\\Panther` est supprimée par `SetupComplete.cmd` ; avec une clé OEM ou `-SkipSysprep`, supprimez-la vous-même.\n"
            : "- La copie que Windows garde dans `%WINDIR%\\Panther` reste sur chaque poste (`postSetup.cleanupAnswerFiles` désactivé).\n");
        s.Append("\nÉchec de sysprep : voir `%WINDIR%\\System32\\Sysprep\\Panther\\setupact.log`.\n");
        return s.ToString();
    }

    // ----- Menu iPXE -----

    private static PlanStep? IpxeMenu(PlanContext context, FogOptions fog, NetworkKitInfo kit)
    {
        var baseUrl = string.IsNullOrWhiteSpace(fog.IpxeFilesBaseUrl) ? null : fog.IpxeFilesBaseUrl.Trim();
        if (baseUrl is not null && !FogIpxe.IsValidBaseUrl(baseUrl))
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Error, "NTL-FOG-016", $"Adresse du kit pour iPXE invalide : « {baseUrl} » (URL http(s) sans espace, ou ${{…}}).", "Deployment.Fog.IpxeFilesBaseUrl");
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
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-018", "Libellé du menu iPXE : la console iPXE affiche mal les caractères accentués.", "Deployment.Fog.IpxeMenuDescription");
        }

        if (kit.Enabled && kit.Architecture == ImageArchitecture.Arm64)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-029", "WinPE du kit en ARM64 : son démarrage par FOG n'est pas vérifié, préférez l'ISO ou une clé USB.", "Deployment.Fog.GenerateIpxeMenu");
        }

        if (!kit.Enabled)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-022", "Entrée iPXE sans kit de déploiement réseau : fournissez vous-même BCD, boot.sdi et boot.wim.", "Deployment.Fog.GenerateIpxeMenu");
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
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.ReadmeFileName), IpxeReadme(definition, baseUrl, kit))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi de l'entrée de menu iPXE",
                },
            ],
        };
    }

    private static string IpxeReadme(FogPxeMenuEntryDefinition definition, string? baseUrl, NetworkKitInfo kit)
    {
        var s = new StringBuilder();
        s.Append("# Kit réseau dans le menu PXE de FOG\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("La publication (`deployment.fog.publish.uploadWinPE`) fait tout cela par le réseau.\n\n");
        s.Append("| Fichier servi | Source |\n|---|---|\n");
        foreach (var (file, _) in FogIpxe.HostedFiles)
        {
            s.Append("| `").Append(file).Append("` | ");
            s.Append(kit.Enabled ? "`" + kit.HostedFileSource(file) + "`" : "votre WinPE").Append(" |\n");
        }

        s.Append("\nwimboot refuse un boot.wim compressé en `recovery`.\n\n");
        s.Append("## Média WinPE de FOG\n\n");
        s.Append("1. Imaging > Boot > WinPE Boot Media : envoyez `BCD`, `boot.sdi` et `boot.wim`.\n");
        s.Append("2. Créez l'entrée de menu `").Append(definition.Name).Append("` avec ce média.\n\n");
        s.Append("## Serveur web\n\n");
        s.Append("1. Copiez les fichiers dans le dossier servi à l'adresse `").Append(baseUrl ?? FogIpxe.DefaultFilesBaseUrl).Append('`');
        if (baseUrl is null)
        {
            s.Append(" (`ntlike` sous la racine web de FOG)");
        }

        s.Append(".\n");
        s.Append("2. Créez l'entrée de menu `").Append(definition.Name).Append("` avec les paramètres de `").Append(DeploymentLayout.IpxeScriptFileName);
        s.Append("`, ou envoyez `").Append(DeploymentLayout.PxeMenuEntryFileName).Append("` à `POST /fog/api/v1/pxemenuoptions`.\n");
        return s.ToString();
    }

    // ----- Snapins -----

    /// <summary>Signale un logiciel qui ne peut pas devenir un snapin.</summary>
    internal static void ReportRefusedSnapin(PlanContext context, SoftwareItem item, string reason) =>
        DeploymentSupport.IssueOnce(context, IssueSeverity.Info, "NTL-FOG-020", $"Pas de snapin pour {ShortText.Quote(item.Name, 30)} : {reason}.", "PostSetup.Software");

    private static IEnumerable<PlanStep> Snapins(PlanContext context, FogOptions fog)
    {
        var root = DeploymentLayout.FogSnapinsDirectory(context.Layout);
        var packages = FogSnapinPackage.List(
            context.Preset,
            source => DeploymentSupport.ExpandPath(context, source, "NTL-FOG-025", "PostSetup.Software"),
            (item, reason) => ReportRefusedSnapin(context, item, reason));
        if (packages.Count == 0)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-023", "Aucun logiciel de la post-installation ne peut devenir un snapin FOG.", "Deployment.Fog.GenerateSnapins");
            return [];
        }

        if (!fog.InstallClient)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Info, "NTL-FOG-024", "Les snapins sont exécutés par le client FOG, dont l'installation n'est pas demandée.", "Deployment.Fog.InstallClient");
        }

        var steps = packages.Select(p => SnapinStep(context, p, root)).ToList();
        var manifest = new JsonArray(packages.Select(p => (JsonNode)ManifestEntry(context, p)).ToArray());
        steps.Add(new PlanStep
        {
            Id = context.StepId("fog-snapins-manifest"),
            Title = "FOG : manifeste des snapins",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new WriteTextFileAction(WinPath.Combine(root, DeploymentLayout.SnapinManifestFileName), manifest.ToJsonString(new JsonSerializerOptions(FogJson.Options) { WriteIndented = true }) + "\n")
                {
                    Description = "Champs du formulaire snapin/createwithfile pour chaque paquet",
                },
                new WriteTextFileAction(WinPath.Combine(root, DeploymentLayout.ReadmeFileName), SnapinsReadme())
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi des snapins",
                },
            ],
        });
        return steps;
    }

    /// <summary>Description donnée aux objets que NTLike crée dans FOG.</summary>
    internal static string GeneratedDescription(Preset preset) => $"Généré par NTLike ({preset.Name})";

    /// <summary>Champs du formulaire de création ; <c>name</c> et <c>file</c> y sont <c>snapin</c> et <c>snapinfile</c>.</summary>
    private static JsonObject ManifestEntry(PlanContext context, FogSnapinPackage package)
    {
        var upload = package.ToUpload(GeneratedDescription(context.Preset));
        return new JsonObject
        {
            ["name"] = upload.Name,
            ["description"] = upload.Description,
            ["file"] = package.ZipFileName,
            ["packtype"] = 1,
            ["rw"] = upload.RunWith,
            ["rwa"] = upload.RunWithArgs,
            ["timeout"] = upload.TimeoutSeconds,
            ["isEnabled"] = 1,
            ["toReplicate"] = 1,
            ["os"] = upload.OperatingSystem,
            ["returnCodes"] = upload.ReturnCodes,
        };
    }

    private static PlanStep SnapinStep(PlanContext context, FogSnapinPackage package, string root)
    {
        var item = package.Software;
        var directory = WinPath.Combine(root, package.FolderName);
        var actions = new List<PlanAction> { new CreateDirectoryAction(directory) { Description = $"Dossier du snapin « {item.Name} »" } };
        if (package.Source is { } source)
        {
            if (item.CopyWholeFolder && WinPath.GetDirectoryName(source) is { } folder)
            {
                actions.Add(new CopyAction(folder, directory) { Description = $"Copie du dossier d'installation de « {item.Name} »" });
            }
            else
            {
                actions.Add(new CopyAction(source, WinPath.Combine(directory, package.FileName!)) { Recurse = false, Description = $"Copie de {package.FileName}" });
            }

            if (context.Inputs.IsAvailable && !context.Inputs.FileExists(source))
            {
                DeploymentSupport.IssueOnce(context, IssueSeverity.Error, "NTL-FOG-025", $"Fichier du snapin {ShortText.Quote(item.Name, 30)} introuvable : {ShortText.Path(source)}", "PostSetup.Software");
            }
        }

        var wrapper = WinPath.Combine(directory, FogSnapinPackage.WrapperFileName);
        actions.Add(new WriteTextFileAction(wrapper, package.Wrapper)
        {
            Encoding = TextFileEncoding.Ascii,
            Description = "Script d'installation du snapin",
        });
        actions.Add(new PowerShellAction(SnapinZipScript(directory, WinPath.Combine(root, package.ZipFileName), wrapper))
        {
            Description = $"Paquet zip du snapin « {item.Name} »",
        });
        return new PlanStep
        {
            Id = context.StepId("fog-snapin"),
            Title = $"FOG : snapin « {item.Name} »",
            Phase = PlanPhase.Artifacts,
            OnFailure = FailurePolicy.Continue,
            Actions = actions,
        };
    }

    /// <summary>
    /// Script PowerShell 5.1 qui crée le paquet zip du snapin (contenu du dossier, fichiers cachés compris). Chemins
    /// littéraux : <c>Compress-Archive -Path</c> interpréterait les crochets comme des caractères génériques. La date du script
    /// généré est fixe : le même contenu donne le même paquet.
    /// </summary>
    internal static string SnapinZipScript(string directory, string zip, string wrapper)
    {
        var q = ScriptText.PsQuote;
        return "$ErrorActionPreference = 'Stop'\r\n"
            + "Add-Type -AssemblyName System.IO.Compression.FileSystem\r\n"
            + "$ntlZip = " + q(zip) + "\r\n"
            + "if (Test-Path -LiteralPath $ntlZip) { Remove-Item -LiteralPath $ntlZip -Force }\r\n"
            + "(Get-Item -LiteralPath " + q(wrapper) + ").LastWriteTime = [DateTime]'2020-01-01'\r\n"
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

    private static string SnapinsReadme()
    {
        var s = new StringBuilder();
        s.Append("# Snapins FOG\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("`").Append(DeploymentLayout.SnapinManifestFileName).Append("` donne les champs de chaque paquet.\n\n");
        s.Append("- Envoi automatique : `ntlike fog publish` ou `deployment.fog.publish.uploadSnapins`.\n");
        s.Append("- API : `POST /fog/api/v1/snapin/createwithfile` (formulaire multipart : `name` y devient `snapin`, `file` devient `snapinfile`). Sans `isEnabled`, le snapin est créé désactivé.\n");
        s.Append("- Interface web : Snapins > Create New Snapin, type « Snapin Pack ».\n\n");
        s.Append("Un snapin s'exécute sous le compte SYSTEM : n'y lancez pas sysprep, ni `").Append(DeploymentLayout.CaptureScriptFileName).Append("`.\n");
        return s.ToString();
    }
}
