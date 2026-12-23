using System.Globalization;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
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

/// <summary>Export DISM qui produit un fichier attendu par les scripts.</summary>
internal sealed record ArtifactExport(RunProcessAction Action, string Source, string Destination);

/// <summary>Artefacts planifiés, prêts à être écrits.</summary>
internal sealed class ArtifactSet
{
    public required ArtifactKind Kind { get; init; }

    /// <summary>Preset utilisé (adapté en mémoire à la génération demandée).</summary>
    public required Preset Preset { get; init; }

    /// <summary>Dossier prévu par le moteur (<c>{output}\FOG</c>…), remplacé à l'écriture.</summary>
    public required string Root { get; init; }

    public required IReadOnlyList<PlanStep> Steps { get; init; }

    /// <summary>Image à exporter dans <see cref="Root"/> (WDS et image .esd ou .swm) ; null sinon.</summary>
    public ArtifactExport? Export { get; init; }

    public required IReadOnlyList<ValidationIssue> Issues { get; init; }

    public required IReadOnlyList<string> Notes { get; init; }

    public required HostPlanInputs Inputs { get; init; }

    public required SecretMasker Masker { get; init; }

    /// <summary>Des secrets ont été remplacés par une valeur fictive (<c>--no-secrets</c>).</summary>
    public required bool HasPlaceholders { get; init; }
}

/// <summary>
/// Génère les artefacts de déploiement d'un preset sans construire d'image. Le plan complet est établi (fichiers identiques
/// à ceux d'une construction), puis seules les étapes qui écrivent dans le dossier de la famille demandée sont conservées
/// et exécutées ici : elles n'ont besoin ni de DISM, ni de PowerShell, ni de Windows.
/// </summary>
internal sealed class DeploymentArtifacts(IHostEnvironment host, PlanPreparer preparer, FileDownloader downloader, IProcessRunner processes)
{
    /// <param name="settings">Options de la commande (preset, source facultative, espace de travail).</param>
    /// <param name="kind">Famille d'artefacts.</param>
    /// <param name="noSecrets">Valeurs fictives à la place des secrets.</param>
    /// <param name="configure">Adapte le preset en mémoire (intégration activée…) et complète les remarques.</param>
    /// <param name="keeps">Étapes à garder ; null = toutes.</param>
    /// <param name="prompts">Console des saisies.</param>
    /// <param name="progress">Étapes de la préparation (français).</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<ArtifactSet> PrepareAsync(
        PresetSourceSettings settings,
        ArtifactKind kind,
        bool noSecrets,
        Action<Preset, ICollection<string>> configure,
        Func<PlanStep, bool>? keeps,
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
        configure(prepared.Preset, prepared.Notes);
        if (kind == ArtifactKind.Fog)
        {
            // Pilotes des modèles seulement : ceux de l'image ne sont pas dans ces fichiers.
            prepared.Preset.Drivers.Packs.Clear();
        }

        if (kind != ArtifactKind.Wds)
        {
            await preparer.ResolveDriverPacksAsync(prepared, OnlineUpdateMode.Search, progress, cancellationToken).ConfigureAwait(false);
        }

        var preset = prepared.Preset;

        var root = kind switch
        {
            ArtifactKind.Fog => DeploymentLayout.FogDirectory(new WorkspaceLayout(prepared.Request.WorkspaceRoot)),
            ArtifactKind.Wds => DeploymentLayout.WdsDirectory(new WorkspaceLayout(prepared.Request.WorkspaceRoot)),
            _ => DeploymentLayout.NetworkKitDirectory(new WorkspaceLayout(prepared.Request.WorkspaceRoot)),
        };

        var probe = new ProbeSecretResolver();
        ISecretResolver resolver = probe;
        var steps = PlanSteps(prepared, probe, root, kind, keeps);
        var used = probe.FindUsed(steps);
        if (!noSecrets && used.Count > 0)
        {
            resolver = new SelectiveSecretResolver(used, prepared.Secrets.Resolver, probe);
            steps = PlanSteps(prepared, resolver, root, kind, keeps);
        }

        if (!noSecrets && probe.FindUsed(steps).Count > 0)
        {
            throw new InvalidOperationException("Un secret n'a pas été résolu dans les artefacts générés.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var export = FindExport(prepared, steps, root, kind);
        var issues = prepared.Loaded.Issues.Concat(prepared.Packs?.Issues ?? []).Concat(FindIssues(prepared, resolver, kind)).Distinct().ToList();
        prepared.Secrets.ReportFailures(issues);
        return new ArtifactSet
        {
            Kind = kind,
            Preset = preset,
            Root = root,
            Steps = steps,
            Export = export,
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
    /// <param name="report">Reçoit les réserves.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CliException">Écriture ou lecture impossible.</exception>
    public async Task<IReadOnlyList<ArtifactFile>> WriteAsync(ArtifactSet artifacts, string directory, string installedDirectory, Action<string> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        var output = HostPaths.ToAbsolute(directory);
        var files = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        try
        {
            Directory.CreateDirectory(output);
            foreach (var action in artifacts.Steps.SelectMany(s => s.Actions).Where(a => !IsExport(a, artifacts.Root)))
            {
                await ExecuteAsync(action).ConfigureAwait(false);
            }
        }
        catch (FileNotFoundException ex)
        {
            throw new CliException(ExitCodes.Error, ex.Message, "Utilisez un chemin relatif au preset ({preset}).", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            throw new CliException(ExitCodes.Error, $"Écriture impossible dans {output} : {ex.Message}", inner: ex);
        }

        return files.Select(f => new ArtifactFile(f.Key, f.Value)).ToList();

        async Task ExecuteAsync(PlanAction action)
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
                    var source = artifacts.Inputs.FindLocal(copy.Source)
                                 ?? throw new CliException(ExitCodes.Error, $"Fichier inaccessible depuis ce système : {copy.Source}", "Utilisez un chemin relatif au preset ({preset}).");
                    var destination = Local(copy.Destination);
                    new PhysicalFileSystem().Copy(source, destination, copy.Recurse, copy.Overwrite);
                    if (File.Exists(destination))
                    {
                        // Fichier de réponses personnalisé : son contenu n'est pas analysé ici, il est présumé sensible.
                        files[Relative(copy.Destination)] = copy.Sensitive || string.Equals(Path.GetExtension(destination), ".xml", StringComparison.OrdinalIgnoreCase);
                    }

                    break;

                case DownloadSoftwareAction download:
                    await DownloadAsync(download.Download, report, cancellationToken).ConfigureAwait(false);
                    break;

                case FogSnapinPackAction pack:
                    await pack.WriteAsync(artifacts.Inputs.FindLocal, Local(pack.Destination), report, null, cancellationToken).ConfigureAwait(false);
                    files[Relative(pack.Destination)] = pack.HasSecrets;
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

    /// <summary>Récupère l'installateur d'un snapin dans l'espace de travail ; un échec est signalé, le poste le téléchargera.</summary>
    private async Task DownloadAsync(SoftwareDownload download, Action<string> report, CancellationToken cancellationToken)
    {
        if (host.ToLocalPath(download.Directory) is not { } folder || (download.PackageId is not null && !host.IsWindows))
        {
            return;
        }

        try
        {
            var stamp = host.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            await new SoftwareDownloader(downloader, processes).DownloadAsync(download with { Directory = folder }, stamp, report, null, cancellationToken).ConfigureAwait(false);
        }
        catch (SoftwareDownloadException ex)
        {
            report(ex.Message);
        }
    }

    /// <summary>Étapes du plan complet qui n'écrivent que dans <paramref name="root"/>.</summary>
    private static List<PlanStep> PlanSteps(PreparedContext prepared, ISecretResolver secrets, string root, ArtifactKind kind, Func<PlanStep, bool>? keeps)
    {
        // Une image Linux n'est pas nécessaire : les snapins n'en dépendent pas.
        var steps = prepared.Preset.System == PresetSystem.Linux
            ? DeploymentPlanner.CreateArtifacts(prepared.CreatePlanContext(secrets))
            : new PlanBuilder(prepared.Tools, prepared.PlanInputs).Build(prepared.Preset, prepared.Request, secrets, PresetValidationContexts.FromCatalogs(prepared.Request)).Steps;
        return steps
            .Where(s => s.Phase == PlanPhase.Artifacts && s.Actions.Count > 0
                && s.Actions.All(a => IsInside(a, root) || IsExport(a, root) || (kind == ArtifactKind.Fog && a is DownloadSoftwareAction))
                && keeps?.Invoke(s) != false)
            .ToList();
    }

    private static PlanContext CreateContext(PreparedContext prepared, Preset preset, ISecretResolver secrets) =>
        new(preset, prepared.Request, new WorkspaceLayout(prepared.Request.WorkspaceRoot), secrets, prepared.Tools, prepared.PlanInputs);

    private static bool IsInside(PlanAction action, string root) => action switch
    {
        CreateDirectoryAction create => WinPath.IsUnder(create.Path, root),
        WriteTextFileAction text => WinPath.IsUnder(text.Path, root),
        CopyAction copy => WinPath.IsUnder(copy.Destination, root),
        FogSnapinPackAction pack => WinPath.IsUnder(pack.Destination, root),
        MessageAction => true,
        _ => false,
    };

    /// <summary>Export DISM vers le dossier des artefacts, et suppression de l'export précédent.</summary>
    private static bool IsExport(PlanAction action, string root) => action switch
    {
        DeletePathAction delete => WinPath.IsUnder(delete.Path, root),
        RunProcessAction { OutputKind: ProcessOutputKind.Dism } process => process.Arguments.Contains(root, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static ArtifactExport? FindExport(PreparedContext prepared, IReadOnlyList<PlanStep> steps, string root, ArtifactKind kind)
    {
        if (kind != ArtifactKind.Wds)
        {
            return null;
        }

        var actions = steps.SelectMany(s => s.Actions).Where(a => IsExport(a, root)).ToList();
        return actions.OfType<RunProcessAction>().FirstOrDefault() is { } process && actions.OfType<DeletePathAction>().FirstOrDefault() is { } previous
            ? new ArtifactExport(process, DeploymentLayout.ProducedInstallImage(prepared.CreatePlanContext()), previous.Path)
            : null;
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
        var context = CreateContext(prepared, preset, secrets);
        _ = DeploymentPlanner.CreateArtifacts(context).ToList();

        // Le kit réseau reste activé (FOG et WDS en dépendent), mais ses problèmes ne concernent que sa propre commande.
        return context.Issues
            .Where(i => kind == ArtifactKind.NetworkKit || !i.Code.StartsWith("NTL-NET-", StringComparison.Ordinal));
    }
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
