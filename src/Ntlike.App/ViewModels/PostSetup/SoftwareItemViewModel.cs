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

/// <summary>Ce que la page fait pour un logiciel.</summary>
internal interface ISoftwareItemHost
{
    /// <summary>Choix d'un fichier pour <see cref="SoftwareItem.Source"/>.</summary>
    void BrowseSource(SoftwareItemViewModel item);

    /// <summary>Lecture de l'installateur en arrière-plan.</summary>
    void Analyze(SoftwareItemViewModel item);

    Task ComputeHashAsync(SoftwareItemViewModel item);

    void Copy(string text);

    /// <summary>Protecteurs des secrets saisis.</summary>
    IReadOnlyList<ISecretProtector> Protectors { get; }

    /// <summary>L'intégration FOG est activée.</summary>
    bool UsesFog { get; }
}

/// <summary>Logiciel de <c>postSetup.software</c>.</summary>
public sealed partial class SoftwareItemViewModel : StagedItemViewModel, IExecutedItem
{
    private readonly SoftwareItem _model;
    private readonly ISoftwareItemHost _host;

    /// <summary>Ce que dit l'installateur, une fois lu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallerText), nameof(ProductCode), nameof(CanDetectProduct))]
    [NotifyCanExecuteChangedFor(nameof(DetectProductCommand))]
    private InstallerInfo? _installer;

    internal SoftwareItemViewModel(SoftwareItem model, ISoftwareItemHost host)
    {
        _model = model;
        _host = host;
        NameField = Field("name", new("Nom", () => model.Name, Set(v => model.Name = v ?? string.Empty), OnEdited));
        Source = Field("source", new("Fichier ou adresse", () => model.Source, SetSource, OnEdited)
        {
            Placeholder = "{preset}\\Logiciels\\setup.exe",
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(() => host.BrowseSource(this)),
        });
        Arguments = Field("arguments", new("Arguments", () => model.Arguments, Set(v => model.Arguments = v), OnEdited));
        PackageId = Field("packageId", new("Identifiant du paquet", () => model.PackageId, Set(v => model.PackageId = v), OnEdited));
        Version = Field("version", new("Version", () => model.Version, Set(v => model.Version = v), OnEdited) { Placeholder = "La plus récente" });
        SuccessExitCodes = Field("successExitCodes", new("Codes de réussite", () => ExitCodes.Format(model.SuccessExitCodes), ExitCodes.Set(v => model.SuccessExitCodes = v), OnEdited) { Placeholder = "0" });
        Timeout = Field("timeoutMinutes", new("Délai (minutes)", () => model.TimeoutMinutes.ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(v => model.TimeoutMinutes = v), OnEdited) { ToolTip = "0 : illimité" });
        Sha256 = Field("sha256", new("Empreinte SHA-256", () => model.Sha256, Set(v => model.Sha256 = v), OnEdited)
        {
            ToolTip = "Vérifiée sur le poste avant l'exécution",
            ActionText = "Calculer",
            ActionCommand = new AsyncRelayCommand(() => host.ComputeHashAsync(this), () => LocalSource),
        });
        CatalogId = Field("catalogId", new("Entrée du catalogue", () => model.CatalogId, Set(v => model.CatalogId = v), OnEdited));
        Execution = new ExecutionOptionsViewModel(new ExecutionOptions(model), host.Protectors, OnEdited);
        Detection = new DetectionViewModel(model, OnEdited);
        UpdateFields();
    }

    public override object Model => _model;

    public override string Name => _model.Name;

    public override string Summary
    {
        get
        {
            var origin = _model.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey
                ? _model.PackageId
                : string.IsNullOrWhiteSpace(_model.Source) ? _model.Arguments : IsUrl(_model.Source) ? _model.Source : WinPath.GetFileName(IntegrationPaths.Clean(_model.Source));
            return string.IsNullOrWhiteSpace(origin) ? PostSetupText.Kind(_model.Kind) : $"{PostSetupText.Kind(_model.Kind)}, {origin.Trim()}";
        }
    }

    public override int StageRank => PostSetupText.RankOf(PostSetupText.Phases, _model.Phase);

    public override string StageLabel => PostSetupText.LabelOf(PostSetupText.Phases, _model.Phase);

    public override int Order => _model.Order;

    public override IReadOnlyList<string> StageLabels => PostSetupText.PhaseLabels;

    public override string StageCaption => "Phase";

    protected override string StageProperty => "phase";

    public IReadOnlyList<Choice<SoftwareKind>> Kinds => PostSetupText.SoftwareKinds;

    public IReadOnlyList<Choice<PostSetupPhase>> Phases => PostSetupText.Phases;

    public IReadOnlyList<Choice<SoftwareSnapin>> Snapins => PostSetupText.Snapins;

    public TextFieldViewModel NameField { get; }

    public TextFieldViewModel Source { get; }

    public TextFieldViewModel Arguments { get; }

    public TextFieldViewModel PackageId { get; }

    public TextFieldViewModel Version { get; }

    public TextFieldViewModel SuccessExitCodes { get; }

    public TextFieldViewModel Timeout { get; }

    public TextFieldViewModel Sha256 { get; }

    public TextFieldViewModel CatalogId { get; }

    public ExecutionOptionsViewModel Execution { get; }

    public DetectionViewModel Detection { get; }

    public override bool Enabled
    {
        get => _model.Enabled;
        set => Edit(_model.Enabled, value, v => _model.Enabled = v);
    }

    public SoftwareKind Kind
    {
        get => _model.Kind;
        set => Edit(_model.Kind, value, v => _model.Kind = v);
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

    public bool CopyWholeFolder
    {
        get => _model.CopyWholeFolder;
        set => Edit(_model.CopyWholeFolder, value, v => _model.CopyWholeFolder = v);
    }

    public bool ContinueOnError
    {
        get => _model.ContinueOnError;
        set => Edit(_model.ContinueOnError, value, v => _model.ContinueOnError = v);
    }

    public bool Embed
    {
        get => _model.Embed;
        set => Edit(_model.Embed, value, v => _model.Embed = v);
    }

    public SoftwareSnapin Snapin
    {
        get => _model.Snapin;
        set => Edit(_model.Snapin, value, v => _model.Snapin = v);
    }

    /// <summary>Le choix n'a d'effet qu'avec FOG.</summary>
    public bool ShowSnapin => _host.UsesFog || _model.Snapin != SoftwareSnapin.WithImage;

    /// <summary>L'élément vient d'Internet, ou la case est cochée sans effet.</summary>
    public bool ShowEmbed => _model.Embed || _model.Kind == SoftwareKind.Winget || (_model.Kind != SoftwareKind.Chocolatey && IsUrl(_model.Source));

    /// <summary>La vue du Registre n'a de sens que pour un .reg.</summary>
    public bool IsRegistry => _model.Kind == SoftwareKind.Registry;

    /// <summary>Le code de produit lu peut servir de détection.</summary>
    public bool CanDetectProduct => ProductCode is not null && _model.Detection is null;

    /// <summary>Technologie et version de l'installateur, ou null.</summary>
    public string? InstallerText => Installer is { } info && (info.Technology ?? info.Version) is not null
        ? string.Join(", ", new[] { info.Technology, info.Version is null ? null : "version " + info.Version }.OfType<string>())
        : null;

    /// <summary>Code de produit d'un .msi, ou null.</summary>
    public string? ProductCode => Installer?.ProductCode;

    /// <summary>La source est un fichier de cet ordinateur.</summary>
    public bool LocalSource => !string.IsNullOrWhiteSpace(_model.Source) && !IsUrl(_model.Source);

    internal static bool IsUrl(string? source) => source?.Contains("://", StringComparison.Ordinal) == true;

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
        return new SoftwareItemViewModel(copy, _host);
    }

    public override void OnSelected()
    {
        if (Installer is null)
        {
            _host.Analyze(this);
        }
    }

    /// <summary>Applique ce que dit l'installateur, sans rien remplacer de ce qui a été écrit.</summary>
    /// <param name="fill">Élément qui vient d'être ajouté : nom et arguments sont complétés.</param>
    /// <param name="initialName">Nom donné d'après le fichier, remplaçable.</param>
    internal void SetInstaller(InstallerInfo info, bool fill = false, string? initialName = null)
    {
        Installer = info;
        if (fill)
        {
            var name = string.IsNullOrWhiteSpace(_model.Name) || _model.Name == initialName ? info.Name : _model.Name;
            var arguments = string.IsNullOrWhiteSpace(_model.Arguments) && info.Kind == _model.Kind ? info.Arguments : _model.Arguments;
            if (info.IsPerUser && string.IsNullOrWhiteSpace(arguments) && _model.Phase == PostSetupPhase.SetupComplete)
            {
                // Avant toute session, il irait dans le profil de SYSTEM.
                arguments = "MSIINSTALLPERUSER=1";
                Phase = PostSetupPhase.EveryUserFirstLogon;
            }
            if (name != _model.Name || arguments != _model.Arguments)
            {
                _model.Name = name;
                _model.Arguments = arguments;
                NameField.Reload();
                Arguments.Reload();
                OnEdited();
            }
        }

        UpdateFields();
    }

    /// <summary>Fichier choisi : le type suit l'extension.</summary>
    internal void SetSourceFile(string path)
    {
        _model.Kind = InstallerAnalyzer.KindOf(path);
        Source.Text = path;
        OnPropertyChanged(nameof(Kind));
        UpdateFields();
    }

    [RelayCommand]
    private void CopyProductCode()
    {
        if (ProductCode is { } code)
        {
            _host.Copy(code);
        }
    }

    /// <summary>Détecte le logiciel par le code de produit de son .msi.</summary>
    [RelayCommand(CanExecute = nameof(CanDetectProduct))]
    private void DetectProduct()
    {
        if (ProductCode is { } code)
        {
            Detection.UseProductCode(code);
        }
    }

    protected internal override void Refresh()
    {
        UpdateFields();
        base.Refresh();
    }

    /// <summary>Champs sans effet pour ce type : masqués, sauf s'ils sont remplis.</summary>
    private void UpdateFields()
    {
        var package = _model.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey;
        Source.IsVisible = !package || !string.IsNullOrWhiteSpace(_model.Source);
        Sha256.IsVisible = !package || !string.IsNullOrWhiteSpace(_model.Sha256);
        PackageId.IsVisible = package || !string.IsNullOrWhiteSpace(_model.PackageId);
        Version.IsVisible = package || !string.IsNullOrWhiteSpace(_model.Version);
        Arguments.IsVisible = _model.Kind is not (SoftwareKind.Msix or SoftwareKind.Registry) || !string.IsNullOrWhiteSpace(_model.Arguments);
        Arguments.Placeholder = _model.Kind switch
        {
            SoftwareKind.Msi => "Propriétés (INSTALLDIR=C:\\Outils)",
            SoftwareKind.Command when string.IsNullOrWhiteSpace(_model.Source) => "Ligne de commande",
            _ => null,
        };
        Arguments.Suggestion = string.IsNullOrWhiteSpace(_model.Arguments) && Installer is { } info && info.Kind == _model.Kind ? info.Arguments : null;
        Sha256.ActionCommand?.NotifyCanExecuteChanged();
        Detection.SetInstaller(Installer);
        DetectProductCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(LocalSource));
        OnPropertyChanged(nameof(ShowEmbed));
        OnPropertyChanged(nameof(ShowSnapin));
        OnPropertyChanged(nameof(IsRegistry));
        OnPropertyChanged(nameof(CanDetectProduct));
    }

    private void Edit<T>(T current, T value, Action<T> set, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            set(value);
            OnPropertyChanged(property);
            OnEdited();
        }
    }

    private static Func<string, string?> Set(Action<string?> set) => TextFieldViewModel.Free(set);

    private string? SetSource(string text)
    {
        var source = IntegrationPaths.Clean(text);
        _model.Source = source.Length == 0 ? null : source;
        Installer = null;
        _host.Analyze(this);
        return null;
    }

    private sealed class ExecutionOptions(SoftwareItem model) : IExecutionOptions
    {
        public SecretValue? SecretArguments { get => model.SecretArguments; set => model.SecretArguments = value; }

        public string? WorkingDirectory { get => model.WorkingDirectory; set => model.WorkingDirectory = value; }

        public DeploymentConditions? Conditions { get => model.Conditions; set => model.Conditions = value; }

        public RestartBehavior RestartAfter { get => model.RestartAfter; set => model.RestartAfter = value; }

        public RegistryBitness RegistryView { get => model.RegistryView; set => model.RegistryView = value; }
    }
}
