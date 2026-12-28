using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Services communs aux sections de la page « FOG ».</summary>
public sealed class FogContext(
    ProjectSession session,
    FogConnection connection,
    IDialogService dialogs,
    IUiDispatcher dispatcher,
    ActivityLog log,
    IClipboardService clipboard,
    IShellService shell,
    FogSystemAccess access,
    PresetSectionValidator validator,
    IEnumerable<ISecretProtector> protectors,
    BuildService build,
    IProcessRunner processes,
    IFileSystem files,
    IPlanInputs inputs,
    IServiceProvider services)
{
    public ProjectSession Session { get; } = session;

    public FogConnection Connection { get; } = connection;

    public IDialogService Dialogs { get; } = dialogs;

    public IUiDispatcher Dispatcher { get; } = dispatcher;

    public ActivityLog Log { get; } = log;

    public IClipboardService Clipboard { get; } = clipboard;

    public IShellService Shell { get; } = shell;

    public FogSystemAccess Access { get; } = access;

    public PresetSectionValidator Validator { get; } = validator;

    public IReadOnlyList<ISecretProtector> Protectors { get; } = [.. protectors];

    public BuildService Build { get; } = build;

    public IProcessRunner Processes { get; } = processes;

    public IFileSystem Files { get; } = files;

    public IToolLocator Tools => Build.Tools;

    public IPlanInputs Inputs { get; } = inputs;

    public IServiceProvider Services { get; } = services;

    /// <summary>Boîte de choix d'un pack de pilotes.</summary>
    public IDriverPackPicker Packs { get; } =
        services.GetService(typeof(IDriverPackPicker)) as IDriverPackPicker ?? new NoDriverPackPicker();

    public FogOperation CreateOperation() => new(Log, Dispatcher);
}

/// <summary>
/// Section d'une page de déploiement : lit et écrit directement le preset, relit tout après son remplacement et montre les
/// problèmes de ses propriétés.
/// </summary>
public abstract partial class FogSectionViewModel : ObservableObject
{
    protected FogSectionViewModel(FogContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Operation = context.CreateOperation();
        Operation.RunningChanged += (_, _) => RefreshCommands();
    }

    public FogConnection Connection => Context.Connection;

    /// <summary>Opération de la section : progression, annulation, erreur.</summary>
    public FogOperation Operation { get; }

    /// <summary>Problèmes des propriétés de la section.</summary>
    public ObservableCollection<ValidationIssue> Issues { get; } = [];

    /// <summary>Une propriété du preset a changé : la page revalide.</summary>
    public event EventHandler? PresetChanged;

    protected FogContext Context { get; }

    /// <summary>Textes en cours de frappe des champs dont le preset ne garde pas les espaces.</summary>
    private protected TypedTexts Typed { get; } = new();

    protected ProjectSession Session => Context.Session;

    protected FogOptions Fog => Session.Preset.Deployment.Fog;

    protected FogPublishOptions Publish => Fog.Publish;

    /// <summary>Le preset est celui d'une image Linux.</summary>
    public bool IsLinux => Session.Preset.System == PresetSystem.Linux;

    public bool IsWindows => !IsLinux;

    /// <summary>Débuts des chemins de validation de la section, sous <c>deployment.fog.</c>.</summary>
    public virtual IReadOnlyList<string> IssuePaths => [];

    /// <summary>Relit le preset.</summary>
    public virtual void Reload()
    {
        OnPropertyChanged(string.Empty);
        RefreshCommands();
    }

    /// <summary>La connexion s'est ouverte ou fermée, ou les listes du serveur ont changé.</summary>
    public virtual void OnConnectionChanged() => RefreshCommands();

    /// <summary>La section devient visible, ou cesse de l'être.</summary>
    public virtual void OnVisibleChanged(bool isVisible)
    {
    }

    internal void ShowIssues(IEnumerable<ValidationIssue> issues)
    {
        var list = issues.ToList();
        if (!list.SequenceEqual(Issues))
        {
            Issues.Clear();
            list.ForEach(Issues.Add);
        }
    }

    /// <summary>Copie du preset, pour une opération lancée depuis la page.</summary>
    protected Preset Copy() => PresetSerializer.Load(PresetSerializer.Save(Session.Preset)).Preset;

    /// <summary>Contexte de planification d'une étape lancée sans construction.</summary>
    protected PlanContext CreatePlan(Preset preset)
    {
        var layout = Context.Build.Layout;
        var request = new BuildRequest
        {
            SourcePath = Session.SourcePath ?? string.Empty,
            WorkspaceRoot = layout.Root,
            PresetDirectory = string.IsNullOrEmpty(Session.PresetPath) ? null : WinPath.GetDirectoryName(Session.PresetPath),
        };
        return new PlanContext(preset, request, layout, Connection.Secrets, Context.Tools, Context.Inputs);
    }

    /// <summary>Écrit une valeur dans le preset.</summary>
    protected void Change<T>(T current, T value, Action<T> write, params string[] properties)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        write(value);
        Changed(properties);
    }

    /// <summary>Le preset vient d'être modifié.</summary>
    protected void Changed(params string[] properties)
    {
        Session.MarkDirty();
        foreach (var property in properties)
        {
            OnPropertyChanged(property);
        }

        PresetChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Appelé par les champs composés après une écriture.</summary>
    protected void FieldChanged() => Changed();

    /// <summary>Met à jour l'état des commandes.</summary>
    protected virtual void RefreshCommands()
    {
    }

    /// <summary>Texte facultatif : vide = null.</summary>
    protected static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Texte facultatif gardé tel quel : la vue écrit à chaque frappe, et retirer l'espace finale empêcherait d'en saisir une au
    /// milieu. Le moteur la retire.
    /// </summary>
    protected static string? Verbatim(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    protected FogSecretFieldViewModel Secret(string label, Func<SecretValue?> read, Action<SecretValue?> write) =>
        new(label, Context.Protectors, read, write, FieldChanged);
}
