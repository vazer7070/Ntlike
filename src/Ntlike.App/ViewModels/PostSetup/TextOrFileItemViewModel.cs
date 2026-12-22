using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Ce que la page fait pour un script ou une commande.</summary>
public interface ITextOrFileHost
{
    /// <summary>Choix d'un fichier de script ; null si annulé.</summary>
    string? BrowseScript(string? current);

    /// <summary>Texte d'un fichier désigné dans le preset ; null, après un message, s'il est illisible.</summary>
    string? ReadScript(string path);

    void Copy(string text);
}

/// <summary>Script écrit dans le preset ou lu dans un fichier.</summary>
public abstract partial class TextOrFileItemViewModel : StagedItemViewModel, IExecutedItem
{
    private readonly ITextOrFileHost _host;

    /// <summary>Texte ou chemin mis de côté en changeant de mode : revenir en arrière ne perd rien.</summary>
    private string? _otherContent;
    private string? _otherPath;

    private bool _useFile;
    private TextFieldViewModel _timeout = null!;

    /// <summary>Le contenu d'un script secret est affiché.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent), nameof(ShowArguments), nameof(IsHidden))]
    private bool _isRevealed;

    private protected TextOrFileItemViewModel(ITextOrFileHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public TextFieldViewModel NameField { get; private set; } = null!;

    public TextFieldViewModel File { get; private set; } = null!;

    public TextFieldViewModel Content { get; private set; } = null!;

    public TextFieldViewModel Arguments { get; private set; } = null!;

    public TextFieldViewModel Timeout => _timeout;

    public abstract bool ContinueOnError { get; set; }

    /// <summary>Le script est lu dans un fichier ; sinon son texte est dans le preset.</summary>
    public bool UseFile
    {
        get => _useFile;
        set
        {
            if (SetProperty(ref _useFile, value))
            {
                OnPropertyChanged(nameof(UseText));
                OnModeChanged(value);
            }
        }
    }

    public bool UseText
    {
        get => !UseFile;
        set => UseFile = !value;
    }

    public bool ShowContent => !IsHidden;

    public bool ShowArguments => Arguments.IsVisible && !IsHidden;

    /// <summary>Contenu secret, masqué jusqu'à ce qu'on demande à le voir.</summary>
    public bool IsHidden => IsSecret && !IsRevealed;

    protected virtual bool IsSecret => false;

    protected abstract string? PathValue { get; set; }

    protected abstract string? ContentValue { get; set; }

    protected abstract string? ArgumentsValue { get; set; }

    /// <summary>Fichier, ou nature du texte, pour la seconde ligne.</summary>
    protected string Origin(string kind) =>
        string.IsNullOrWhiteSpace(ContentValue) && !string.IsNullOrWhiteSpace(PathValue) ? $"{kind}, {WinPath.GetFileName(IntegrationPaths.Clean(PathValue))}" : kind;

    /// <summary>À appeler par le constructeur, une fois le modèle connu.</summary>
    private protected void CreateFields(Func<string> name, Action<string> setName, Func<int> timeout, Action<int> setTimeout)
    {
        NameField = Field("name", new("Nom", name, TextFieldViewModel.Free(v => setName(v ?? string.Empty)), OnEdited));
        File = Field("path", new("Fichier", () => PathValue, SetPath, OnEdited)
        {
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(Browse),
        });
        Content = Field("content", new("Texte", () => ContentValue, SetContent, OnEdited));
        Arguments = Field("arguments", new("Arguments", () => ArgumentsValue, TextFieldViewModel.Free(v => ArgumentsValue = v), OnEdited));
        _timeout = Field("timeoutMinutes", new("Délai (minutes)", () => timeout().ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(setTimeout), OnEdited) { ToolTip = "0 : illimité" });
        _useFile = string.IsNullOrWhiteSpace(ContentValue) && !string.IsNullOrWhiteSpace(PathValue);
        UpdateFields();
    }

    /// <summary>Copie le texte du fichier dans le preset, qui n'en dépend plus.</summary>
    [RelayCommand]
    private void Embed()
    {
        if (string.IsNullOrWhiteSpace(PathValue) || _host.ReadScript(PathValue) is not { } text)
        {
            return;
        }

        _otherContent = text;
        UseFile = false;
    }

    [RelayCommand]
    private void Reveal() => IsRevealed = true;

    /// <summary>
    /// L'autre valeur n'est retirée du preset que si celle du mode choisi existe : tant que rien n'est saisi, rien n'est perdu.
    /// </summary>
    private void OnModeChanged(bool value)
    {
        var changed = value ? KeepOnlyPath(PathValue ?? _otherPath) : KeepOnlyContent(ContentValue ?? _otherContent);
        File.Reload();
        Content.Reload();
        if (changed)
        {
            OnEdited();
        }
        else
        {
            Refresh();
        }
    }

    private bool KeepOnlyPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        _otherContent = ContentValue ?? _otherContent;
        ContentValue = null;
        PathValue = path;
        return true;
    }

    private bool KeepOnlyContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        _otherPath = PathValue ?? _otherPath;
        PathValue = null;
        ContentValue = content;
        return true;
    }

    /// <summary>Le secret vient d'être déclaré par l'utilisateur : ce qu'il lit reste affiché.</summary>
    private protected void OnSecretChanged(bool isSecret)
    {
        IsRevealed = isSecret;
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowArguments));
        OnPropertyChanged(nameof(IsHidden));
    }

    protected internal override void Refresh()
    {
        UpdateFields();
        base.Refresh();
    }

    /// <summary>Des arguments n'ont de sens que pour un fichier, sauf avis contraire de la classe dérivée.</summary>
    protected virtual bool AcceptsArguments => UseFile;

    private void UpdateFields()
    {
        File.IsVisible = UseFile;
        Content.IsVisible = UseText;
        Arguments.IsVisible = AcceptsArguments || !string.IsNullOrWhiteSpace(ArgumentsValue);
        OnPropertyChanged(nameof(ShowArguments));
    }

    private void Browse()
    {
        if (_host.BrowseScript(PathValue) is { Length: > 0 } path)
        {
            File.Text = path;
        }
    }

    /// <summary>Le type suit l'extension d'un fichier choisi ou saisi.</summary>
    protected abstract void OnPathChanged(string path);

    private string? SetPath(string text)
    {
        var path = IntegrationPaths.Clean(text);
        if (!KeepOnlyPath(path))
        {
            PathValue = null;
        }

        OnPathChanged(path);
        return null;
    }

    private string? SetContent(string text)
    {
        if (!KeepOnlyContent(text))
        {
            ContentValue = null;
        }

        return null;
    }

    private protected bool Edit<T>(T current, T value, Action<T> set, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return false;
        }

        set(value);
        OnPropertyChanged(property);
        OnEdited();
        return true;
    }
}

/// <summary>Script de <c>postSetup.scripts</c>.</summary>
public sealed class ScriptItemViewModel : TextOrFileItemViewModel
{
    private readonly ScriptItem _model;
    private readonly ITextOrFileHost _host;
    private readonly IReadOnlyList<ISecretProtector> _protectors;

    public ScriptItemViewModel(ScriptItem model, ITextOrFileHost host, IReadOnlyList<ISecretProtector>? protectors = null)
        : base(host)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _host = host;
        _protectors = protectors ?? [];
        Execution = new ExecutionOptionsViewModel(new ExecutionOptions(model), _protectors, OnEdited);
        CreateFields(() => model.Name, v => model.Name = v, () => model.TimeoutMinutes, v => model.TimeoutMinutes = v);
    }

    public override object Model => _model;

    public override string Name => _model.Name;

    public override string Summary => Origin(PostSetupText.LabelOf(PostSetupText.ScriptKinds, _model.Kind));

    public override int StageRank => PostSetupText.RankOf(PostSetupText.Phases, _model.Phase);

    public override string StageLabel => PostSetupText.LabelOf(PostSetupText.Phases, _model.Phase);

    public override int Order => _model.Order;

    public override IReadOnlyList<string> StageLabels => PostSetupText.PhaseLabels;

    public override string StageCaption => "Phase";

    protected override string StageProperty => "phase";

    protected override bool IsSecret => _model.ContainsSecret;

    protected override bool AcceptsArguments => _model.Kind != ScriptKind.Registry;

    protected override string? PathValue { get => _model.Path; set => _model.Path = value; }

    protected override string? ContentValue { get => _model.Content; set => _model.Content = value; }

    protected override string? ArgumentsValue { get => _model.Arguments; set => _model.Arguments = value; }

    public ExecutionOptionsViewModel Execution { get; }

    /// <summary>La vue du Registre n'a de sens que pour un .reg.</summary>
    public bool IsRegistry => _model.Kind == ScriptKind.Registry;

    public IReadOnlyList<Choice<ScriptKind>> Kinds => PostSetupText.ScriptKinds;

    public IReadOnlyList<Choice<PostSetupPhase>> Phases => PostSetupText.Phases;

    public override bool Enabled
    {
        get => _model.Enabled;
        set => Edit(_model.Enabled, value, v => _model.Enabled = v);
    }

    public ScriptKind Kind
    {
        get => _model.Kind;
        set
        {
            if (Edit(_model.Kind, value, v => _model.Kind = v))
            {
                OnPropertyChanged(nameof(IsRegistry));
            }
        }
    }

    public PostSetupPhase Phase
    {
        get => _model.Phase;
        set
        {
            if (_model.Phase != value)
            {
                _model.Phase = value;
                OnPropertyChanged();
                OnRestaged();
            }
        }
    }

    public override bool ContinueOnError
    {
        get => _model.ContinueOnError;
        set => Edit(_model.ContinueOnError, value, v => _model.ContinueOnError = v);
    }

    public bool ContainsSecret
    {
        get => _model.ContainsSecret;
        set
        {
            if (Edit(_model.ContainsSecret, value, v => _model.ContainsSecret = v))
            {
                OnSecretChanged(value);
            }
        }
    }

    public override void SetStageRank(int rank)
    {
        _model.Phase = PostSetupText.Phases[rank].Value;
        OnPropertyChanged(nameof(Phase));
    }

    public override void ClearOrder() => _model.Order = 0;

    public override StagedItemViewModel Duplicate()
    {
        var copy = NtlikeJson.Clone(_model);
        copy.Name = $"{DisplayName} (copie)";
        return new ScriptItemViewModel(copy, _host, _protectors);
    }

    /// <summary>Type d'un fichier de script d'après son extension, ou null.</summary>
    internal static ScriptKind? KindOf(string path) => WinPath.GetExtension(path).ToLowerInvariant() switch
    {
        ".ps1" => ScriptKind.PowerShell,
        ".cmd" or ".bat" => ScriptKind.Cmd,
        ".reg" => ScriptKind.Registry,
        _ => null,
    };

    protected override void OnPathChanged(string path)
    {
        if (KindOf(path) is { } kind && kind != _model.Kind)
        {
            _model.Kind = kind;
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(IsRegistry));
        }
    }

    private sealed class ExecutionOptions(ScriptItem model) : IExecutionOptions
    {
        public SecretValue? SecretArguments { get => model.SecretArguments; set => model.SecretArguments = value; }

        public string? WorkingDirectory { get => model.WorkingDirectory; set => model.WorkingDirectory = value; }

        public DeploymentConditions? Conditions { get => model.Conditions; set => model.Conditions = value; }

        public RestartBehavior RestartAfter { get => model.RestartAfter; set => model.RestartAfter = value; }

        public RegistryBitness RegistryView { get => model.RegistryView; set => model.RegistryView = value; }
    }
}

/// <summary>Commande de construction (<c>commands</c>).</summary>
public sealed partial class CommandItemViewModel : TextOrFileItemViewModel
{
    private readonly BuildCommandItem _model;
    private readonly ITextOrFileHost _host;

    public CommandItemViewModel(BuildCommandItem model, ITextOrFileHost host)
        : base(host)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _host = host;
        SuccessExitCodes = Field("successExitCodes", new("Codes de réussite", () => ExitCodes.Format(model.SuccessExitCodes), ExitCodes.Set(v => model.SuccessExitCodes = v), OnEdited) { Placeholder = "0" });
        CreateFields(() => model.Name, v => model.Name = v, () => model.TimeoutMinutes, v => model.TimeoutMinutes = v);
    }

    public TextFieldViewModel SuccessExitCodes { get; }

    public override object Model => _model;

    public override string Name => _model.Name;

    public override string Summary => Origin(PostSetupText.LabelOf(PostSetupText.CommandKinds, _model.Kind));

    public override int StageRank => PostSetupText.RankOf(PostSetupText.Stages, _model.Stage);

    public override string StageLabel => PostSetupText.LabelOf(PostSetupText.Stages, _model.Stage);

    public override IReadOnlyList<string> StageLabels => PostSetupText.StageLabels;

    public override string StageCaption => "Moment";

    protected override string StageProperty => "stage";

    /// <summary>Une liste DISM contient déjà les arguments de chaque appel.</summary>
    protected override bool AcceptsArguments => _model.Kind != BuildCommandKind.Dism;

    protected override string? PathValue { get => _model.Path; set => _model.Path = value; }

    protected override string? ContentValue { get => _model.Content; set => _model.Content = value; }

    protected override string? ArgumentsValue { get => _model.Arguments; set => _model.Arguments = value; }

    public IReadOnlyList<Choice<BuildCommandKind>> Kinds => PostSetupText.CommandKinds;

    public IReadOnlyList<Choice<BuildStage>> Stages => PostSetupText.Stages;

    /// <summary>Ce que la construction fournit à ce moment, dans l'écriture de ce type de commande.</summary>
    public IReadOnlyList<Choice<string>> Variables => CommandTester.VariablesOf(_model.Kind, _model.Stage);

    public override bool Enabled
    {
        get => _model.Enabled;
        set => Edit(_model.Enabled, value, v => _model.Enabled = v);
    }

    public BuildCommandKind Kind
    {
        get => _model.Kind;
        set
        {
            if (Edit(_model.Kind, value, v => _model.Kind = v))
            {
                OnPropertyChanged(nameof(Variables));
            }
        }
    }

    public BuildStage Stage
    {
        get => _model.Stage;
        set
        {
            if (_model.Stage != value)
            {
                _model.Stage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Variables));
                OnRestaged();
            }
        }
    }

    public override bool ContinueOnError
    {
        get => _model.ContinueOnError;
        set => Edit(_model.ContinueOnError, value, v => _model.ContinueOnError = v);
    }

    public override void SetStageRank(int rank)
    {
        _model.Stage = PostSetupText.Stages[rank].Value;
        OnPropertyChanged(nameof(Stage));
        OnPropertyChanged(nameof(Variables));
    }

    public override StagedItemViewModel Duplicate()
    {
        var copy = NtlikeJson.Clone(_model);
        copy.Name = $"{DisplayName} (copie)";
        return new CommandItemViewModel(copy, _host);
    }

    [RelayCommand]
    private void CopyVariable(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            _host.Copy(text);
        }
    }

    protected override void OnPathChanged(string path)
    {
        BuildCommandKind? kind = ScriptItemViewModel.KindOf(path) switch
        {
            ScriptKind.PowerShell => BuildCommandKind.PowerShell,
            ScriptKind.Cmd => BuildCommandKind.Cmd,
            _ => null,
        };
        if (kind is { } detected && detected != _model.Kind)
        {
            _model.Kind = detected;
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(Variables));
        }
    }
}
