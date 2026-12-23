using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Catalog;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Image de démarrage : traitée ou non, et ce que le preset y intègre.</summary>
public sealed partial class BootImageTargetRow : ObservableObject
{
    private readonly BootImageViewModel _owner;

    internal BootImageTargetRow(BootImageViewModel owner, ImageTargets target, string name, string location)
    {
        _owner = owner;
        Target = target;
        Name = name;
        Location = location;
    }

    public ImageTargets Target { get; }

    public string Name { get; }

    /// <summary>Fichier et index (ex. « boot.wim, index 2 »).</summary>
    public string Location { get; }

    /// <summary>L'image est montée et modifiée par le plan.</summary>
    public bool IsProcessed
    {
        get => _owner.IsProcessed(Target);
        set => _owner.SetProcessed(Target, value);
    }

    /// <summary>Sources de pilotes activées qui visent cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriversText))]
    private int _driverSources;

    /// <summary>Packs de pilotes activés qui visent cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriversText))]
    private int _driverPacks;

    /// <summary>Motifs de pilotes à retirer de cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriversText))]
    private int _driverRemovals;

    /// <summary>Mises à jour activées qui visent cette image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatesText))]
    private int _updates;

    /// <summary>Les dernières mises à jour en ligne s'appliquent à cette image ; elles ne vont que dans une image traitée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatesText))]
    private bool _hasOnlineUpdates;

    /// <summary>Des éléments du preset visent cette image alors qu'elle n'est pas traitée : ils seront ignorés.</summary>
    public bool IsIgnored => !IsProcessed && DriverSources + DriverPacks + DriverRemovals + Updates > 0;

    public string DriversText => List(
        "Aucun pilote",
        DriverSources > 0 ? FinishText.Count(DriverSources, "source") : null,
        DriverPacks > 0 ? FinishText.Count(DriverPacks, "pack") : null,
        DriverRemovals > 0 ? FinishText.Count(DriverRemovals, "retrait") : null);

    public string UpdatesText => HasOnlineUpdates && Updates == 0
        ? "Mises à jour en ligne"
        : List("Aucune mise à jour", Updates > 0 ? FinishText.Count(Updates, "mise à jour", "mises à jour") : null, HasOnlineUpdates ? "en ligne" : null);

    internal void Refresh(Preset preset)
    {
        DriverSources = preset.Drivers.Sources.Count(s => s is { Enabled: true } && s.Targets.HasFlag(Target));
        DriverPacks = preset.Drivers.Packs.Count(p => p is { Enabled: true } && p.Targets.HasFlag(Target));
        DriverRemovals = preset.Drivers.RemoveDriverTargets.HasFlag(Target)
            ? preset.Drivers.RemoveDrivers.Count(p => !string.IsNullOrWhiteSpace(p))
            : 0;
        Updates = preset.Updates.Packages.Count(u => u is { Enabled: true } && u.Targets.HasFlag(Target));
        HasOnlineUpdates = preset.Updates.Online is { Enabled: true } online && online.Kinds.Any(k => UpdateAdvisor.Targets(k, preset.BootImage).HasFlag(Target));
        OnPropertyChanged(nameof(IsProcessed));
        OnPropertyChanged(nameof(IsIgnored));
    }

    private static string List(string none, params string?[] parts) => string.Join(", ", parts.OfType<string>()) is { Length: > 0 } text ? text : none;
}

/// <summary>
/// Images de démarrage : les deux index de boot.wim et Windows RE, avec les pilotes et les mises à jour du preset qui les visent, et le
/// contournement des vérifications matérielles de Windows 11.
/// </summary>
public sealed partial class BootImageViewModel : PageViewModel
{
    private const string BypassQuestion =
        "Contourner les exigences matérielles ?\nMicrosoft peut ne plus fournir de mises à jour à ces ordinateurs.";

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;

    public BootImageViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        Targets =
        [
            new(this, ImageTargets.BootSetup, "Programme d'installation", "boot.wim, index 2"),
            new(this, ImageTargets.BootWinPE, "Windows PE", "boot.wim, index 1"),
            new(this, ImageTargets.WinRE, "Windows RE", "Winre.wim de chaque édition"),
        ];
        var operations = RegistryPlanner.BuildHardwareBypassOperations();
        BypassDetail = string.Join('\n', operations.Select(o => $"{o.Name} = {o.Data}").Prepend(operations[0].Key));
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.SourcePath))
            {
                OnPropertyChanged(nameof(IsBootImageUnavailable));
            }
        };
        Refresh();
    }

    public override string Title => "Images de démarrage";

    public override string Glyph => "\uE7E8";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 10;

    public IReadOnlyList<BootImageTargetRow> Targets { get; }

    /// <summary>Clé et valeurs de registre écrites par le contournement, dans l'index 2 de boot.wim.</summary>
    public string BypassDetail { get; }

    public RiskLevel BypassRisk => RiskLevel.Risky;

    /// <summary>Contourne les vérifications matérielles de Windows 11 (confirmation si les choix risqués en demandent une).</summary>
    public bool BypassHardwareRequirements
    {
        get => Options.BypassHardwareRequirements;
        set
        {
            if (value == Options.BypassHardwareRequirements)
            {
                return;
            }

            if (value && Session.Settings.ConfirmRiskyRemovals
                && !_dialogs.Confirm("Exigences matérielles", BypassQuestion, isDanger: true))
            {
                OnPropertyChanged();
                return;
            }

            Change(() => Options.BypassHardwareRequirements = value);
        }
    }

    /// <summary>Le contournement est demandé mais l'index 2, où il s'écrit, n'est pas traité.</summary>
    public bool IsBypassIgnored => Options.BypassHardwareRequirements && !IsProcessed(ImageTargets.BootSetup);

    /// <summary>boot.wim est à traiter, mais la source choisie est un fichier image seul.</summary>
    public bool IsBootImageUnavailable =>
        (IsProcessed(ImageTargets.BootSetup) || IsProcessed(ImageTargets.BootWinPE))
        && !string.IsNullOrWhiteSpace(Session.SourcePath)
        && new BuildRequest { SourcePath = Session.SourcePath }.ResolveSourceKind() is SourceKind.Wim or SourceKind.Esd or SourceKind.Swm;

    private BootImageOptions Options => Session.Preset.BootImage;

    public override Task OnActivatedAsync()
    {
        // Les pages Pilotes et Mises à jour ont pu changer le récapitulatif.
        Reload();
        return Task.CompletedTask;
    }

    internal bool IsProcessed(ImageTargets target) => target switch
    {
        ImageTargets.WinRE => Options.ServiceWinRE,
        ImageTargets.BootWinPE => Options is { Enabled: true, ProcessWinPE: true },
        _ => Options is { Enabled: true, ProcessSetup: true },
    };

    /// <summary>
    /// Active ou désactive une image. <c>bootImage.enabled</c> suit les deux index de boot.wim : activer l'un n'ajoute pas l'autre, dont le
    /// montage prendrait plusieurs minutes pour rien.
    /// </summary>
    internal void SetProcessed(ImageTargets target, bool isProcessed)
    {
        if (isProcessed == IsProcessed(target))
        {
            return;
        }

        Change(() =>
        {
            if (target == ImageTargets.WinRE)
            {
                Options.ServiceWinRE = isProcessed;
                return;
            }

            Options.ProcessWinPE = target == ImageTargets.BootWinPE ? isProcessed : IsProcessed(ImageTargets.BootWinPE);
            Options.ProcessSetup = target == ImageTargets.BootSetup ? isProcessed : Options.Enabled && Options.ProcessSetup;
            Options.Enabled = Options.ProcessWinPE || Options.ProcessSetup;
        });
    }

    /// <summary>Active le traitement de l'index 2, nécessaire au contournement.</summary>
    [RelayCommand]
    private void ProcessSetupImage() => SetProcessed(ImageTargets.BootSetup, true);

    [RelayCommand]
    private void GoTo(string? pageTypeName)
    {
        if (!string.IsNullOrEmpty(pageTypeName))
        {
            _messenger.Send(new NavigateToPageNamedRequest(pageTypeName));
        }
    }

    private void Change(Action write)
    {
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
        foreach (var row in Targets)
        {
            row.Refresh(Session.Preset);
        }
    }
}
