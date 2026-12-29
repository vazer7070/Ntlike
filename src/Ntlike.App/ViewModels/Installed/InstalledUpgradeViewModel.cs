using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Installed;

/// <summary>Onglet « Mettre à niveau » : contrôler puis lancer le Setup d'un support, en gardant applications et fichiers.</summary>
public sealed partial class InstalledUpgradeViewModel : ObservableObject
{
    private readonly InstalledContext _context;
    private readonly TypedTexts _typed = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckText))]
    private UpgradeCheck? _lastCheck;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultText))]
    [NotifyPropertyChangedFor(nameof(ResultDetails))]
    private UpgradeResult? _result;

    /// <summary>Refait la version déjà installée.</summary>
    [ObservableProperty]
    private bool _force;

    public InstalledUpgradeViewModel(InstalledContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        context.Changed += (_, _) => Notify();
        context.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstalledContext.Windows))
            {
                (LastCheck, Result) = (null, null);
            }
        };
        context.Session.PresetReplaced += (_, _) =>
        {
            LastCheck = null;
            OnPropertyChanged(string.Empty);
            Notify();
        };
    }

    public IReadOnlyList<Choice<UpgradeDownloads>> DownloadChoices { get; } = Choices.ForEnum<UpgradeDownloads>(d => d switch
    {
        UpgradeDownloads.Enable => "Mises à jour et pilotes",
        UpgradeDownloads.Disable => "Rien",
        UpgradeDownloads.NoDrivers => "Mises à jour, sans pilotes",
        UpgradeDownloads.NoLcu => "Pilotes, sans la cumulative",
        _ => "Ni pilotes, ni cumulative",
    });

    public IReadOnlyList<Choice<UpgradeBitLocker>> BitLockerChoices { get; } = Choices.ForEnum<UpgradeBitLocker>(b => b switch
    {
        UpgradeBitLocker.TryKeepActive => "Gardé si possible",
        UpgradeBitLocker.AlwaysSuspend => "Suspendu",
        _ => "Gardé, quitte à échouer",
    });

    public InstalledContext Context => _context;

    private UpgradeOptions Options => _context.Session.Preset.Deployment.Upgrade;

    public string? Media
    {
        get => _typed.Show(Options.Media);
        set
        {
            var text = _typed.Keep(value, PresetPathResolver.Clean(value));
            if (Set(Options.Media, text, v => Options.Media = v))
            {
                LastCheck = null;
                Notify();
            }
        }
    }

    public string? Arguments
    {
        get => _typed.Show(Options.Arguments);
        set => Set(Options.Arguments, _typed.Keep(value, string.IsNullOrWhiteSpace(value) ? null : value.Trim()), v => Options.Arguments = v);
    }

    public UpgradeDownloads Downloads
    {
        get => Options.Downloads;
        set => Set(Options.Downloads, value, v => Options.Downloads = v);
    }

    public UpgradeBitLocker BitLocker
    {
        get => Options.BitLocker;
        set => Set(Options.BitLocker, value, v => Options.BitLocker = v);
    }

    public bool IgnoreWarnings
    {
        get => Options.IgnoreWarnings;
        set => Set(Options.IgnoreWarnings, value, v => Options.IgnoreWarnings = v);
    }

    public bool AllowUnsupportedHardware
    {
        get => Options.AllowUnsupportedHardware;
        set => Set(Options.AllowUnsupportedHardware, value, v => Options.AllowUnsupportedHardware = v);
    }

    public bool ApplyPreset
    {
        get => Options.ApplyPreset;
        set => Set(Options.ApplyPreset, value, v => Options.ApplyPreset = v);
    }

    /// <summary>Avec les réglages personnels des comptes existants.</summary>
    public bool ApplyToUsers
    {
        get => Options.ApplyToUsers;
        set => Set(Options.ApplyToUsers, value, v => Options.ApplyToUsers = v);
    }

    /// <summary>Snapin publié dans FOG avec l'image.</summary>
    public bool PublishSnapin
    {
        get => Options.Enabled;
        set => Set(Options.Enabled, value, v => Options.Enabled = v);
    }

    public string? CheckText => LastCheck is { } check ? Describe(check) + (check.IsBlocked ? " : impossible" : " : possible") : null;

    private static string Describe(UpgradeCheck check) =>
        $"{check.From} vers {EditionChoices.ProductName(check.Edition, int.TryParse(check.Version.Split('.')[0], out var build) ? build : 0)} {check.Version}";

    public ObservableCollection<UpgradeFinding> Findings { get; } = [];

    public string? ResultText => Result?.Text;

    public string? ResultDetails => Result is { } result
        ? string.Join('\n', new[] { result.Advice }.Concat(result.Details).Append(result.Logs).Where(t => t.Length > 0)) is { Length: > 0 } text ? text : null
        : null;

    private bool CanCheck => _context.IsOnlineReady && !string.IsNullOrWhiteSpace(Options.Media);

    private bool CanReadResult => _context.IsOnlineReady;

    partial void OnLastCheckChanged(UpgradeCheck? value)
    {
        Findings.Clear();
        foreach (var finding in value?.Findings.OrderByDescending(f => f.Severity) ?? Enumerable.Empty<UpgradeFinding>())
        {
            Findings.Add(finding);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAsync() => ReadAsync("Contrôle du support…", scan: false);

    /// <summary>Analyse de Setup lui-même, sans rien installer.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task ScanAsync() => ReadAsync("Analyse par Setup…", scan: true);

    [RelayCommand(CanExecute = nameof(CanReadResult))]
    private Task ReadResultAsync() => _context.Operation.RunAsync("Lecture des journaux…", "Dernière mise à niveau", async (_, token) =>
        Result = await _context.Host.ReadUpgradeAsync(_context.Build.Layout, token).ConfigureAwait(true));

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task SimulateAsync() => RunAsync("Simuler", whatIf: true);

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task UpgradeAsync() => RunAsync("Mettre à niveau", whatIf: false);

    [RelayCommand]
    private void ChooseMedia()
    {
        if (_context.Dialogs.OpenFile("Support d'installation", "Supports (*.iso;setup.exe)|*.iso;setup.exe") is { } path)
        {
            Media = path.EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase) ? Core.Utilities.WinPath.GetDirectoryName(path) ?? path : path;
        }
    }

    /// <summary>Script de mise à niveau, à poser sur un partage, avec celui du preset s'il est appliqué.</summary>
    [RelayCommand]
    private void ExportScript()
    {
        if (_context.Dialogs.SaveFile("Exporter le script", "Script PowerShell (*.ps1)|*.ps1", InstalledUpgrade.FileName) is { } path)
        {
            foreach (var (file, content) in InstalledUpgrade.Export(_context.Session.Preset, path, PhysicalPlanInputs.Instance))
            {
                if (!_context.WriteFile("Exporter le script", file, content))
                {
                    return;
                }
            }
        }
    }

    private Task<bool> ReadAsync(string message, bool scan) => _context.Operation.RunAsync(message, "Contrôler", async (_, token) =>
        LastCheck = await _context.Host.CheckUpgradeAsync(Options, scan, _context.Build.Layout, token).ConfigureAwait(true));

    private async Task RunAsync(string title, bool whatIf)
    {
        // Un support jamais contrôlé l'est d'abord : l'accord porte sur ce qui va se passer.
        if (LastCheck is null && !await ReadAsync("Contrôle du support…", scan: false).ConfigureAwait(true))
        {
            return;
        }

        var check = LastCheck!;
        var plan = InstalledUpgrade.Plan(_context.Windows!, _context.Session.Preset, _context.PresetRequest(), _context.Build.Tools, force: Force, check: check);
        await _context.RunAsync(title, plan, whatIf, $"{Describe(check)}. Applications et fichiers sont gardés.").ConfigureAwait(true);
    }

    private bool Set<T>(T current, T value, Action<T> apply, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return false;
        }

        apply(value);
        _context.Session.MarkDirty();
        OnPropertyChanged(property);
        return true;
    }

    private void Notify()
    {
        CheckCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
        ReadResultCommand.NotifyCanExecuteChanged();
        SimulateCommand.NotifyCanExecuteChanged();
        UpgradeCommand.NotifyCanExecuteChanged();
    }
}
