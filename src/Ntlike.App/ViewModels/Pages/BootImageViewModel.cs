using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Ligne du récapitulatif : une image de démarrage et ce que le preset y intègre.</summary>
public sealed partial class BootImageTargetRow : ObservableObject
{
    public BootImageTargetRow(ImageTargets target, string name, string location)
    {
        Target = target;
        Name = name;
        Location = location;
    }

    public ImageTargets Target { get; }

    public string Name { get; }

    /// <summary>Fichier et index (ex. « boot.wim, index 2 »).</summary>
    public string Location { get; }

    /// <summary>L'image sera montée et modifiée par le plan.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIgnored))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isProcessed;

    /// <summary>Sources de pilotes activées qui visent cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIgnored))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(DriversText))]
    private int _driverSources;

    /// <summary>Motifs de pilotes à retirer de cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIgnored))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(DriversText))]
    private int _driverRemovals;

    /// <summary>Mises à jour activées qui visent cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIgnored))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(UpdatesText))]
    private int _updates;

    /// <summary>Des éléments du preset visent cette image alors qu'elle n'est pas traitée : ils seront ignorés.</summary>
    public bool IsIgnored => !IsProcessed && DriverSources + DriverRemovals + Updates > 0;

    public string StatusText => IsProcessed ? "Traitée" : IsIgnored ? "Non traitée : éléments ignorés" : "Non traitée";

    public string DriversText => (DriverSources, DriverRemovals) switch
    {
        (0, 0) => "Aucun",
        (_, 0) => Count(DriverSources, "source"),
        (0, _) => Count(DriverRemovals, "retrait"),
        _ => $"{Count(DriverSources, "source")}, {Count(DriverRemovals, "retrait")}",
    };

    public string UpdatesText => Updates == 0 ? "Aucune" : Count(Updates, "mise à jour", "mises à jour");

    private static string Count(int value, string singular, string? plural = null) =>
        value == 1 ? $"1 {singular}" : $"{value} {plural ?? singular + "s"}";
}

/// <summary>
/// Images de démarrage : boot.wim (Windows PE et programme d'installation), Windows RE et contournement des vérifications
/// matérielles de Windows 11, avec le récapitulatif des pilotes et des mises à jour du preset qui visent ces images.
/// </summary>
public sealed partial class BootImageViewModel : PageViewModel
{
    private const string BypassConsequence =
        "Le programme d'installation acceptera un ordinateur qui ne respecte pas les exigences de Windows 11 (TPM 2.0, démarrage sécurisé, " +
        "mémoire, stockage, processeur).\n\nMicrosoft ne prend pas en charge cette configuration et peut ne plus lui fournir de mises à jour. " +
        "Depuis la version 24H2, un processeur sans POPCNT ni SSE4.2 ne démarre pas, même avec cette option.\n\nActiver le contournement ?";

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;

    public BootImageViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.SourcePath) or nameof(ProjectSession.Preset))
            {
                OnPropertyChanged(nameof(IsBootImageUnavailable));
            }
        };
        Refresh();
    }

    public override string Title => "Images de démarrage";

    public override string? Subtitle => "Préparez boot.wim et Windows RE, et réglez les exigences matérielles de Windows 11.";

    public override string Glyph => "\uE7E8";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 10;

    /// <summary>Images de démarrage et éléments du preset qui les visent.</summary>
    public IReadOnlyList<BootImageTargetRow> Targets { get; } =
    [
        new(ImageTargets.BootSetup, "Programme d'installation", "boot.wim, index 2"),
        new(ImageTargets.BootWinPE, "Windows PE", "boot.wim, index 1"),
        new(ImageTargets.WinRE, "Windows RE", "Winre.wim de chaque édition"),
    ];

    /// <summary>Valeurs de registre écrites par le contournement (ex. <c>BypassTPMCheck = 1</c>).</summary>
    public IReadOnlyList<string> BypassValues { get; } =
        RegistryPlanner.BuildHardwareBypassOperations().Select(o => $"{o.Name} = {o.Data}").ToList();

    /// <summary>Clé de registre du contournement, dans l'index 2 de boot.wim.</summary>
    public string BypassKey { get; } = RegistryPlanner.BuildHardwareBypassOperations()[0].Key;

    public RiskLevel BypassRisk => RiskLevel.Risky;

    /// <summary>Traite boot.wim.</summary>
    public bool ProcessBootImage
    {
        get => Options.Enabled;
        set => Change(Options.Enabled != value, () => Options.Enabled = value);
    }

    /// <summary>Traite l'index 1 de boot.wim (Windows PE).</summary>
    public bool ProcessWinPE
    {
        get => Options.ProcessWinPE;
        set => Change(Options.ProcessWinPE != value, () => Options.ProcessWinPE = value);
    }

    /// <summary>Traite l'index 2 de boot.wim (programme d'installation).</summary>
    public bool ProcessSetup
    {
        get => Options.ProcessSetup;
        set => Change(Options.ProcessSetup != value, () => Options.ProcessSetup = value);
    }

    /// <summary>Traite Winre.wim dans chaque édition.</summary>
    public bool ServiceWinRE
    {
        get => Options.ServiceWinRE;
        set => Change(Options.ServiceWinRE != value, () => Options.ServiceWinRE = value);
    }

    /// <summary>Contourne les vérifications matérielles de Windows 11 (confirmation si les choix risqués en demandent une).</summary>
    public bool BypassHardwareRequirements
    {
        get => Options.BypassHardwareRequirements;
        set
        {
            if (value && !Options.BypassHardwareRequirements && Session.Settings.ConfirmRiskyRemovals
                && !_dialogs.Confirm("Contourner les exigences matérielles", BypassConsequence, isDanger: true))
            {
                OnPropertyChanged();
                return;
            }

            Change(Options.BypassHardwareRequirements != value, () => Options.BypassHardwareRequirements = value);
        }
    }

    /// <summary>boot.wim est activé, mais aucun de ses index n'est choisi.</summary>
    public bool HasNoIndex => Options is { Enabled: true, ProcessWinPE: false, ProcessSetup: false };

    /// <summary>Le contournement est demandé mais l'index 2, où il s'écrit, n'est pas traité.</summary>
    public bool IsBypassIgnored => Options.BypassHardwareRequirements && !(Options.Enabled && Options.ProcessSetup);

    /// <summary>La source choisie est un fichier image seul : il n'y a pas de boot.wim à traiter.</summary>
    public bool IsBootImageUnavailable =>
        Options.Enabled
        && !string.IsNullOrWhiteSpace(Session.SourcePath)
        && new BuildRequest { SourcePath = Session.SourcePath }.ResolveSourceKind() is SourceKind.Wim or SourceKind.Esd or SourceKind.Swm;

    /// <summary>Le fichier de réponses demande aussi le contournement (passe windowsPE).</summary>
    public bool IsBypassedByAnswerFile => Session.Preset.Unattend is { Enabled: true, BypassHardwareRequirements: true };

    /// <summary>Conséquence de l'option « Reconstruire l'image » (page Sortie) sur boot.wim.</summary>
    public string RebuildText => Session.Preset.Output.RebuildImage
        ? "Après traitement, boot.wim est reconstruit en compression maximale pour rester petit (option « Reconstruire l'image » de la page Sortie)."
        : "boot.wim ne sera pas reconstruit : il grossira à chaque traitement. Activez « Reconstruire l'image » sur la page Sortie pour l'éviter.";

    private BootImageOptions Options => Session.Preset.BootImage;

    public override Task OnActivatedAsync()
    {
        // Les pages Pilotes, Mises à jour, Sortie et Fichier de réponses ont pu changer le récapitulatif.
        Reload();
        return Task.CompletedTask;
    }

    /// <summary>Active le traitement d'une image visée par des éléments du preset.</summary>
    [RelayCommand]
    private void Process(BootImageTargetRow? row)
    {
        if (row is null)
        {
            return;
        }

        switch (row.Target)
        {
            case ImageTargets.WinRE:
                ServiceWinRE = true;
                break;
            case ImageTargets.BootWinPE:
                EnableBootImage(() => Options.ProcessWinPE = true, setup: Options.Enabled && Options.ProcessSetup);
                break;
            case ImageTargets.BootSetup:
                EnableBootImage(() => Options.ProcessSetup = true, winPE: Options.Enabled && Options.ProcessWinPE);
                break;
        }
    }

    /// <summary>Active le traitement de l'index 2, nécessaire au contournement.</summary>
    [RelayCommand]
    private void ProcessSetupImage() => Process(Targets[0]);

    [RelayCommand]
    private void GoTo(string? pageTypeName)
    {
        if (!string.IsNullOrEmpty(pageTypeName))
        {
            _messenger.Send(new NavigateToPageNamedRequest(pageTypeName));
        }
    }

    /// <summary>
    /// Active boot.wim pour l'index demandé ; l'autre index garde son état s'il était déjà traité, et n'est pas ajouté
    /// d'office sinon (montage inutile de plusieurs minutes).
    /// </summary>
    private void EnableBootImage(Action enableIndex, bool? winPE = null, bool? setup = null)
    {
        Change(true, () =>
        {
            Options.ProcessWinPE = winPE ?? Options.ProcessWinPE;
            Options.ProcessSetup = setup ?? Options.ProcessSetup;
            Options.Enabled = true;
            enableIndex();
        });
    }

    private void Change(bool isDifferent, Action write)
    {
        if (!isDifferent)
        {
            return;
        }

        write();
        Session.MarkDirty();
        Reload();
    }

    private void Reload()
    {
        Refresh();
        OnPropertyChanged(string.Empty);
    }

    private void Refresh()
    {
        var preset = Session.Preset;
        foreach (var row in Targets)
        {
            row.DriverSources = preset.Drivers.Sources.Count(s => s is { Enabled: true } && s.Targets.HasFlag(row.Target));
            row.DriverRemovals = preset.Drivers.RemoveDriverTargets.HasFlag(row.Target)
                ? preset.Drivers.RemoveDrivers.Count(p => !string.IsNullOrWhiteSpace(p))
                : 0;
            row.Updates = preset.Updates.Packages.Count(u => u is { Enabled: true } && u.Targets.HasFlag(row.Target));
            row.IsProcessed = row.Target switch
            {
                ImageTargets.WinRE => Options.ServiceWinRE,
                ImageTargets.BootWinPE => Options is { Enabled: true, ProcessWinPE: true },
                _ => Options is { Enabled: true, ProcessSetup: true },
            };
        }
    }
}
