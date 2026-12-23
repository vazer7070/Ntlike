using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Snapins FOG des logiciels de la post-installation : un paquet zip chacun, sous <c>{output}\FOG\Snapins</c>.</summary>
internal static class FogSnapinPlanner
{
    private static readonly JsonSerializerOptions ManifestJson = new(FogJson.Options) { WriteIndented = true };

    /// <summary>Paquets, fiche de chacun et mode d'emploi.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        var packages = Packages(context, "Deployment.Fog.GenerateSnapins");
        if (packages.Count == 0)
        {
            return [];
        }

        var root = DeploymentLayout.FogSnapinsDirectory(context.Layout);
        var steps = Downloads(context, packages, PlanPhase.Artifacts).Concat(packages.Select(p => PackStep(context, p, root))).ToList();
        var manifest = new JsonArray(packages.Select(p => (JsonNode)ManifestEntry(context, p)).ToArray());
        steps.Add(new PlanStep
        {
            Id = context.StepId("fog-snapins-manifest"),
            Title = "FOG : manifeste des snapins",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new WriteTextFileAction(WinPath.Combine(root, DeploymentLayout.SnapinManifestFileName), manifest.ToJsonString(ManifestJson) + "\n")
                {
                    Description = "Champs du formulaire snapin/createwithfile pour chaque paquet",
                },
                new WriteTextFileAction(WinPath.Combine(root, DeploymentLayout.ReadmeFileName), Readme())
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi des snapins",
                },
            ],
        });
        return steps;
    }

    /// <summary>Snapins du preset ; signale ce qui les empêche ou les limite.</summary>
    /// <param name="context">Contexte d'une étape globale.</param>
    /// <param name="option">Option du preset qui demande les snapins.</param>
    public static IReadOnlyList<FogSnapinPackage> Packages(PlanContext context, string option)
    {
        var fog = context.Preset.Deployment.Fog;
        var packages = FogSnapinPackage.List(context, refused: (_, issues) => Report(context, issues))
            .Where(p => IsAvailable(context, p))
            .ToList();
        if (packages.Count == 0)
        {
            context.Report(IssueSeverity.Warning, "NTL-FOG-023", "Aucun logiciel de la post-installation ne peut devenir un snapin FOG.", option);
            return packages;
        }

        if (!fog.InstallClient)
        {
            context.Report(IssueSeverity.Info, "NTL-FOG-024", "Les snapins sont exécutés par le client FOG, dont l'installation n'est pas demandée.", "Deployment.Fog.InstallClient");
        }

        foreach (var package in packages)
        {
            var path = $"postSetup.software[{ScriptText.Int(package.Index)}]";
            Report(context, package.Issues);
            if (package.Software.Phase != PostSetupPhase.SetupComplete)
            {
                context.Report(IssueSeverity.Warning, "NTL-FOG-035", $"Snapin {ShortText.Quote(package.Name, 40)} : installé une fois par le compte SYSTEM, sans session ouverte.", path + ".phase", "Un snapin ne connaît pas les phases de la post-installation.");
            }

            if (package.SecretPurpose is not null)
            {
                context.Report(IssueSeverity.Warning, "NTL-FOG-036", $"Snapin {ShortText.Quote(package.Name, 40)} : ses arguments secrets sont lisibles sur le serveur FOG.", path + ".secretArguments", "Ils sont en clair dans le paquet, que le poste supprime après l'installation.");
            }
        }

        return packages;
    }

    /// <summary>Récupération des installateurs à mettre dans les paquets. En cas d'échec, le poste les télécharge.</summary>
    public static IEnumerable<PlanStep> Downloads(PlanContext context, IEnumerable<FogSnapinPackage> packages, PlanPhase phase) => packages
        .Where(p => p.Download is not null)
        .Select(p => new PlanStep
        {
            Id = context.StepId("fog-snapin-download"),
            Title = $"FOG : récupérer « {p.Name} »",
            Phase = phase,
            OnFailure = FailurePolicy.Continue,
            IsLongRunning = true,
            Actions = [new DownloadSoftwareAction(p.Download!, PostSetupModel.Stamp(context.Timestamp))],
        });

    /// <summary>Description donnée aux objets que NTLike crée dans FOG.</summary>
    internal static string GeneratedDescription(Preset preset) => $"Généré par NTLike ({preset.Name})";

    private static PlanStep PackStep(PlanContext context, FogSnapinPackage package, string root) => new()
    {
        Id = context.StepId("fog-snapin"),
        Title = $"FOG : snapin « {package.Name} »",
        Phase = PlanPhase.Artifacts,
        OnFailure = FailurePolicy.Continue,
        IsLongRunning = true,
        Actions =
        [
            new FogSnapinPackAction(
                new FogSnapinPackJob(package, package.SecretPurpose is null ? null : package.Planned.Execution.SecretText ?? string.Empty),
                WinPath.Combine(root, package.ZipFileName)),
        ],
    };

    /// <summary>Le fichier d'installation est lisible à cette étape : l'image est alors démontée.</summary>
    private static bool IsAvailable(PlanContext context, FogSnapinPackage package) =>
        package.Source is null
        || DeploymentSupport.ExpandPath(context, package.Software.Source!, "NTL-FOG-025", $"postSetup.software[{ScriptText.Int(package.Index)}].source") is not null;

    private static void Report(PlanContext context, IEnumerable<ValidationIssue> issues)
    {
        foreach (var issue in issues)
        {
            context.Report(issue.Severity, issue.Code, issue.Message, issue.Path, issue.Detail);
        }
    }

    /// <summary>Champs du formulaire de création ; <c>name</c> et <c>file</c> y sont <c>snapin</c> et <c>snapinfile</c>.</summary>
    private static JsonObject ManifestEntry(PlanContext context, FogSnapinPackage package)
    {
        var upload = package.ToUpload(GeneratedDescription(context.Preset));
        var entry = new JsonObject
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
        if (upload.Action is not null)
        {
            entry["action"] = upload.Action;
        }

        return entry;
    }

    private static string Readme()
    {
        var s = new StringBuilder();
        s.Append("# Snapins FOG\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        s.Append('`').Append(DeploymentLayout.SnapinManifestFileName).Append("` donne les champs de chaque paquet.\n\n");
        s.Append("- Envoi : `ntlike fog publish`.\n");
        s.Append("- Interface web : Snapins > Create New Snapin, type « Snapin Pack ».\n");
        s.Append("- API : `POST /fog/api/v1/snapin/createwithfile` (formulaire multipart, `name` devient `snapin`, `file` devient `snapinfile`, `isEnabled` à 1).\n");
        return s.ToString();
    }
}
