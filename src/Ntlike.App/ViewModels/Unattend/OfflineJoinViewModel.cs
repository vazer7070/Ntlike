using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Preset qui reçoit un fichier de jonction : ce que la page en lit, et ce qu'elle y écrit après la création.</summary>
/// <param name="Domain">Domaine.</param>
/// <param name="Machine">Nom fixe du poste, ou null.</param>
/// <param name="Unit">Unité d'organisation.</param>
/// <param name="Apply">Écrit le nom du poste et le fichier créé.</param>
public sealed record OfflineJoinTarget(Func<string?> Domain, Func<string?> Machine, Func<string?> Unit, Action<string, string> Apply)
{
    /// <summary>Jonction de Windows (<c>domain</c>, <c>unattend</c>).</summary>
    public static OfflineJoinTarget Windows(ProjectSession session) => new(
        () => session.Preset.Domain.Domain,
        () => session.Preset.Unattend is { ComputerNameMode: ComputerNameMode.Fixed } options ? options.ComputerName : null,
        () => session.Preset.Domain.OrganizationalUnit,
        (machine, file) =>
        {
            session.Preset.Domain.OfflineBlobFile = file;
            session.Preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
            session.Preset.Unattend.ComputerName = machine;
        });
}

/// <summary>
/// Création du compte ordinateur et du fichier de jonction hors ligne avec djoin, depuis cet ordinateur. Ces choix ne sont pas
/// enregistrés dans le preset ; le fichier et le nom du poste y sont écrits après la création.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.OfflineJoinView</c>.</remarks>
public sealed partial class OfflineJoinViewModel : ObservableObject
{
    private const string Title = "Jonction hors ligne";

    private readonly ProjectSession _session;
    private readonly OfflineJoinService _service;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IHostEnvironment _host;
    private readonly BusyService _busy;
    private readonly Action _created;
    private readonly OfflineJoinTarget _target;
    private CancellationTokenSource? _running;
    private string _machine = string.Empty;
    private string _unit = string.Empty;
    private string _file = string.Empty;
    private string _controller = string.Empty;
    private string _template = string.Empty;
    private string _policies = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommandText))]
    private bool _reuse;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommandText))]
    private bool _rootCertificates;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(StopCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private FieldIssue? _result;

    [ObservableProperty]
    private string? _success;

    /// <param name="created">Appelé quand le preset a reçu le fichier et le nom du poste.</param>
    public OfflineJoinViewModel(ProjectSession session, OfflineJoinService service, IDialogService dialogs, IClipboardService clipboard, IHostEnvironment host, BusyService busy, Action created)
        : this(session, service, dialogs, clipboard, host, busy, created, OfflineJoinTarget.Windows(session))
    {
    }

    /// <param name="target">Preset lu et écrit.</param>
    public OfflineJoinViewModel(
        ProjectSession session, OfflineJoinService service, IDialogService dialogs, IClipboardService clipboard, IHostEnvironment host, BusyService busy, Action created, OfflineJoinTarget target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _created = created ?? throw new ArgumentNullException(nameof(created));
        Machine = Field("Nom du poste", () => _machine, v => _machine = v, "PC-0001");
        Unit = Field("Unité d'organisation", () => _unit, v => _unit = v, "OU=Postes,DC=contoso,DC=local");
        File = new TextFieldViewModel("Fichier à créer", () => _file, Set(v => _file = IntegrationPaths.Clean(v)), Refresh)
        {
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(Browse),
        };
        Controller = Field("Contrôleur de domaine", () => _controller, v => _controller = v, "Choisi par Windows");
        Template = Field("Modèle de certificat", () => _template, v => _template = v, null);
        Policies = Field("Stratégies de groupe", () => _policies, v => _policies = v, "Nom1;Nom2");
        _busy.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BusyService.IsBusy))
            {
                CreateCommand.NotifyCanExecuteChanged();
            }
        };
        Load();
    }

    public TextFieldViewModel Machine { get; }

    public TextFieldViewModel Unit { get; }

    public TextFieldViewModel File { get; }

    public TextFieldViewModel Controller { get; }

    public TextFieldViewModel Template { get; }

    public TextFieldViewModel Policies { get; }

    /// <summary>Commande exécutée par « Créer », utilisable sur un autre ordinateur du domaine.</summary>
    public string CommandText => CreateRequest(display: true).CommandText;

    /// <summary>Pourquoi la création est impossible ici, ou null.</summary>
    public string? CreateToolTip => _host.IsWindows ? null : "Windows nécessaire";

    private string? Domain => _target.Domain();

    private IntegrationPaths Paths => IntegrationPaths.FromSession(_session);

    private string DefaultFile
    {
        get
        {
            var name = (_machine.Length == 0 ? "poste" : _machine) + ".txt";
            return Paths.PresetDirectory is null ? WinPath.Combine(Paths.WorkspaceRoot, name) : "{preset}\\" + name;
        }
    }

    private bool CanCreate => !IsRunning && !_busy.IsBusy && _host.IsWindows && _machine.Length > 0 && !string.IsNullOrWhiteSpace(Domain)
        && Paths.Resolve(FileOrDefault) is not null;

    private string FileOrDefault => _file.Length == 0 ? DefaultFile : _file;

    /// <summary>Reprend le nom du poste et l'unité d'organisation du preset.</summary>
    public void Load()
    {
        _machine = _target.Machine() is { } machine ? machine.Trim() : _machine;
        _unit = _target.Unit() is { } unit && !string.IsNullOrWhiteSpace(unit) ? unit.Trim() : _unit;
        Machine.Reload();
        Unit.Reload();
        Result = null;
        Success = null;
        Refresh();
    }

    /// <summary>Le domaine ou le dossier du preset ont changé.</summary>
    public void Refresh()
    {
        File.Placeholder = DefaultFile;
        Machine.SetChecked(_machine.Length > 0 && UnattendValidation.CheckComputerName(_machine) is { } error
            ? new FieldIssue(IssueSeverity.Warning, "Nom refusé par Windows.", error)
            : null);
        OnPropertyChanged(nameof(CommandText));
        CreateCommand.NotifyCanExecuteChanged();
    }

    private static Func<string, string?> Set(Action<string> set) => text =>
    {
        set(text.Trim());
        return null;
    };

    private TextFieldViewModel Field(string label, Func<string> read, Action<string> write, string? placeholder) =>
        new(label, read, Set(write), Refresh) { Placeholder = placeholder };

    private OfflineJoinRequest CreateRequest(bool display)
    {
        string Shown(string? value, string missing) => !string.IsNullOrWhiteSpace(value) ? value.Trim() : display ? missing : string.Empty;
        return new OfflineJoinRequest(Shown(Domain, "DOMAINE"), Shown(_machine, "NOM"), Paths.Resolve(FileOrDefault) ?? FileOrDefault)
        {
            OrganizationalUnit = _unit,
            DomainController = _controller,
            Reuse = Reuse,
            RootCertificates = RootCertificates,
            CertificateTemplate = _template,
            PolicyNames = _policies,
        };
    }

    [RelayCommand]
    private void Copy() => _clipboard.SetText(CommandText);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        var request = CreateRequest(display: false);
        var file = FileOrDefault;
        Result = null;
        Success = null;
        using var cancellation = new CancellationTokenSource();
        _running = cancellation;
        IsRunning = true;
        try
        {
            using (_busy.Begin("Création du compte ordinateur"))
            {
                var outcome = await _service.CreateAsync(request, cancellation.Token);
                if (!outcome.IsSuccess)
                {
                    Result = new FieldIssue(IssueSeverity.Error, outcome.Message, outcome.Detail);
                    return;
                }

                // Le compte ne vaut que pour ce nom.
                _target.Apply(request.Machine, Paths.MakePortable(file));
                _created();
                Success = outcome.Message;
            }
        }
        catch (OperationCanceledException)
        {
            Result = new FieldIssue(IssueSeverity.Warning, "Arrêté ; le compte a pu être créé dans l'annuaire.");
        }
        finally
        {
            _running = null;
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _running?.Cancel();

    private void Browse()
    {
        if (_dialogs.SaveFile(Title, "Fichiers de jonction (*.txt)|*.txt|Tous les fichiers (*.*)|*.*", WinPath.GetFileName(DefaultFile), Paths.PresetDirectory) is { Length: > 0 } file)
        {
            File.Text = Paths.MakePortable(file);
        }
    }
}
