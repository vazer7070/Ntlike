using Ntlike.App.Services.Registry;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Remove;

/// <summary>
/// Contrôle les copies de fichiers et le dossier <c>$OEM$</c> comme le ferait le plan. Les sources sont examinées en arrière-plan ;
/// rien n'est modifié.
/// </summary>
public sealed class FileCopyChecker
{
    public const string FilesPath = "settings.files";
    public const string OemFolderPath = "settings.oemFolder";

    private readonly ProjectSession _session;
    private readonly IPlanInputs _inputs;
    private readonly PresetPathResolver _paths;
    private readonly PresetSectionValidator _validator;

    public FileCopyChecker(ProjectSession session, IPlanInputs inputs, PresetPathResolver paths, PresetSectionValidator validator)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    }

    /// <summary>Problème le plus grave par chemin (<c>settings.files[2]</c>, <c>settings.oemFolder</c>).</summary>
    public async Task<IReadOnlyDictionary<string, ValidationIssue>> CheckAsync(CancellationToken cancellationToken)
    {
        // Le preset est recopié sur le fil appelant : l'interface peut le modifier pendant l'examen des sources.
        var settings = _session.Preset.Settings;
        var preset = new Preset
        {
            Settings = new SystemSettingsOptions
            {
                Files = settings.Files.Select(f => new FileCopy { Source = f.Source, Destination = f.Destination, Targets = f.Targets, Overwrite = f.Overwrite, Enabled = f.Enabled }).ToList(),
                OemFolder = settings.OemFolder,
            },
        };
        var issues = _validator.Validate(FilesPath).Concat(_validator.Validate(OemFolderPath)).ToList();
        var context = CreateContext(preset);
        issues.AddRange(await Task.Run(() => Plan(context), cancellationToken));
        return issues
            .Where(i => i.Path is not null && i.Severity > IssueSeverity.Info)
            .GroupBy(i => ItemPath(i.Path!), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(i => i.Severity)!, StringComparer.Ordinal);
    }

    private static List<ValidationIssue> Plan(PlanContext context)
    {
        try
        {
            _ = FilesPlanner.CopyFiles(context).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            context.AddIssue(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Lecture impossible : {ex.Message}");
        }

        return context.Issues.ToList();
    }

    private PlanContext CreateContext(Preset preset)
    {
        var workspace = string.IsNullOrWhiteSpace(_session.Settings.WorkspaceRoot) ? @"C:\NTLike" : _session.Settings.WorkspaceRoot;
        var request = new BuildRequest
        {
            SourcePath = _session.SourcePath ?? string.Empty,
            WorkspaceRoot = workspace,
            PresetDirectory = _paths.PresetDirectory,
        };
        var context = new PlanContext(preset, request, new WorkspaceLayout(workspace), SecretResolver.Basic, inputs: _inputs);
        var edition = _session.Mounted?.Info ?? _session.SelectedEdition;
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = _session.Mounted?.ImageFile ?? context.InstallImagePath,
            Index = edition?.Index ?? 1,
            MountDirectory = _session.Mounted?.MountDirectory ?? context.Layout.MountDirectoryFor(ImageTargetKind.Install),
            Name = edition?.Name,
            Build = edition?.Build,
            Info = edition,
        });
        return context;
    }

    /// <summary><c>settings.files[2].source</c> → <c>settings.files[2]</c>.</summary>
    private static string ItemPath(string path) => path.IndexOf(']', StringComparison.Ordinal) is var end and >= 0 ? path[..(end + 1)] : path;
}
