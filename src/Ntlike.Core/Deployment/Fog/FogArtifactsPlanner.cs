using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Domain;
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
            steps.AddRange(FogSnapinPlanner.CreateArtifacts(context));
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
        _ = FogCertificatePinning.TryNormalizeFingerprint(fog.CaFingerprint, out var fingerprint);
        var authority = AuthorityFile(context, fog, fingerprint is not null);
        var script = ScriptText.Render("Fog-PrepareCapture.ps1", new Dictionary<string, string>
        {
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["FOG_SERVER"] = ScriptText.PsQuote(server?.ServerUrl ?? fog.ServerUrl),
            ["FOG_IMAGE"] = ScriptText.PsQuote(imageName),
            ["ALLOW_HTTP"] = ScriptText.PsBool(fog.AllowInsecureHttp),
            ["CA_FINGERPRINT"] = ScriptText.PsQuote(fingerprint),
            ["CA_FILE"] = ScriptText.PsQuote(authority is null ? null : DeploymentLayout.FogAuthorityFileName),
            ["IGNORE_CERTIFICATE"] = ScriptText.PsBool(fog.IgnoreCertificateErrors),
            ["SERVER_CERTIFICATE"] = ServerCertificateFunctions(),
            ["PRESET_NAME"] = ScriptText.PsQuote(context.Preset.Name),
            ["DELAY_CLIENT"] = ScriptText.PsBool(fog.DelayClientUntilSetupComplete),
            ["ANSWER_SENSITIVE"] = ScriptText.PsBool(answer.MayContainSecrets),
            ["CLEAN_ANSWER_FILES"] = ScriptText.PsBool(context.Preset.PostSetup.CleanupAnswerFiles),
            ["CLONE_SCRIPT"] = ScriptText.PsQuote(DeploymentLayout.CloneScriptFileName),
            ["MODEL_DRIVERS"] = ScriptText.PsQuote(FogModelDriversPlanner.IsRequested(fog) ? FogDriverKit.CallLine : null),
            ["DEVICE_PATH"] = FogModelDriversPlanner.DevicePath,
            ["SYSPREP_FILE"] = ScriptText.PsQuote(DeploymentLayout.SysprepAnswerFileName),
        });

        if (answer.MayContainSecrets)
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-021", $"Le fichier de réponses du kit de capture {answer.SecretsClause} : protégez ce kit.", "Unattend");
        }

        PlanAction[] authorityCopy = authority is null
            ? []
            : [new CopyAction(authority, WinPath.Combine(directory, DeploymentLayout.FogAuthorityFileName)) { Recurse = false, Description = "Certificat de l'autorité de FOG" }];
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
                new WriteTextFileAction(
                    WinPath.Combine(directory, DeploymentLayout.CloneScriptFileName),
                    PostSetupScriptGenerator.CloneScript(context.Preset.Name, context.Timestamp, context.Preset.PostSetup.LogDirectory, context.Preset.PostSetup.CleanupAnswerFiles))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Script des postes déployés, copié dans l'image avant la capture",
                },
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.FogImageDefinitionFileName), definition.ToJsonString() + "\n")
                {
                    Description = "Définition de l'image FOG (POST /fog/api/v1/image)",
                },
                .. authorityCopy,
                new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.ReadmeFileName), CaptureReadme(context, fog, imageName, definition.OsId, answer))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi du kit de capture",
                },
            ],
        };
    }

    /// <summary>Fonctions PowerShell qui contrôlent le serveur FOG d'après son autorité.</summary>
    internal static string ServerCertificateFunctions() => ScriptText.Render("Fog-ServerCertificate.ps1", new Dictionary<string, string>()).TrimEnd();

    /// <summary>Certificat de l'autorité donné par le preset ; null s'il n'y en a pas ou s'il manque.</summary>
    private static string? AuthorityFile(PlanContext context, FogOptions fog, bool hasFingerprint)
    {
        if (string.IsNullOrWhiteSpace(fog.CaCertificatePath))
        {
            return null;
        }

        var path = WinPath.Normalize(context.ExpandTokens(fog.CaCertificatePath.Trim()));
        if (!context.Inputs.IsAvailable || context.Inputs.FileExists(path))
        {
            return path;
        }

        // Avec l'empreinte, le script lit l'autorité publiée par le serveur.
        if (!hasFingerprint && !context.Issues.Any(i => i.Code == "NTL-FOG-009"))
        {
            DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-009", $"Certificat de l'autorité de FOG introuvable : {path}.", "Deployment.Fog.CaCertificatePath");
        }

        return null;
    }

    private static string CaptureReadme(PlanContext context, FogOptions fog, string imageName, int? osId, AnswerFile answer)
    {
        var preset = context.Preset;
        var s = new StringBuilder();
        s.Append("# Kit de capture FOG — ").Append(preset.Name).Append("\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("1. Déployez l'image sur une machine de référence enregistrée dans FOG, puis personnalisez-la.\n");
        s.Append("2. Copiez ce dossier sur une clé USB ou un partage, **pas sur le disque capturé**.\n");
        s.Append("3. Dans une console PowerShell d'administrateur : `powershell.exe -ExecutionPolicy Bypass -File .\\").Append(DeploymentLayout.CaptureScriptFileName)
            .Append(" -CreateCaptureTask`. Sans `-CreateCaptureTask`, créez la tâche dans FOG.\n");
        s.Append("4. La machine s'arrête (`-Reboot` pour redémarrer) : démarrez-la par le réseau ; FOG capture l'image « ").Append(imageName).Append(" ».\n\n");
        s.Append("**Jamais depuis un snapin FOG, une tâche SYSTEM ou `SetupComplete.cmd`** : sysprep n'est pas pris en charge sous le compte système.\n\n");
        s.Append("Échec de sysprep : `%WINDIR%\\System32\\Sysprep\\Panther\\setupact.log`.\n\n");

        s.Append("## Postes déployés\n\n");
        if (osId == FogOperatingSystems.Other)
        {
            s.Append("- **Ce preset demande le système 99** : FOG n'écrira aucun nom de poste et refusera une image redimensionnable ; choisissez-en un autre sur la page « FOG ».\n");
        }

        s.Append(ComputerNamePrompt.IsAsked(preset.Unattend)
            ? "- Nom du poste : demandé à l'écran sur chaque poste ; le client FOG donne ensuite celui de l'hôte.\n"
            : "- Nom du poste : écrit par FOG avant le premier démarrage si `FOG_CHANGE_HOSTNAME_EARLY` est actif, sinon par le client FOG.\n");
        if (preset.Unattend is { Enabled: true, ComputerNameMode: ComputerNameMode.Pattern } && preset.PostSetup.DeletePayloadWhenDone)
        {
            s.Append("- Le modèle de nom du preset n'est appliqué qu'à la machine de référence.\n");
        }

        if (DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain).Mode == DomainJoinMode.PostSetup)
        {
            s.Append("- **Jonction au domaine : les postes déployés ne seront pas joints** par la post-installation ; choisissez le client FOG ou le fichier de réponses.\n");
        }

        s.Append(preset.PostSetup.DeletePayloadWhenDone
            ? "- La post-installation n'est pas exécutée de nouveau, sauf à la première ouverture de session de chaque utilisateur.\n"
            : "- La post-installation est exécutée de nouveau sur chaque poste ; sinon, supprimez `" + PostSetupPaths.ScriptOnTarget(PostSetupPaths.PostSetupScriptName) + "` de la machine de référence.\n");
        if (fog.DelayClientUntilSetupComplete)
        {
            s.Append("- Le client FOG est désactivé avant sysprep, puis réactivé par `SetupComplete.cmd`, ou par une tâche planifiée avec une clé OEM.\n");
        }

        s.Append("\n## Fichier de réponses\n\n");
        if (answer.MayContainSecrets)
        {
            s.Append("- Il ").Append(answer.SecretsClause).Append(" : protégez ce kit.\n");
        }

        s.Append(preset.PostSetup.CleanupAnswerFiles
            ? "- Sur chaque poste, ses mots de passe sont effacés à la fin de l'installation et ses copies supprimées, au plus tard après la première ouverture de session ; ce qui reste est dans `CloneSetup.log`. Rien de tel avec `-SkipSysprep`.\n"
            : "- La copie que Windows garde dans `%WINDIR%\\Panther` reste sur chaque poste.\n");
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
}
