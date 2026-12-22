using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Wds;

/// <summary>Étapes WDS : génération des scripts, et import exécuté par NTLike (à placer après la publication du kit).</summary>
/// <param name="Steps">Écriture des scripts, fichiers de réponses et mode d'emploi.</param>
/// <param name="ImportSteps">Exécution des scripts (<see cref="WdsOptions.RunImport"/>), sinon vide.</param>
internal sealed record WdsArtifacts(IReadOnlyList<PlanStep> Steps, IReadOnlyList<PlanStep> ImportSteps);

/// <summary>
/// Artefacts Windows Deployment Services sous <c>{output}\WDS</c> : scripts Windows PowerShell 5.1 d'import de l'image
/// d'installation et de l'image de démarrage, publication facultative du fichier de réponses du client WDS (sans
/// identifiants, sauf dérogation), et mode d'emploi. Les scripts lisent et affichent <c>AllowHandsFreeFunctionality</c>
/// (CVE-2026-0386) ; seule la dérogation explicite du preset y ajoute, derrière <c>-Force</c>, l'écriture de la valeur 1.
/// </summary>
internal static partial class WdsPlanner
{
    /// <summary>Fichier de réponses associé à l'image d'installation (ImageUnattend.xml côté WDS).</summary>
    public const string ImageUnattendFileName = "NTLike-ImageUnattend.xml";

    /// <summary>Étapes WDS (aucune si l'intégration est désactivée ou si la configuration est invalide).</summary>
    public static WdsArtifacts CreateArtifacts(PlanContext context, NetworkKitInfo kit)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(kit);
        var wds = context.Preset.Deployment.Wds;
        if (!wds.Enabled)
        {
            return new WdsArtifacts([], []);
        }

        var common = Common(context, wds);
        if (common is null)
        {
            return new WdsArtifacts([], []);
        }

        var directory = DeploymentLayout.WdsDirectory(context.Layout);
        var actions = new List<PlanAction> { new CreateDirectoryAction(directory) { Description = "Dossier des scripts WDS" } };
        var scripts = new List<(string Path, string Arguments)>();
        var install = InstallImage(context, wds);
        if (install is not null && wds.ImportInstallImage)
        {
            var path = WinPath.Combine(directory, DeploymentLayout.WdsInstallImageScriptFileName);
            if (install.ExportFrom is { } source)
            {
                actions.Add(new DeletePathAction(install.ImagePath) { Description = "Export précédent" });
                actions.Add(DismCommand.Create(
                    context,
                    source.Format == InstallImageFormat.Swm
                        ? DismArgs.ExportImageFromSwm(source.Path, source.Path[..^WinPath.GetExtension(source.Path).Length] + "*.swm", install.FinalIndex, install.ImagePath)
                        : DismArgs.ExportImage(source.Path, install.FinalIndex, install.ImagePath, CompressionKind.Maximum),
                    "Export en .wim de l'édition importée dans WDS"));
            }

            if (install.Unattend is { } answer)
            {
                actions.Add(answer.ToAction(WinPath.Combine(directory, ImageUnattendFileName), "Fichier de réponses de l'image (specialize, oobeSystem)"));
            }

            actions.Add(Script(path, InstallScript(common, install), "Script d'import de l'image d'installation"));
            scripts.Add((path, " -Replace"));
        }

        var boot = wds.ImportBootImage ? BootImage(context, wds, kit) : null;
        if (boot is not null)
        {
            var path = WinPath.Combine(directory, DeploymentLayout.WdsBootImageScriptFileName);
            actions.Add(Script(path, BootScript(context, common, boot), "Script d'import de l'image de démarrage"));
            scripts.Add((path, " -Replace"));
        }

        if (wds.ConfigureClientUnattend && install is not null && ClientAnswerFile(context, wds, install) is { Content: { } client } clientAnswer)
        {
            var xml = WinPath.Combine(directory, DeploymentLayout.WdsClientUnattendFileName);
            var path = WinPath.Combine(directory, DeploymentLayout.WdsClientUnattendScriptFileName);
            actions.Add(new WriteTextFileAction(xml, client) { Sensitive = clientAnswer.MayContainSecrets, Description = "Fichier de réponses du client WDS (sélection de l'image)" });
            actions.Add(Script(path, ClientScript(common, xml, wds.IncludeBiosClients, wds.AllowHandsFreeOverride, clientAnswer.MayContainSecrets), "Script de publication du fichier de réponses du client WDS"));
            scripts.Add((path, string.Empty));
        }

        actions.Add(new WriteTextFileAction(WinPath.Combine(directory, DeploymentLayout.ReadmeFileName), Readme(context, wds, common, install, boot, kit))
        {
            Encoding = TextFileEncoding.Utf8Bom,
            Description = "Mode d'emploi des scripts WDS",
        });

        var steps = new List<PlanStep>
        {
            new()
            {
                Id = context.StepId("wds-scripts"),
                Title = "WDS : scripts d'import et mode d'emploi",
                Phase = PlanPhase.Artifacts,
                Actions = actions,
            },
        };

        var imports = new List<PlanStep>();
        if (wds.RunImport)
        {
            foreach (var (path, arguments) in scripts)
            {
                imports.Add(new PlanStep
                {
                    Id = context.StepId("wds-run"),
                    Title = "WDS : exécution de " + WinPath.GetFileName(path),
                    Phase = PlanPhase.Artifacts,
                    IsLongRunning = true,
                    OnFailure = FailurePolicy.Continue,
                    Actions =
                    [
                        new PowerShellAction("$ErrorActionPreference = 'Stop'\r\n& " + ScriptText.PsQuote(path) + arguments + "\r\n")
                        {
                            Description = "Exécution de " + WinPath.GetFileName(path),
                        },
                    ],
                });
            }
        }

        return new WdsArtifacts(steps, imports);
    }

    // ----- Paramètres communs -----

    /// <summary>Paramètres de connexion communs aux scripts.</summary>
    private sealed record CommonSettings(string ImageGroup, string? Server, bool UseRemoting, string StagingPath);

    /// <summary>Image d'installation à importer.</summary>
    private sealed record InstallSettings(string ImagePath, int SourceIndex, string? EditionName, string Name, string Description, string FileName, AnswerFile? Unattend, string? UnattendPath)
    {
        /// <summary>Index de l'édition dans l'image produite.</summary>
        public int FinalIndex { get; init; }

        /// <summary>Image .esd ou .swm dont l'édition est exportée vers <see cref="ImagePath"/> avant l'import.</summary>
        public FinalInstallImage? ExportFrom { get; init; }
    }

    /// <summary>Image de démarrage à importer.</summary>
    private sealed record BootSettings(string ImagePath, string Name, string Description, string FileName, string? BootFolder, IReadOnlyList<string> DefaultArchitectures, bool FromInstallMedia);

    private static CommonSettings? Common(PlanContext context, WdsOptions wds)
    {
        var failed = false;
        void Error(string code, string message, string path, string? detail = null)
        {
            failed = true;
            context.Report(IssueSeverity.Error, code, message, path, detail);
        }

        void Warning(string code, string message, string path, string? detail = null) => context.Report(IssueSeverity.Warning, code, message, path, detail);

        context.Report(
            IssueSeverity.Info,
            "NTL-WDS-001",
            "WDS est obsolète à partir de Windows Server 2028.",
            "Deployment.Wds",
            "KB5129631 ; depuis avril 2026 (CVE-2026-0386), WDS ne remet plus de fichier de réponses aux clients non authentifiés. WDS reste utilisable pour démarrer le kit réseau en PXE.");

        var group = wds.ImageGroup?.Trim() ?? string.Empty;
        if (!WdsName().IsMatch(group))
        {
            Error("NTL-WDS-010", $"Groupe d'images WDS non valide : « {wds.ImageGroup} ».", "Deployment.Wds.ImageGroup", "1 à 64 caractères, sans \\ / : * ? \" < > |.");
        }

        var server = string.IsNullOrWhiteSpace(wds.Server) ? null : wds.Server.Trim();
        if (server is not null && !HostName().IsMatch(server))
        {
            Error("NTL-WDS-010", $"Nom de serveur WDS non valide : « {server} ».", "Deployment.Wds.Server");
        }

        var remoting = server is not null && (wds.UseRemoting || wds.RunImport);
        if (wds.UseRemoting && server is null)
        {
            Warning("NTL-WDS-008", "PowerShell à distance sans serveur WDS indiqué : les scripts s'exécutent sur ce poste.", "Deployment.Wds.UseRemoting");
        }
        else if (server is not null && !wds.UseRemoting)
        {
            if (wds.RunImport)
            {
                Warning("NTL-WDS-007", $"L'import sur {server} passe par PowerShell à distance (WinRM).", "Deployment.Wds.UseRemoting", "WinRM doit être actif sur le serveur ; videz Server si ce poste est le serveur WDS.");
            }
            else
            {
                Warning("NTL-WDS-008", "Sans PowerShell à distance, lancez les scripts sur le serveur WDS lui-même.", "Deployment.Wds.UseRemoting");
            }
        }

        var staging = (wds.StagingPath ?? string.Empty).Trim();
        if (!LocalPath().IsMatch(staging))
        {
            Error("NTL-WDS-014", $"Dossier de transit WDS non valide : « {wds.StagingPath} ».", "Deployment.Wds.StagingPath", "Chemin local absolu du serveur, ex. C:\\NTLikeStaging.");
        }

        if (wds.AllowHandsFreeOverride)
        {
            if (wds.ConfigureClientUnattend)
            {
                Warning(
                    "NTL-WDS-002",
                    $"{DeploymentLayout.WdsClientUnattendScriptFileName} -Force réactive le mode mains libres du serveur (CVE-2026-0386).",
                    "Deployment.Wds.AllowHandsFreeOverride",
                    "À lancer à la main. Tout poste du réseau pourra ensuite lire les fichiers de réponses du client WDS, identifiants compris.");
            }
            else
            {
                Warning("NTL-WDS-003", "Le mode « mains libres » est sans effet sans fichier de réponses client.", "Deployment.Wds.AllowHandsFreeOverride");
            }
        }

        return failed ? null : new CommonSettings(group, server, remoting, staging);
    }

    private static InstallSettings? InstallImage(PlanContext context, WdsOptions wds)
    {
        var produced = ImagePlanner.DescribeFinalInstallImage(context);
        if (wds.InstallImageIndex is < 1)
        {
            context.Report(IssueSeverity.Error, "NTL-WDS-010", "Index d'image : 1 ou plus attendu.", "Deployment.Wds.InstallImageIndex");
            return null;
        }

        var index = InstallImageIndex(context, wds, produced);
        var name = string.IsNullOrWhiteSpace(wds.InstallImageName) ? context.Preset.Name : wds.InstallImageName.Trim();
        if (!WdsImageName().IsMatch(name))
        {
            context.Report(IssueSeverity.Error, "NTL-WDS-010", "Nom d'image WDS : 1 à 128 caractères, sans caractère de contrôle.", "Deployment.Wds.InstallImageName");
            return null;
        }

        var description = string.IsNullOrWhiteSpace(wds.InstallImageDescription) ? $"Image NTLike ({context.Preset.Name})" : wds.InstallImageDescription.Trim();
        var fileName = ScriptText.SafeFileName(name) + ".wim";
        AnswerFile? answer = null;
        string? answerPath = null;
        if (wds.ImportInstallImage && wds.AttachUnattend)
        {
            var unattend = context.Preset.Unattend;
            if (unattend.EmbedInImage)
            {
                context.Report(IssueSeverity.Info, "NTL-WDS-015", "Fichier de réponses déjà intégré à l'image : rien à associer dans WDS.", "Deployment.Wds.AttachUnattend");
            }
            else if (unattend.Enabled || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile))
            {
                var deployed = DeploymentSupport.DeployedEdition(context, index);
                var candidate = DeploymentSupport.CreateAnswerFile(context, UnattendScenario.ImageEmbedded, "NTL-WDS-016", includeContributions: true, deployed);
                if (candidate is { MayContainCredentials: true } && !wds.AttachUnattendSecrets)
                {
                    context.Report(
                        IssueSeverity.Warning,
                        "NTL-WDS-005",
                        "Fichier de réponses non associé dans WDS : il contient, ou peut contenir, des mots de passe.",
                        "Deployment.Wds.AttachUnattendSecrets",
                        "WDS le placerait sous REMINST, lisible par tout le domaine. L'associer malgré ses secrets reste possible ; sinon : fichier intégré à l'image, ou jonction et comptes par la post-installation.");
                }
                else if (candidate is not null)
                {
                    answer = candidate;
                    answerPath = WinPath.Combine(DeploymentLayout.WdsDirectory(context.Layout), ImageUnattendFileName);
                    if (candidate.MayContainCredentials)
                    {
                        context.Report(
                            IssueSeverity.Warning,
                            "NTL-WDS-005",
                            "WDS place le fichier de réponses et ses mots de passe sous REMINST, lisible par tout le domaine.",
                            "Deployment.Wds.AttachUnattendSecrets",
                            "Pour l'éviter : fichier intégré à l'image, ou jonction et comptes par la post-installation.");
                    }
                    else if (candidate.MayContainSecrets)
                    {
                        context.Report(
                            IssueSeverity.Warning,
                            "NTL-WDS-019",
                            "WDS place la clé de produit sous REMINST, lisible par tout le domaine.",
                            "Unattend.ProductKey",
                            "Une clé KMS cliente (GVLK), publique, ou l'activation après le déploiement l'évitent.");
                    }
                }
            }
            else
            {
                context.Report(IssueSeverity.Info, "NTL-WDS-015", "Aucun fichier de réponses à associer à l'image dans WDS.", "Deployment.Wds.AttachUnattend");
            }
        }

        var edition = produced.Editions.FirstOrDefault(e => e.FinalIndex == index)?.Name;
        if (!wds.ImportInstallImage || produced.Format == InstallImageFormat.Wim)
        {
            return new InstallSettings(produced.Path, index, edition, name, description, fileName, answer, answerPath) { FinalIndex = index };
        }

        // WDS n'importe que des .wim : l'édition d'une image .esd ou .swm est exportée à part.
        context.Report(IssueSeverity.Info, "NTL-WDS-009", $"L'édition importée dans WDS est d'abord exportée de {WinPath.GetFileName(produced.Path)} vers un .wim.", "Output");
        return new InstallSettings(WinPath.Combine(DeploymentLayout.WdsDirectory(context.Layout), fileName), 1, edition, name, description, fileName, answer, answerPath)
        {
            FinalIndex = index,
            ExportFrom = produced,
        };
    }

    /// <summary>Index importé, dans l'image produite : celui du preset, sinon celui de la première édition traitée.</summary>
    private static int InstallImageIndex(PlanContext context, WdsOptions wds, FinalInstallImage produced)
    {
        const string path = "Deployment.Wds.InstallImageIndex";
        if (wds.InstallImageIndex is { } requested)
        {
            if (wds.ImportInstallImage)
            {
                DeploymentSupport.CheckProducedIndex(context, produced, requested, "NTL-WDS-018", path);
            }

            return requested;
        }

        var processed = DeploymentSupport.ProcessedIndexes(context);
        var index = processed.Select(produced.FinalIndexOf).FirstOrDefault(i => i is not null) ?? 1;
        if (wds.ImportInstallImage && processed.Count > 1)
        {
            var editions = string.Join(", ", produced.Editions.Where(e => processed.Contains(e.SourceIndex)).Select(DeploymentSupport.Describe));
            context.Report(IssueSeverity.Info, "NTL-WDS-018", $"Seule l'édition d'index {index} est importée dans WDS.", path, $"Éditions traitées : {editions}. L'index de l'image dans WDS en choisit une autre.");
        }

        return index;
    }

    private static BootSettings? BootImage(PlanContext context, WdsOptions wds, NetworkKitInfo kit)
    {
        var architecture = kit.Enabled ? kit.Architecture : DeploymentSupport.Architecture(context);
        string? source;
        var fromMedia = false;
        if (!string.IsNullOrWhiteSpace(wds.BootImagePath))
        {
            source = DeploymentSupport.ExpandPath(context, wds.BootImagePath, "NTL-WDS-011", "Deployment.Wds.BootImagePath");
            if (source is null)
            {
                return null;
            }

            if (!string.Equals(WinPath.GetExtension(source), ".wim", StringComparison.OrdinalIgnoreCase))
            {
                context.Report(IssueSeverity.Error, "NTL-WDS-011", $"WDS n'importe qu'un .wim comme image de démarrage : {source}.", "Deployment.Wds.BootImagePath");
                return null;
            }

            if (context.Inputs.IsAvailable && !context.Inputs.FileExists(source))
            {
                context.Report(IssueSeverity.Error, "NTL-WDS-011", $"Image de démarrage WDS introuvable : {source}.", "Deployment.Wds.BootImagePath");
                return null;
            }
        }
        else if (kit.BuildsBootImage)
        {
            source = kit.BootImage;
            if (kit.Source == KitBuildSource.MediaBootImage)
            {
                context.Report(IssueSeverity.Warning, "NTL-WDS-006", "WDS refuse un WinPE tiré du boot.wim de Windows 11.", "Deployment.Network.KitImageSource", "Construisez le kit avec l'ADK.");
            }
        }
        else if (context.MediaRoot is not null)
        {
            source = WinPath.Combine(context.MediaRoot, "sources", "boot.wim");
            fromMedia = true;
            context.Report(IssueSeverity.Warning, "NTL-WDS-006", "WDS refuse le boot.wim de Windows 11 et de Windows Server postérieur à 2022.", "Deployment.Wds.BootImagePath", "Activez le kit de déploiement réseau (WinPE de l'ADK) ou indiquez une image de démarrage.");
        }
        else
        {
            context.Report(IssueSeverity.Warning, "NTL-WDS-011", "Aucune image de démarrage à importer dans WDS.", "Deployment.Wds.BootImagePath", "Activez le kit de déploiement réseau ou indiquez une image de démarrage.");
            return null;
        }

        var folder = architecture switch
        {
            ImageArchitecture.Arm64 => "arm64",
            ImageArchitecture.X86 => "x86",
            _ => "x64",
        };
        var name = string.IsNullOrWhiteSpace(wds.BootImageName) ? $"NTLike WinPE ({folder})" : wds.BootImageName.Trim();
        if (!WdsImageName().IsMatch(name))
        {
            context.Report(IssueSeverity.Error, "NTL-WDS-010", "Nom d'image de démarrage WDS : 1 à 128 caractères, sans caractère de contrôle.", "Deployment.Wds.BootImageName");
            return null;
        }

        var amd64 = folder == "x64";
        return new BootSettings(
            source,
            name,
            fromMedia ? "Programme d'installation de Windows (support)" : "Kit de déploiement réseau NTLike",
            "ntlike-winpe-" + folder + ".wim",
            amd64 ? "x64" : null,
            amd64 ? ["x64uefi"] : [],
            fromMedia);
    }

    /// <summary>
    /// Fichier de réponses du client WDS. Le compte et son mot de passe n'y sont écrits qu'avec
    /// <see cref="WdsOptions.AllowHandsFreeOverride"/> : sans elle, WDS ne remet pas le fichier et le client les demande.
    /// </summary>
    private static AnswerFile? ClientAnswerFile(PlanContext context, WdsOptions wds, InstallSettings install)
    {
        context.Report(
            IssueSeverity.Warning,
            "NTL-WDS-013",
            "Seul le programme d'installation (boot.wim d'un support) lit le fichier de réponses du client WDS.",
            "Deployment.Wds.ConfigureClientUnattend",
            "WDS bloque ce boot.wim pour Windows 11 ; le kit de déploiement réseau n'utilise pas ce fichier.");
        var given = !string.IsNullOrWhiteSpace(wds.ClientUsername) || DeploymentSupport.HasSecret(wds.ClientPassword);
        string? password = null;
        if (given && !wds.AllowHandsFreeOverride)
        {
            context.Report(
                IssueSeverity.Warning,
                "NTL-WDS-004",
                "Le client WDS demandera le compte : il n'est écrit qu'avec le mode « mains libres ».",
                "Deployment.Wds.ClientPassword",
                "Sans le mode mains libres (CVE-2026-0386), WDS ne remet pas ce fichier : le mot de passe y serait inutile.");
        }
        else if (given)
        {
            if (!DeploymentSupport.TryResolveSecret(context, wds.ClientPassword, "Mot de passe du compte WDS", "Deployment.Wds.ClientPassword", out password))
            {
                return null;
            }

            context.Report(
                IssueSeverity.Warning,
                "NTL-WDS-004",
                "Le mot de passe du compte WDS est lisible sans authentification par tout poste du réseau.",
                "Deployment.Wds.ClientPassword",
                "Il est écrit en clair dans le fichier de réponses du client WDS (CVE-2026-0386) : compte dédié, sans autre droit.");
        }
        else
        {
            context.Report(
                IssueSeverity.Info,
                "NTL-WDS-012",
                "Le client WDS demandera les identifiants à chaque démarrage.",
                "Deployment.Wds.ConfigureClientUnattend",
                "Depuis avril 2026, WDS ne remet le fichier de réponses que si AllowHandsFreeFunctionality vaut 1.");
        }

        var write = given && wds.AllowHandsFreeOverride;
        var settings = new WdsClientSettings
        {
            ImageGroup = wds.ImageGroup.Trim(),
            ImageName = install.Name,
            FileName = install.FileName,
            Domain = write ? wds.ClientDomain?.Trim() : null,
            Username = write ? wds.ClientUsername?.Trim() : null,
            Password = write ? password : null,
        };
        return DeploymentSupport.CreateAnswerFile(
            context,
            UnattendScenario.WdsClient,
            "NTL-WDS-017",
            includeContributions: false,
            DeploymentSupport.DeployedEdition(context, install.FinalIndex),
            settings);
    }

    // ----- Scripts -----

    private static WriteTextFileAction Script(string path, string content, string description) =>
        new(path, ScriptText.Crlf(content)) { Encoding = TextFileEncoding.Utf8Bom, Description = description };

    private static Dictionary<string, string> Values(CommonSettings common) => new()
    {
        ["HEADER"] = "# " + ScriptText.GeneratedHeader().ReplaceLineEndings("\n# "),
        ["CLIENT_COMMON"] = EmbeddedTemplates.ReadText("Deployment/Wds-ClientCommon.ps1").ReplaceLineEndings("\n").TrimEnd(),
        ["SERVER_COMMON"] = EmbeddedTemplates.ReadText("Deployment/Wds-ServerCommon.ps1").ReplaceLineEndings("\n").TrimEnd(),
        ["SERVER"] = ScriptText.PsQuote(common.Server ?? string.Empty),
        ["USE_REMOTING"] = ScriptText.PsBool(common.UseRemoting),
        ["STAGING_PATH"] = ScriptText.PsQuote(common.StagingPath),
    };

    private static string InstallScript(CommonSettings common, InstallSettings install)
    {
        var values = Values(common);
        values["IMAGE_PATH"] = ScriptText.PsQuote(install.ImagePath);
        values["SOURCE_INDEX"] = ScriptText.Int(install.SourceIndex);
        values["IMAGE_GROUP"] = ScriptText.PsQuote(common.ImageGroup);
        values["IMAGE_NAME"] = ScriptText.PsQuote(install.Name);
        values["DESCRIPTION"] = ScriptText.PsQuote(install.Description);
        values["FILE_NAME"] = ScriptText.PsQuote(install.FileName);
        values["UNATTEND_FILE"] = ScriptText.PsQuote(install.UnattendPath ?? string.Empty);
        return ScriptText.Render("Wds-ImportInstallImage.ps1", values);
    }

    private static string BootScript(PlanContext context, CommonSettings common, BootSettings boot)
    {
        var values = Values(common);
        values["IMAGE_PATH"] = ScriptText.PsQuote(boot.ImagePath);
        values["IMAGE_NAME"] = ScriptText.PsQuote(boot.Name);
        values["DESCRIPTION"] = ScriptText.PsQuote(boot.Description);
        values["FILE_NAME"] = ScriptText.PsQuote(boot.FileName);
        values["INCLUDE_BIOS"] = ScriptText.PsBool(context.Preset.Deployment.Wds.IncludeBiosClients);
        values["DEFAULT_ARCHITECTURES"] = string.Join(", ", boot.DefaultArchitectures.Select(ScriptText.PsQuote));
        values["BOOT_FOLDER"] = ScriptText.PsQuote(boot.BootFolder ?? string.Empty);
        values["FROM_INSTALL_MEDIA"] = ScriptText.PsBool(boot.FromInstallMedia);
        return ScriptText.Render("Wds-ImportBootImage.ps1", values);
    }

    /// <summary>Script de publication du fichier de réponses du client WDS ; la dérogation mains libres n'y figure que si elle est demandée.</summary>
    private static string ClientScript(CommonSettings common, string answerPath, bool includeBiosClients, bool handsFreeOverride, bool allowSecrets)
    {
        var values = Values(common);
        values["ANSWER_FILE"] = ScriptText.PsQuote(answerPath);
        values["FILE_NAME"] = ScriptText.PsQuote(DeploymentLayout.WdsClientUnattendFileName);
        values["INCLUDE_BIOS"] = ScriptText.PsBool(includeBiosClients);
        values["ALLOW_SECRETS"] = ScriptText.PsBool(allowSecrets);
        if (handsFreeOverride)
        {
            values["HANDSFREE_HELP"] =
                "\n\n.PARAMETER Force\n"
                + "    Dérogation demandée par le preset (AllowHandsFreeOverride) : écrit AllowHandsFreeFunctionality = 1 et redémarre\n"
                + "    WDSServer. NON RECOMMANDÉ (CVE-2026-0386) : tout poste du réseau pourra lire les fichiers de réponses du client WDS.";
            values["FORCE_PARAM"] = ",\n    [switch]$Force";
            values["ENABLE_HANDSFREE"] = "[bool]$Force";
            values["HANDSFREE_OVERRIDE"] = EmbeddedTemplates.ReadText("Deployment/Wds-HandsFreeOverride.ps1").ReplaceLineEndings("\n").TrimEnd();
        }
        else
        {
            values["HANDSFREE_HELP"] = " Il ne modifie jamais cette valeur.";
            values["FORCE_PARAM"] = string.Empty;
            values["ENABLE_HANDSFREE"] = "$false";
            values["HANDSFREE_OVERRIDE"] = string.Empty;
        }

        return ScriptText.Render("Wds-ClientUnattend.ps1", values);
    }

    // ----- Mode d'emploi -----

    private static string Readme(PlanContext context, WdsOptions wds, CommonSettings common, InstallSettings? install, BootSettings? boot, NetworkKitInfo kit)
    {
        var s = new StringBuilder();
        s.Append("# Windows Deployment Services — ").Append(context.Preset.Name).Append("\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append("Scripts Windows PowerShell 5.1, à lancer en administrateur ");
        s.Append(common.UseRemoting ? "depuis ce poste (PowerShell à distance vers `" + common.Server + "`, WinRM)" : "sur le serveur WDS");
        s.Append(". Les fichiers sont d'abord copiés dans `").Append(common.StagingPath).Append("` sur le serveur : les cmdlets WDS résolvent les chemins sur le serveur, et un partage n'y est pas accessible en PowerShell à distance (double saut d'authentification).\n\n");

        s.Append("## Sécurité : CVE-2026-0386 et mode « mains libres »\n\n");
        s.Append("- Un attaquant du réseau local pouvait récupérer sans authentification les fichiers de réponses servis aux clients WDS, identifiants compris. Depuis les mises à jour du 14 avril 2026 (KB5074952), WDS ne les remet plus aux clients non authentifiés.\n");
        s.Append("- La valeur `HKLM\\SYSTEM\\CurrentControlSet\\Services\\WdsServer\\Providers\\WdsImgSrv\\Unattend\\AllowHandsFreeFunctionality` (REG_DWORD) vaut 0 (sûr), 1 (non sûr) ou est absente (bloqué sur un serveur à jour). Chaque script la lit et l'affiche.\n");
        s.Append(wds.AllowHandsFreeOverride && wds.ConfigureClientUnattend
            ? "- **Dérogation demandée par le preset** : `" + DeploymentLayout.WdsClientUnattendScriptFileName + " -Force` écrit la valeur 1 et redémarre WDSServer. NTLike ne passe jamais `-Force` lui-même. Réservez ce mode à un réseau isolé et remettez la valeur à 0 ensuite.\n"
            : "- Aucun script ne modifie cette valeur.\n");
        s.Append("- Le partage REMINST est lisible par tout utilisateur du domaine : ").Append(install?.Unattend is { MayContainSecrets: true }
            ? "le fichier de réponses associé à l'image " + install.Unattend.SecretsClause + ".\n"
            : "l'image et les fichiers qui y sont placés ne doivent contenir aucun mot de passe.\n");
        if (wds is { ConfigureClientUnattend: true, AllowHandsFreeOverride: true } && (!string.IsNullOrWhiteSpace(wds.ClientUsername) || DeploymentSupport.HasSecret(wds.ClientPassword)))
        {
            s.Append("- **Le fichier de réponses du client WDS contient le compte de déploiement en clair** : compte dédié, sans autre droit.\n");
        }

        s.Append('\n');

        s.Append("## Scripts\n\n");
        if (install is not null && wds.ImportInstallImage)
        {
            s.Append("### ").Append(DeploymentLayout.WdsInstallImageScriptFileName).Append("\n\n");
            s.Append("Importe `").Append(install.ImagePath).Append("` (index ").Append(ScriptText.Int(install.SourceIndex))
                .Append(install.EditionName is { } edition ? ", édition « " + edition + " »" : string.Empty).Append(") dans le groupe « ")
                .Append(common.ImageGroup).Append(" » sous le nom « ").Append(install.Name).Append(" » (`").Append(install.FileName).Append("`). ");
            if (install.ExportFrom is { } source)
            {
                s.Append("Cette image est exportée de `").Append(source.Path).Append("` (index ").Append(ScriptText.Int(install.FinalIndex)).Append(") par la construction : `dism /Export-Image`. ");
            }

            s.Append("Le paramètre `-ImageName` d'Import-WdsInstallImage reçoit le NAME de l'index, lu dans les métadonnées du WIM (et non son DISPLAYNAME). ");
            s.Append(install.UnattendPath is null ? "Aucun fichier de réponses n'est associé. " : "Le fichier `" + ImageUnattendFileName + "` est associé à l'image (ImageUnattend.xml). ");
            s.Append("`-Replace` remplace l'image existante de même nom de fichier ; `-ImagePath` accepte un chemin UNC.\n\n");
        }

        if (boot is not null)
        {
            s.Append("### ").Append(DeploymentLayout.WdsBootImageScriptFileName).Append("\n\n");
            s.Append("Importe `").Append(boot.ImagePath).Append("` comme image de démarrage « ").Append(boot.Name).Append(" » (`").Append(boot.FileName).Append("`). ");
            s.Append("`-SetAsDefault` la désigne comme image par défaut des clients UEFI x64").Append(wds.IncludeBiosClients ? " et BIOS x64" : string.Empty).Append(" (`wdsutil /Set-Server /BootImage`).\n\n");
            if (boot.FromInstallMedia)
            {
                s.Append("**Attention** : il s'agit du boot.wim du support Windows ; WDS bloque ce scénario pour Windows 11 et Windows Server postérieur à 2022.\n\n");
            }
        }

        if (wds.ConfigureClientUnattend && install is not null)
        {
            s.Append("### ").Append(DeploymentLayout.WdsClientUnattendScriptFileName).Append("\n\n");
            s.Append("Copie `").Append(DeploymentLayout.WdsClientUnattendFileName).Append("` dans `RemoteInstall\\WdsClientUnattend` et l'associe aux clients UEFI x64 (`wdsutil /Set-Server /WdsUnattend /Policy:Enabled`). ");
            s.Append("Ce fichier sélectionne l'image. Il n'est lu que par le client WDS du programme d'installation, que WDS bloque pour Windows 11.\n\n");
        }

        s.Append("## Flux recommandé\n\n");
        s.Append("1. WDS sert le démarrage PXE et le WinPE du kit de déploiement réseau (`").Append(DeploymentLayout.WdsBootImageScriptFileName).Append(" -SetAsDefault`).\n");
        s.Append("2. Le kit se connecte au partage avec un compte en lecture seule et applique l'image (voir le dossier `NetworkKit`), sans fichier de réponses du client WDS.\n");
        s.Append("3. Jonction au domaine et comptes : fichier de réponses intégré à l'image ou post-installation, plutôt que sous REMINST.\n\n");
        if (!kit.Enabled)
        {
            s.Append("Le kit de déploiement réseau n'est pas activé dans ce preset (Deployment.Network).\n\n");
        }

        s.Append("## Diagnostic\n\n");
        s.Append("- Journal `Microsoft-Windows-Deployment-Services-Diagnostics/Debug` (à activer dans l'Observateur d'événements) : messages « Unattend file request was made over an insecure connection ».\n");
        s.Append("- `wdsutil /Get-Server /Show:Config` : configuration du serveur.\n");
        s.Append("- WDS est obsolète à partir de Windows Server 2028 (KB5129631) : prévoyez un démarrage PXE ou iPXE (FOG) du kit réseau.\n");
        return s.ToString();
    }

    [GeneratedRegex(@"^[^\\/:*?""<>|\p{Cc}]{1,64}$", RegexOptions.CultureInvariant)]
    internal static partial Regex WdsName();

    [GeneratedRegex(@"^[^\p{Cc}]{1,128}$", RegexOptions.CultureInvariant)]
    internal static partial Regex WdsImageName();

    [GeneratedRegex(@"^[A-Za-z0-9_]([A-Za-z0-9._-]{0,252}[A-Za-z0-9_])?$", RegexOptions.CultureInvariant)]
    internal static partial Regex HostName();

    [GeneratedRegex(@"^[A-Za-z]:\\[^""*?<>|\p{Cc}]*$", RegexOptions.CultureInvariant)]
    internal static partial Regex LocalPath();
}
