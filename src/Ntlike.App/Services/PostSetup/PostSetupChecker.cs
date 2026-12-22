using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Problème du moteur rapporté à un élément du preset.</summary>
/// <param name="Model">Logiciel, script ou commande concerné ; null pour une option de <c>postSetup</c>.</param>
/// <param name="Property">Propriété concernée (nom JSON), ou vide pour l'élément entier.</param>
public sealed record LocatedIssue(object? Model, string Property, ValidationIssue Issue);

/// <summary>
/// Contrôle de <c>postSetup</c> et de <c>commands</c> : la validation du preset et la préparation de la post-installation,
/// celles de la construction, rapportées à chaque élément des listes.
/// </summary>
public sealed partial class PostSetupChecker
{
    private const string PostSetupRoot = "postSetup";

    private readonly IPlanInputs _inputs;

    public PostSetupChecker(IPlanInputs inputs)
    {
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
    }

    /// <summary>Contrôle une copie du preset, hors du fil de l'interface (les fichiers sont lus, parfois sur le réseau).</summary>
    public async Task<IReadOnlyList<LocatedIssue>> CheckAsync(ProjectSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var software = session.Preset.PostSetup.Software.ToArray();
        var scripts = session.Preset.PostSetup.Scripts.ToArray();
        var commands = session.Preset.Commands.ToArray();
        var edition = session.Mounted?.Info ?? session.SelectedEdition;
        var request = AnalysisRequest.FromSession(session, session.Preset) with { Edition = edition };
        var issues = await Task.Run(() => Collect(request), cancellationToken).WaitAsync(cancellationToken);
        var located = issues.Select(Locate).OfType<LocatedIssue>().ToList();
        located.AddRange(commands.OfType<BuildCommandItem>().Select(c => CheckCommand(c, request.Paths)).OfType<LocatedIssue>()
            .Where(own => !located.Any(i => ReferenceEquals(i.Model, own.Model) && i.Property == own.Property)));
        return located;

        LocatedIssue? Locate(ValidationIssue issue)
        {
            var match = ItemPath().Match(issue.Path ?? string.Empty);
            if (!match.Success)
            {
                return issue.Path is { } path && (path == PostSetupRoot || path.StartsWith(PostSetupRoot + ".", StringComparison.Ordinal))
                    ? new LocatedIssue(null, path[Math.Min(path.Length, PostSetupRoot.Length + 1)..], issue)
                    : null;
            }

            object?[] list = match.Groups["list"].Value switch
            {
                "postSetup.software" => software,
                "postSetup.scripts" => scripts,
                _ => commands,
            };
            var index = int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture);
            return index < list.Length && list[index] is { } model ? new LocatedIssue(model, match.Groups["property"].Value, issue) : null;
        }
    }

    /// <summary>Défauts visibles sans construire : commande vide, fichier absent.</summary>
    private LocatedIssue? CheckCommand(BuildCommandItem command, IntegrationPaths paths)
    {
        if (!string.IsNullOrWhiteSpace(command.Content))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(command.Path))
        {
            return new LocatedIssue(command, string.Empty, new ValidationIssue(IssueSeverity.Warning, string.Empty, "Commande vide."));
        }

        // Le support et le dossier de sortie n'existent qu'une fois la construction commencée.
        var computed = command.Path.Contains("{output}", StringComparison.OrdinalIgnoreCase) || command.Path.Contains("{temp}", StringComparison.OrdinalIgnoreCase)
            || IntegrationPaths.UsesMedia(command.Path);
        // Un nom seul est aussi cherché dans le PATH (reg.exe, robocopy…).
        computed |= command.Path.AsSpan().Trim().IndexOfAny("\\/{") < 0;
        return !computed && _inputs.IsAvailable && paths.Resolve(command.Path) is { } file && !_inputs.FileExists(file)
            ? new LocatedIssue(command, "path", new ValidationIssue(IssueSeverity.Warning, string.Empty, "Fichier introuvable.") { Detail = file })
            : null;
    }

    private List<ValidationIssue> Collect(AnalysisRequest request)
    {
        var issues = PresetValidator.Validate(request.Preset, PresetValidationContexts.FromCatalogs(request.Edition)).ToList();
        try
        {
            var context = AnalysisContext.Create(request, _inputs);
            context.Target = AnalysisContext.CreateTarget(context, request.Edition, ImageTargetKind.Install);
            issues = ValidationIssues.Merge(issues, PostSetupPlanner.Preview(context).Issues);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // Fichier illisible pour l'instant : la construction le signalera.
        }

        return issues.Where(i => i.Severity != IssueSeverity.Info).ToList();
    }

    [GeneratedRegex(@"^(?<list>postSetup\.software|postSetup\.scripts|commands)\[(?<index>\d+)\](\.(?<property>\w+))?")]
    private static partial Regex ItemPath();
}
