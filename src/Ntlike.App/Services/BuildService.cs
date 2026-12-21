using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services;

/// <summary>
/// Pont entre la session de l'interface et le moteur : construit la demande (<see cref="BuildRequest"/>) et le plan
/// d'après le preset, la source et les éditions choisies, puis l'exécute, l'exporte en script ou en donne un aperçu.
/// </summary>
public sealed class BuildService
{
    private readonly ProjectSession _session;
    private readonly AppSettings _settings;
    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;
    private readonly IFileSystem _fileSystem;
    private readonly IDismService _dism;
    private readonly IRegistryEditor? _registry;
    private readonly ISecretResolver _secrets;
    private readonly IPlanInputs _inputs;

    public BuildService(
        ProjectSession session,
        AppSettings settings,
        IToolLocator tools,
        IProcessRunner runner,
        IFileSystem fileSystem,
        IDismService dism,
        ISecretResolver secrets,
        IRegistryEditor? registry = null,
        IPlanInputs? inputs = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _dism = dism ?? throw new ArgumentNullException(nameof(dism));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _registry = registry;
        _inputs = inputs ?? PhysicalPlanInputs.Instance;
    }

    /// <summary>
    /// Demande de construction d'après la session : source, éditions sélectionnées (sinon l'édition courante), éditions
    /// connues, espace de travail des réglages et dossier du preset (jeton <c>{preset}</c>).
    /// </summary>
    /// <exception cref="InvalidOperationException">Aucune source n'est choisie.</exception>
    public BuildRequest CreateRequest(DateTimeOffset? timestamp = null)
    {
        var source = _session.SourcePath;
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new InvalidOperationException("Choisissez d'abord une source (ISO, dossier de support ou fichier WIM/ESD).");
        }

        var indexes = _session.SelectedIndexes.Count > 0
            ? _session.SelectedIndexes.Distinct().Order().ToList()
            : _session.SelectedEdition is { } edition ? [edition.Index] : [];

        return new BuildRequest
        {
            SourcePath = source,
            WorkspaceRoot = string.IsNullOrWhiteSpace(_settings.WorkspaceRoot) ? @"C:\NTLike" : _settings.WorkspaceRoot,
            Indexes = indexes,
            KnownImages = _session.Editions.ToList(),
            PresetDirectory = _session.PresetPath is { Length: > 0 } presetPath ? WinPath.GetDirectoryName(presetPath) : null,
            Timestamp = timestamp,
        };
    }

    /// <summary>Construit le plan (pur : aucune modification du système). Les secrets « à saisir » sont demandés maintenant.</summary>
    public BuildPlan CreatePlan(BuildRequest? request = null, PresetValidationContext? validationContext = null) =>
        new PlanBuilder(_tools, _inputs).Build(_session.Preset, request ?? CreateRequest(), _secrets, validationContext);

    /// <summary>Exécute un plan (ou le simule si <see cref="ExecutionOptions.WhatIf"/>).</summary>
    public Task<ExecutionResult> ExecuteAsync(
        BuildPlan plan,
        ExecutionOptions? options = null,
        IExecutionObserver? observer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var executor = new PlanExecutor(_runner, _fileSystem, _dism, _tools, _registry);
        return executor.ExecuteAsync(plan, options, observer, cancellationToken);
    }

    /// <summary>Script Windows PowerShell 5.1 autonome équivalent au plan.</summary>
    public string ExportScript(BuildPlan plan, ScriptExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new PowerShellScriptExporter().Export(plan, options);
    }

    /// <summary>Aperçu texte du plan.</summary>
    public static string Render(BuildPlan plan, bool includeCommands = true)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return PlanTextRenderer.Render(plan, includeCommands);
    }
}

/// <summary>Résolution des secrets pour l'interface : protecteurs disponibles et saisie masquée via <see cref="IDialogService"/>.</summary>
public static class UiSecretResolver
{
    public static ISecretResolver Create(IEnumerable<ISecretProtector> protectors, IDialogService dialogs)
    {
        ArgumentNullException.ThrowIfNull(protectors);
        ArgumentNullException.ThrowIfNull(dialogs);
        return new SecretResolver(
            protectors.Where(p => p.IsAvailable),
            prompt: label => dialogs.PromptSecret("Secret requis", label));
    }
}
