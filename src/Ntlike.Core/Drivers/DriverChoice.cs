using System.Runtime.CompilerServices;
using Ntlike.Core.Components;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Drivers;

/// <summary>Pilotes que les options du preset laissent de côté pour une image, et lecture partagée des sources.</summary>
internal sealed class DriverChoice
{
    private static readonly ConditionalWeakTable<PlanContext, DriverChoice> Instances = [];

    private readonly PlanContext _context;
    private readonly DriverSignatureReader _signatures;
    private readonly Dictionary<string, IReadOnlyList<DriverFile>> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ImageTarget, Dictionary<string, SkippedDriver>> _duplicates = [];
    private HardwareLibrary? _hardware;

    private DriverChoice(PlanContext context)
    {
        _context = context;
        _signatures = new DriverSignatureReader(context.Inputs);
    }

    /// <summary>Lecture propre à un plan : une source n'est analysée qu'une fois par plateforme.</summary>
    public static DriverChoice For(PlanContext context) => Instances.GetValue(context, c => new DriverChoice(c));

    /// <summary>Listes de matériel du preset.</summary>
    public HardwareLibrary Hardware => _hardware ??= !_context.Inputs.IsAvailable ? HardwareLibrary.Empty
        : HardwareLibrary.Read(_context.Inputs, HardwarePaths());

    /// <summary>Windows de l'image courante.</summary>
    public static DriverPlatform PlatformOf(PlanContext context, ImageTarget target)
    {
        var known = PlanningSupport.KnownArchitecture(context);
        return DriverPlatform.Of(
            known == Imaging.ImageArchitecture.Unknown ? target.Architecture : known,
            PlanningSupport.ResolveBuild(context),
            target.Kind == ImageTargetKind.Install && target.Info?.IsServer == true);
    }

    /// <summary>Pilotes d'une source, lus pour l'image courante.</summary>
    public IReadOnlyList<DriverFile> Read(string path, bool recurse, string label, ImageTarget target) => Read(path, recurse, label, PlatformOf(_context, target));

    /// <summary>Pilotes d'une source, lus pour un Windows.</summary>
    public IReadOnlyList<DriverFile> Read(string path, bool recurse, string label, DriverPlatform platform)
    {
        var key = $"{path}|{recurse}|{platform}";
        if (!_files.TryGetValue(key, out var files))
        {
            files = _files[key] = DriverSet.Read(_context.Inputs, path, recurse, label, platform, _signatures);
        }

        return files;
    }

    /// <summary>
    /// Pilotes d'une source sans usage pour le matériel des listes. Vide, donc tous ajoutés, si une liste manque : les pilotes de ses ordinateurs seraient
    /// perdus sans un mot.
    /// </summary>
    public IReadOnlyList<SkippedDriver> NotNeeded(IReadOnlyList<DriverFile> files, ImageTarget target) => Hardware.Problems.Count > 0
        ? []
        : DriverSelection.NotNeeded(files, Hardware.List.Computers, target.AsTargetFlag, PlanningSupport.KnownArchitecture(_context));

    /// <summary>Dit les listes illisibles, quand un filtre en dépend.</summary>
    public void TellUnreadable()
    {
        foreach (var problem in Hardware.Problems)
        {
            PlanningSupport.AddIssueOnce(
                _context,
                IssueSeverity.Warning,
                DriverIssueCodes.HardwareUnreadable,
                $"Liste de matériel {PlanningSupport.QuotePath(problem.Path)} non lue : tous les pilotes sont ajoutés.",
                "drivers.hardware",
                $"{problem.Path}\n{problem.Text}");
        }
    }

    /// <summary>Exemplaires en trop entre toutes les sources de l'image courante, par chemin de .inf.</summary>
    public IReadOnlyDictionary<string, SkippedDriver> Duplicates(ImageTarget target)
    {
        if (_duplicates.TryGetValue(target, out var found))
        {
            return found;
        }

        var files = new List<DriverFile>();
        foreach (var source in _context.Preset.Drivers.Sources.Where(s => s is { Enabled: true } && (s.Targets & target.AsTargetFlag) != ImageTargets.None))
        {
            if (!string.IsNullOrWhiteSpace(source.Path) && PlanningSupport.ExpandPath(_context, source.Path, out _) is { } path && PlanningSupport.CanVerify(_context, path))
            {
                files.AddRange(Read(path, source.Recurse, LabelOf(source, path), target).Where(f => !files.Exists(o => WinPath.EqualsPath(o.Path, f.Path))));
            }
        }

        return _duplicates[target] = DriverSelection.Duplicates(files).ToDictionary(s => s.Driver.Path, StringComparer.OrdinalIgnoreCase);
    }

    public static string LabelOf(DriverSource source, string path) => string.IsNullOrWhiteSpace(source.Label) ? path : source.Label.Trim();

    private IEnumerable<string> HardwarePaths() => (_context.Preset.Drivers.Hardware ?? [])
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Select(p => PlanningSupport.ExpandPath(_context, p, out _) ?? p.Trim());
}
