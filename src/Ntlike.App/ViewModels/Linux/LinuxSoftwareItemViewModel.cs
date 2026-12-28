using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Ce que la page fait pour un logiciel.</summary>
internal interface ILinuxSoftwareHost
{
    void BrowseSource(LinuxSoftwareItemViewModel item);

    /// <summary>Cherche le paquet dans les dépôts de l'image.</summary>
    Task SearchSourceAsync(LinuxSoftwareItemViewModel item);

    Task ComputeHashAsync(LinuxSoftwareItemViewModel item);

    IReadOnlyList<ISecretProtector> Protectors { get; }
}

/// <summary>Logiciel de <c>linux.software.items</c>.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxSoftwareItemView</c>.</remarks>
public sealed class LinuxSoftwareItemViewModel : StagedItemViewModel, IExecutedItem
{
    private readonly LinuxSoftwareItem _model;
    private readonly ILinuxSoftwareHost _host;

    internal LinuxSoftwareItemViewModel(LinuxSoftwareItem model, ILinuxSoftwareHost host)
    {
        _model = model;
        _host = host;
        NameField = Field("name", new("Nom", () => model.Name, Set(v => model.Name = v ?? string.Empty), OnEdited));
        Source = Field("source", new("Fichier, adresse ou nom", () => model.Source, SetSource, OnEdited)
        {
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(() => host.BrowseSource(this)),
        });
        SearchCommand = new AsyncRelayCommand(() => host.SearchSourceAsync(this));
        Arguments = Field("arguments", new("Arguments", () => model.Arguments, Set(v => model.Arguments = v), OnEdited));
        Destination = Field("destination", new("Dossier du poste", () => model.Destination, Set(v => model.Destination = v), OnEdited) { Placeholder = "/opt/outil" });
        Detection = Field("detection", new("Commande de détection", () => model.Detection, Set(v => model.Detection = v), OnEdited)
        {
            Placeholder = "command -v outil",
            ToolTip = "Réussit si le logiciel est déjà présent : il n'est alors pas installé",
        });
        SuccessExitCodes = Field("successExitCodes", new("Codes de réussite", () => ExitCodes.Format(model.SuccessExitCodes), ExitCodes.Set(v => model.SuccessExitCodes = v), OnEdited) { Placeholder = "0" });
        Timeout = Field("timeoutMinutes", new("Délai (minutes)", () => model.TimeoutMinutes.ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(v => model.TimeoutMinutes = v), OnEdited) { ToolTip = "0 : illimité" });
        Sha256 = Field("sha256", new("Empreinte SHA-256", () => model.Sha256, Set(v => model.Sha256 = v), OnEdited)
        {
            ActionText = "Calculer",
            ActionCommand = new AsyncRelayCommand(() => host.ComputeHashAsync(this), () => LocalSource),
        });
        CatalogId = Field("catalogId", new("Entrée du catalogue", () => model.CatalogId, Set(v => model.CatalogId = v), OnEdited));
        SecretArguments = new("Arguments secrets", () => model.SecretArguments, v => model.SecretArguments = v, host.Protectors, OnEdited)
        {
            ToolTip = "Une valeur, à la place de {secret} dans les arguments ; sinon ajoutée à la fin",
        };
        Conditions = new ConditionsViewModel(() => model.Conditions, v => model.Conditions = v, OnEdited, linux: true);
        UpdateFields();
    }

    /// <summary>Moments, dans l'ordre où ils arrivent.</summary>
    public IReadOnlyList<Choice<LinuxMoment>> Moments => LinuxSoftwareText.Moments;

    public IReadOnlyList<Choice<LinuxSoftwareKind>> Kinds => LinuxSoftwareText.Kinds;

    public IReadOnlyList<Choice<RestartBehavior>> Restarts => PostSetupText.Restarts;

    public override object Model => _model;

    public override string Name => _model.Name;

    public override string Summary
    {
        get
        {
            var kind = LinuxSoftwareText.Kind(_model.Kind);
            var source = LinuxSoftwareFiles.IsFile(_model) ? LinuxSoftwareFiles.FileName(_model.Source) : _model.Source;
            return string.IsNullOrWhiteSpace(source) ? kind : $"{kind}, {source.Trim()}";
        }
    }

    public override int StageRank => PostSetupText.RankOf(LinuxSoftwareText.Moments, _model.Moment);

    public override string StageLabel => PostSetupText.LabelOf(LinuxSoftwareText.Moments, _model.Moment);

    public override IReadOnlyList<string> StageLabels => LinuxSoftwareText.MomentLabels;

    public override string StageCaption => "Moment";

    protected override string StageProperty => "moment";

    public TextFieldViewModel NameField { get; }

    public TextFieldViewModel Source { get; }

    /// <summary>« Rechercher dans les dépôts… », pour un paquet.</summary>
    public IAsyncRelayCommand SearchCommand { get; }

    public bool CanSearch => _model.Kind == LinuxSoftwareKind.Package;

    public TextFieldViewModel Arguments { get; }

    public TextFieldViewModel Destination { get; }

    public TextFieldViewModel Detection { get; }

    public TextFieldViewModel SuccessExitCodes { get; }

    public TextFieldViewModel Timeout { get; }

    public TextFieldViewModel Sha256 { get; }

    public TextFieldViewModel CatalogId { get; }

    public SecretFieldViewModel SecretArguments { get; }

    public ConditionsViewModel Conditions { get; }

    public override bool Enabled
    {
        get => _model.Enabled;
        set => Edit(_model.Enabled, value, v => _model.Enabled = v);
    }

    public LinuxSoftwareKind Kind
    {
        get => _model.Kind;
        set => Edit(_model.Kind, value, v => _model.Kind = v);
    }

    public LinuxMoment Moment
    {
        get => _model.Moment;
        set
        {
            if (_model.Moment != value)
            {
                _model.Moment = value;
                OnPropertyChanged();
                OnRestaged();
            }
        }
    }

    public RestartBehavior RestartAfter
    {
        get => _model.RestartAfter;
        set => Edit(_model.RestartAfter, value, v => _model.RestartAfter = v);
    }

    public bool CopyWholeFolder
    {
        get => _model.CopyWholeFolder;
        set => Edit(_model.CopyWholeFolder, value, v => _model.CopyWholeFolder = v);
    }

    public bool Embed
    {
        get => _model.Embed;
        set => Edit(_model.Embed, value, v => _model.Embed = v);
    }

    public bool ContinueOnError
    {
        get => _model.ContinueOnError;
        set => Edit(_model.ContinueOnError, value, v => _model.ContinueOnError = v);
    }

    /// <summary>La source est un fichier de cet ordinateur.</summary>
    public bool LocalSource => LinuxSoftwareFiles.IsFile(_model);

    public bool RemoteSource => LinuxSoftwareFiles.IsUrl(_model.Source);

    /// <summary>Un redémarrage n'a de sens qu'au premier démarrage ; un choix déjà fait reste visible.</summary>
    public bool ShowRestart => _model.Moment == LinuxMoment.FirstBoot || _model.RestartAfter != RestartBehavior.AtEnd;

    public override void SetStageRank(int rank)
    {
        _model.Moment = LinuxSoftwareText.Moments[rank].Value;
        OnPropertyChanged(nameof(Moment));
    }

    public override StagedItemViewModel Duplicate()
    {
        var copy = NtlikeJson.Clone(_model);
        copy.Name = $"{DisplayName} (copie)";
        return new LinuxSoftwareItemViewModel(copy, _host);
    }

    /// <summary>Fichier choisi : la nature suit son nom.</summary>
    internal void SetSourceFile(string path)
    {
        _model.Kind = LinuxSoftwareFiles.KindOf(path);
        Source.Text = path;
        if (string.IsNullOrWhiteSpace(_model.Name))
        {
            NameField.Text = LinuxSoftwareFiles.NameOf(path);
        }

        OnPropertyChanged(nameof(Kind));
        UpdateFields();
    }

    /// <summary>Paquet choisi dans les dépôts : un nom vide, ou celui de l'ancien paquet, le suit.</summary>
    internal void SetSourcePackage(string name)
    {
        var follows = string.IsNullOrWhiteSpace(_model.Name) || _model.Name == _model.Source;
        _model.Kind = LinuxSoftwareKind.Package;
        Source.Text = name;
        if (follows)
        {
            NameField.Text = name;
        }

        OnPropertyChanged(nameof(Kind));
        UpdateFields();
    }

    protected internal override void Refresh()
    {
        UpdateFields();
        base.Refresh();
    }

    /// <summary>Champs sans effet pour cette nature : masqués, sauf s'ils sont remplis.</summary>
    private void UpdateFields()
    {
        Source.Placeholder = _model.Kind switch
        {
            LinuxSoftwareKind.Snap => "code",
            LinuxSoftwareKind.Flatpak => "flathub:org.videolan.VLC",
            LinuxSoftwareKind.Archive => "{preset}\\Logiciels\\outil.tar.gz",
            LinuxSoftwareKind.AppImage => "{preset}\\Logiciels\\outil.AppImage",
            LinuxSoftwareKind.Installer => "{preset}\\Logiciels\\installation.run",
            _ => "{preset}\\Logiciels\\outil.deb",
        };
        Arguments.Placeholder = _model.Kind switch
        {
            LinuxSoftwareKind.Archive => "./install.sh",
            LinuxSoftwareKind.Snap => "--classic",
            _ => null,
        };
        Destination.IsVisible = _model.Kind is LinuxSoftwareKind.Archive or LinuxSoftwareKind.AppImage || _model.Destination is not null;
        Sha256.IsVisible = !LinuxSoftwareModule.IsIdentifier(_model) || RemoteSource || _model.Sha256 is not null;
        Sha256.ActionCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearch));
        OnPropertyChanged(nameof(LocalSource));
        OnPropertyChanged(nameof(RemoteSource));
        OnPropertyChanged(nameof(ShowRestart));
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
        _model.Source = IntegrationPaths.Clean(text);
        return null;
    }
}

/// <summary>Libellés de la page « Logiciels » d'une image Linux.</summary>
internal static class LinuxSoftwareText
{
    public static IReadOnlyList<Choice<LinuxSoftwareKind>> Kinds { get; } = Choices.ForEnum<LinuxSoftwareKind>(Kind);

    public static IReadOnlyList<Choice<LinuxMoment>> Moments { get; } = Choices.ForEnum<LinuxMoment>(m => m switch
    {
        LinuxMoment.Install => "Fin de l'installation",
        LinuxMoment.FirstBoot => "Premier démarrage",
        _ => "Dans l'image",
    });

    public static IReadOnlyList<string> MomentLabels { get; } = [.. Moments.Select(m => m.Label)];

    public static string Kind(LinuxSoftwareKind kind) => kind switch
    {
        LinuxSoftwareKind.Installer => "Programme d'installation",
        LinuxSoftwareKind.Archive => "Archive",
        LinuxSoftwareKind.AppImage => "AppImage",
        LinuxSoftwareKind.Snap => "Snap",
        LinuxSoftwareKind.Flatpak => "Flatpak",
        _ => "Paquet",
    };
}
