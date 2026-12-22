using System.IO.Compression;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;

namespace Ntlike.Cli.Planning;

/// <summary>Famille d'artefacts de déploiement.</summary>
internal enum ArtifactKind
{
    /// <summary>Kit de capture, entrée de menu iPXE et snapins FOG.</summary>
    Fog,

    /// <summary>Scripts d'import et fichiers de réponses WDS.</summary>
    Wds,

    /// <summary>Partage et scripts du kit de déploiement réseau.</summary>
    NetworkKit,
}

/// <summary>Fichier écrit, relatif au dossier de sortie.</summary>
internal sealed record ArtifactFile(string RelativePath, bool Sensitive);

/// <summary>Artefacts planifiés, prêts à être écrits.</summary>
internal sealed class ArtifactSet
{
    public required ArtifactKind Kind { get; init; }

    /// <summary>Preset utilisé (adapté en mémoire à la génération demandée).</summary>
    public required Preset Preset { get; init; }

    /// <summary>Dossier prévu par le moteur (<c>{output}\FOG</c>…), remplacé à l'écriture.</summary>
    public required string Root { get; init; }

    public required IReadOnlyList<PlanStep> Steps { get; init; }

    public required IReadOnlyList<ValidationIssue> Issues { get; init; }

    public required IReadOnlyList<string> Notes { get; init; }

    public required IPlanInputs Inputs { get; init; }

    public required SecretMasker Masker { get; init; }

    /// <summary>Des secrets ont été remplacés par une valeur fictive (<c>--no-secrets</c>).</summary>
    public required bool HasPlaceholders { get; init; }
}

/// <summary>
/// Génère les artefacts de déploiement d'un preset sans construire d'image. Le plan complet est établi (fichiers identiques
/// à ceux d'une construction), puis seules les étapes qui écrivent dans le dossier de la famille demandée sont conservées
/// et exécutées ici : elles n'ont besoin ni de DISM, ni de PowerShell, ni de Windows.
/// </summary>
internal sealed class DeploymentArtifacts(IHostEnvironment host, PlanPreparer preparer)
{
    /// <param name="settings">Options de la commande (preset, source facultative, espace de travail).</param>
    /// <param name="kind">Famille d'artefacts.</param>
    /// <param name="noSecrets">Valeurs fictives à la place des secrets.</param>
    /// <param name="configure">Adapte le preset en mémoire (intégration activée…) et complète les remarques.</param>
    /// <param name="prompts">Console des saisies.</param>
    /// <param name="progress">Étapes de la préparation (français).</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<ArtifactSet> PrepareAsync(
        PresetSourceSettings settings,
        ArtifactKind kind,
        bool noSecrets,
        Action<Preset, ICollection<string>> configure,
        IAnsiConsole prompts,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new PlanPreparationOptions(noSecrets ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: true, RequireInspection: false)
        {
            // Hors Windows, l'ADK n'est pas détectable : il est supposé présent sur l'ordinateur de construction.
            Tools = host.IsWindows ? null : BuildHostToolLocator.Instance,
            AssumedPaths = host.IsWindows ? [] : [BuildHostToolLocator.AddonPath],
        };
        var prepared = await preparer.PrepareContextAsync(settings, options, prompts, progress, cancellationToken).ConfigureAwait(false);
        var preset = prepared.Preset;
        configure(preset, prepared.Notes);

        var root = kind switch
        {
            ArtifactKind.Fog => DeploymentLayout.FogDirectory(new WorkspaceLayout(prepared.Request.WorkspaceRoot)),
            ArtifactKind.Wds => DeploymentLayout.WdsDirectory(new WorkspaceLayout(prepared.Request.WorkspaceRoot)),
            _ => DeploymentLayout.NetworkKitDirectory(new WorkspaceLayout(prepared.Request.WorkspaceRoot)),
        };

        var probe = new ProbeSecretResolver();
        ISecretResolver resolver = probe;
        var steps = PlanSteps(prepared, probe, root);
        var used = probe.FindUsed(steps);
        if (!noSecrets && used.Count > 0)
        {
            resolver = new SelectiveSecretResolver(used, prepared.Secrets.Resolver, probe);
            steps = PlanSteps(prepared, resolver, root);
        }

        if (!noSecrets && probe.FindUsed(steps).Count > 0)
        {
            throw new InvalidOperationException("Un secret n'a pas été résolu dans les artefacts générés.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var issues = prepared.Loaded.Issues.Concat(FindIssues(prepared, resolver, kind)).Distinct().ToList();
        prepared.Secrets.ReportFailures(issues);
        return new ArtifactSet
        {
            Kind = kind,
            Preset = preset,
            Root = root,
            Steps = steps,
            Issues = issues,
            Notes = prepared.Notes,
            Inputs = prepared.Inputs,
            Masker = prepared.Secrets.CreateMasker(),
            HasPlaceholders = noSecrets && used.Count > 0,
        };
    }

    /// <summary>Écrit les artefacts et retourne les fichiers créés, triés.</summary>
    /// <param name="artifacts">Artefacts planifiés, sans erreur.</param>
    /// <param name="directory">Dossier de sortie (créé au besoin ; les fichiers de même nom sont remplacés).</param>
    /// <param name="installedDirectory">Dossier Windows où les fichiers seront utilisés : inscrit dans les scripts à la place de celui de l'espace de travail.</param>
    /// <exception cref="CliException">Écriture ou lecture impossible.</exception>
    public static IReadOnlyList<ArtifactFile> Write(ArtifactSet artifacts, string directory, string installedDirectory)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        var output = HostPaths.ToAbsolute(directory);
        var files = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        try
        {
            Directory.CreateDirectory(output);
            foreach (var action in artifacts.Steps.SelectMany(s => s.Actions))
            {
                Execute(action);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            throw new CliException(ExitCodes.Error, $"Écriture impossible dans {output} : {ex.Message}", inner: ex);
        }

        return files.Select(f => new ArtifactFile(f.Key, f.Value)).ToList();

        void Execute(PlanAction action)
        {
            switch (action)
            {
                case CreateDirectoryAction create:
                    Directory.CreateDirectory(Local(create.Path));
                    break;

                case WriteTextFileAction text:
                    OutputFiles.WriteBytes(Local(text.Path), TextFileEncodings.GetBytes(Relocate(text), text.Encoding, text.Path), text.Sensitive);
                    files[Relative(text.Path)] = text.Sensitive;
                    break;

                case CopyAction copy:
                    var source = LocalSource(artifacts.Inputs, copy.Source)
                                 ?? throw new CliException(ExitCodes.Error, $"Fichier inaccessible depuis ce système : {copy.Source}", "Utilisez un chemin relatif au preset ({preset}).");
                    var destination = Local(copy.Destination);
                    new PhysicalFileSystem().Copy(source, destination, copy.Recurse, copy.Overwrite);
                    if (File.Exists(destination))
                    {
                        // Fichier de réponses personnalisé : son contenu n'est pas analysé ici, il est présumé sensible.
                        files[Relative(copy.Destination)] = copy.Sensitive || string.Equals(Path.GetExtension(destination), ".xml", StringComparison.OrdinalIgnoreCase);
                    }

                    break;

                case PowerShellAction script when FindPackageFolder(artifacts, script) is { } folder:
                    var package = Local(folder + ".zip");
                    File.Delete(package);
                    ZipFile.CreateFromDirectory(Local(folder), package, CompressionLevel.Optimal, includeBaseDirectory: false);
                    files[Relative(folder + ".zip")] = false;
                    break;

                case MessageAction:
                    break;

                default:
                    throw new InvalidOperationException($"Action non prise en charge hors construction : {action.GetType().Name}.");
            }
        }

        string Relative(string path) => WinPath.TrimTrailingSeparator(WinPath.Normalize(path))[artifacts.Root.Length..].TrimStart(WinPath.Separator);

        string Local(string path) => Relative(path) is { Length: > 0 } relative ? Path.Combine(output, relative.Replace(WinPath.Separator, Path.DirectorySeparatorChar)) : output;

        string Relocate(WriteTextFileAction text)
        {
            // Dans un script PowerShell, les chemins sont des littéraux entre apostrophes.
            var target = WinPath.TrimTrailingSeparator(WinPath.Normalize(installedDirectory));
            return text.Content.Replace(artifacts.Root, text.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? PowerShellInline.Quote(target)[1..^1] : target, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Étapes du plan complet qui n'écrivent que dans <paramref name="root"/>.</summary>
    private static List<PlanStep> PlanSteps(PreparedContext prepared, ISecretResolver secrets, string root)
    {
        var plan = new PlanBuilder(prepared.Tools, prepared.Inputs).Build(prepared.Preset, prepared.Request, secrets, PresetValidationContexts.FromCatalogs(prepared.Request));
        return plan.Steps.Where(s => s.Phase == PlanPhase.Artifacts && s.Actions.Count > 0 && s.Actions.All(IsInside)).ToList();

        bool IsInside(PlanAction action) => action switch
        {
            CreateDirectoryAction create => WinPath.IsUnder(create.Path, root),
            WriteTextFileAction text => WinPath.IsUnder(text.Path, root),
            CopyAction copy => WinPath.IsUnder(copy.Destination, root),
            PowerShellAction script => script.Script.Contains(root, StringComparison.OrdinalIgnoreCase),
            MessageAction => true,
            _ => false,
        };
    }

    /// <summary>
    /// Problèmes de la seule génération des artefacts : les autres modules (composants, pilotes, client FOG dans l'image…)
    /// n'interviennent que dans une construction.
    /// </summary>
    private static IEnumerable<ValidationIssue> FindIssues(PreparedContext prepared, ISecretResolver secrets, ArtifactKind kind)
    {
        var preset = PresetSerializer.Load(PresetSerializer.Save(prepared.Preset)).Preset;
        preset.Deployment.Fog.Enabled &= kind == ArtifactKind.Fog;
        preset.Deployment.Wds.Enabled &= kind == ArtifactKind.Wds;
        var context = new PlanContext(preset, prepared.Request, new WorkspaceLayout(prepared.Request.WorkspaceRoot), secrets, prepared.Tools, prepared.Inputs);
        _ = DeploymentPlanner.CreateArtifacts(context).ToList();

        // Le kit réseau reste activé (FOG et WDS en dépendent), mais ses problèmes ne concernent que sa propre commande.
        return context.Issues
            .Where(i => kind == ArtifactKind.NetworkKit || !i.Code.StartsWith("NTL-NET-", StringComparison.Ordinal))
            .Concat(FindAnswerFileIssues(preset, prepared.Request, secrets, kind));
    }

    /// <summary>
    /// Problèmes du fichier de réponses joint aux artefacts (valeur invalide omise, blob de jonction absent…), que la
    /// génération des artefacts ne signale pas elle-même.
    /// </summary>
    private static IEnumerable<ValidationIssue> FindAnswerFileIssues(Preset preset, BuildRequest request, ISecretResolver secrets, ArtifactKind kind)
    {
        var unattend = preset.Unattend;
        var wds = preset.Deployment.Wds;
        var attached = kind switch
        {
            ArtifactKind.Fog => preset.Deployment.Fog.GenerateCaptureKit,
            ArtifactKind.Wds => wds is { ImportInstallImage: true, AttachUnattend: true } && unattend is { Enabled: true, EmbedInImage: false },
            _ => unattend is { Enabled: true, EmbedInImage: false },
        };
        if (!attached || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile))
        {
            return [];
        }

        var architecture = request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        var document = new UnattendGenerator().GenerateDocument(new UnattendRequest
        {
            Scenario = kind == ArtifactKind.Fog ? UnattendScenario.Sysprep : UnattendScenario.ImageEmbedded,
            Options = unattend,
            Domain = preset.Domain,
            Architecture = architecture == ImageArchitecture.Unknown ? ImageArchitecture.Amd64 : architecture,
            Build = request.KnownImages.Select(i => i.Build).FirstOrDefault(b => b is > 0),
            Secrets = secrets,
        });

        // Le moteur n'insère pas le blob de jonction (propre à un seul poste) dans les fichiers de réponses des artefacts.
        return document.Issues.Select(i => i.Code != "NTL-DOM-026" ? i : new ValidationIssue(
            IssueSeverity.Warning,
            i.Code,
            "Le blob de jonction hors ligne n'est pas inséré dans ce fichier de réponses : le poste ne sera pas joint au domaine par ce moyen.")
        {
            Path = i.Path,
        });
    }

    /// <summary>Dossier d'un snapin dont le script crée le paquet zip.</summary>
    private static string? FindPackageFolder(ArtifactSet artifacts, PowerShellAction script) => artifacts.Steps
        .FirstOrDefault(s => s.Actions.Contains(script))?.Actions.OfType<CreateDirectoryAction>()
        .Select(c => WinPath.TrimTrailingSeparator(c.Path))
        .FirstOrDefault(p => script.Script.Contains(PowerShellInline.Quote(p + ".zip"), StringComparison.Ordinal));

    /// <summary>Emplacement réel d'un fichier d'entrée du preset sur cet ordinateur.</summary>
    private static string? LocalSource(IPlanInputs inputs, string path) => inputs is HostPlanInputs mapped ? mapped.FindLocal(path) : path;
}

/// <summary>Outils supposés de l'ordinateur de construction quand la génération a lieu sur un autre système : ceux du PATH, avec l'ADK et son module WinPE.</summary>
internal sealed class BuildHostToolLocator : IToolLocator
{
    /// <summary>Emplacement habituel du module WinPE de l'ADK.</summary>
    public const string AddonPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment";

    public static BuildHostToolLocator Instance { get; } = new();

    public string DismPath => DefaultToolLocator.Instance.DismPath;

    public string RegPath => DefaultToolLocator.Instance.RegPath;

    public string PowerShellPath => DefaultToolLocator.Instance.PowerShellPath;

    public string? OscdimgPath => null;

    public string? WinPEAddonPath => AddonPath;
}
