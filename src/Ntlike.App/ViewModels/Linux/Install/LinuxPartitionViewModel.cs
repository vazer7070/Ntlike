using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Install;

namespace Ntlike.App.ViewModels.Linux.Install;

/// <summary>Partition du tableau ; les réglages rares sont sur une seconde ligne.</summary>
public sealed partial class LinuxPartitionViewModel : ObservableObject
{
    private readonly LinuxPartition _partition;
    private readonly Action _changed;
    private readonly TypedTexts _typed = new();
    private string _size;
    private string _disk;

    /// <summary>Seconde ligne montrée.</summary>
    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private FieldIssue? _issue;

    public LinuxPartitionViewModel(LinuxPartition partition, Action changed)
    {
        _partition = partition ?? throw new ArgumentNullException(nameof(partition));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _size = Text(partition.Megabytes);
        _disk = Text(partition.Disk);
        _isExpanded = partition.Keep || partition.Device is not null || partition.Name is not null || partition.Options is not null || partition.Disk != 1 || partition.Lvm is not null;
    }

    internal LinuxPartition Model => _partition;

    public IReadOnlyList<string> Mounts { get; } = ["/", "/home", "/var", "/var/log", "/srv", "/opt", "/tmp", "/boot", "/boot/efi", "swap"];

    public IReadOnlyList<string> FileSystems => LinuxInstallViewModel.FileSystems;

    public IReadOnlyList<Choice<string>> LvmStates { get; } = [new("auto", "Selon le disque"), new("yes", "Oui"), new("no", "Non")];

    public string Mount
    {
        get => _partition.Mount;
        set => Set(_partition.Mount, value?.Trim() ?? string.Empty, v => _partition.Mount = v, nameof(Mount));
    }

    /// <summary>Taille en Mo ; vide : tout le reste. Une unité est acceptée (« 20 Go »).</summary>
    public string Size
    {
        get => _size;
        set
        {
            if (SetProperty(ref _size, value ?? string.Empty))
            {
                if (TryRead(_size, out var size))
                {
                    Write(_partition.Megabytes, size, v => _partition.Megabytes = v);
                }

                OnPropertyChanged(nameof(IsSizeInvalid));
            }
        }
    }

    /// <summary>Saisie illisible : la partition garde sa taille.</summary>
    public bool IsSizeInvalid => !TryRead(_size, out _);

    public string? FileSystem
    {
        get => _partition.FileSystem;
        set => Set(_partition.FileSystem, Clean(value), v => _partition.FileSystem = v, nameof(FileSystem));
    }

    public string? Label
    {
        get => _typed.Show(_partition.Label);
        set => Set(_partition.Label, _typed.Keep(value, Clean(value)), v => _partition.Label = v, nameof(Label));
    }

    public string? Options
    {
        get => _typed.Show(_partition.Options);
        set => Set(_partition.Options, _typed.Keep(value, Clean(value)), v => _partition.Options = v, nameof(Options));
    }

    /// <summary>Partition existante : numéro, étiquette ou UUID.</summary>
    public string? Device
    {
        get => _typed.Show(_partition.Device);
        set => Set(_partition.Device, _typed.Keep(value, Clean(value)), v => _partition.Device = v, nameof(Device));
    }

    /// <summary>Garde son contenu.</summary>
    public bool Keep
    {
        get => _partition.Keep;
        set => Set(_partition.Keep, value, v => _partition.Keep = v, nameof(Keep));
    }

    /// <summary>Nom du volume logique.</summary>
    public string? VolumeName
    {
        get => _typed.Show(_partition.Name);
        set => Set(_partition.Name, _typed.Keep(value, Clean(value)), v => _partition.Name = v, nameof(VolumeName));
    }

    /// <summary>Numéro du disque ; vide : le premier.</summary>
    public string Disk
    {
        get => _disk;
        set
        {
            if (SetProperty(ref _disk, value ?? string.Empty))
            {
                if (TryReadDisk(_disk, out var disk))
                {
                    Write(_partition.Disk, disk, v => _partition.Disk = v);
                }

                OnPropertyChanged(nameof(IsDiskInvalid));
            }
        }
    }

    /// <summary>Saisie illisible : la partition garde son disque.</summary>
    public bool IsDiskInvalid => !TryReadDisk(_disk, out _);

    public string Lvm
    {
        get => _partition.Lvm switch { true => "yes", false => "no", null => "auto" };
        set => Set(_partition.Lvm, value switch { "yes" => true, "no" => false, _ => null }, v => _partition.Lvm = v, nameof(Lvm));
    }

    /// <summary>Taille écrite en Mo, ou suivie de « Go » ou « To ».</summary>
    internal static bool TryRead(string text, out int? megabytes)
    {
        megabytes = null;
        var value = text.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("\u00A0", string.Empty, StringComparison.Ordinal).Replace(',', '.').ToUpperInvariant().TrimEnd('O', 'B');
        if (value.Length == 0)
        {
            return true;
        }

        var factor = value[^1] switch { 'T' => 1024 * 1024, 'G' => 1024, 'M' => 1, _ => 0 };
        if (!double.TryParse(factor == 0 ? value : value[..^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) || (number *= Math.Max(factor, 1)) is < 1 or > int.MaxValue)
        {
            return false;
        }

        megabytes = (int)Math.Round(number);
        return true;
    }

    private static bool TryReadDisk(string text, out int disk)
    {
        disk = 1;
        return string.IsNullOrWhiteSpace(text) || (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out disk) && disk > 0);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Text(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private void Set<T>(T current, T value, Action<T> write, string property)
    {
        if (Write(current, value, write))
        {
            OnPropertyChanged(property);
        }
    }

    private bool Write<T>(T current, T value, Action<T> write)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return false;
        }

        write(value);
        _changed();
        return true;
    }
}

/// <summary>Tableau de partitions du preset.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Install.LinuxPartitionsView</c>.</remarks>
public sealed partial class LinuxPartitionsViewModel : ObservableObject
{
    private readonly Func<List<LinuxPartition>> _list;
    private readonly Action _changed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private IReadOnlyList<LinuxPartitionViewModel> _rows = [];

    [ObservableProperty]
    private bool _isVisible = true;

    /// <summary>Remarque de la liste entière.</summary>
    [ObservableProperty]
    private FieldIssue? _issue;

    public LinuxPartitionsViewModel(Func<List<LinuxPartition>> list, Action changed)
    {
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Load();
    }

    /// <summary>Relit le preset ; les lignes qui n'ont pas changé restent les mêmes.</summary>
    public void Load() => Rows = [.. _list().Select(p => Rows.FirstOrDefault(r => ReferenceEquals(r.Model, p)) ?? new LinuxPartitionViewModel(p, _changed))];

    /// <summary>Montre les remarques du moteur, rangées sous <paramref name="path"/>.</summary>
    internal void Show(IReadOnlyDictionary<string, FieldIssue> issues, string path)
    {
        Issue = issues.GetValueOrDefault(path);
        for (var i = 0; i < Rows.Count; i++)
        {
            var place = $"{path}[{i}]";
            Rows[i].Issue = FieldIssue.Worst(issues.Where(p => p.Key == place || p.Key.StartsWith(place + ".", StringComparison.Ordinal)).Select(p => (FieldIssue?)p.Value));
        }
    }

    /// <summary>La première liste est celle qu'il faut au moins ; la partition suivante est vide.</summary>
    [RelayCommand]
    private void Add()
    {
        var list = _list();
        list.AddRange(list.Count == 0 ? [new LinuxPartition { Mount = "/" }, new LinuxPartition { Mount = "/home", Megabytes = 20480 }] : [new LinuxPartition { Megabytes = 1024 }]);
        Changed();
    }

    [RelayCommand]
    private void Remove(LinuxPartitionViewModel? row)
    {
        if (row is not null && _list().Remove(row.Model))
        {
            Changed();
        }
    }

    private bool CanMoveUp(LinuxPartitionViewModel? row) => row is not null && _list().IndexOf(row.Model) > 0;

    private bool CanMoveDown(LinuxPartitionViewModel? row) => row is not null && _list() is var list && list.IndexOf(row.Model) is >= 0 and var index && index < list.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp(LinuxPartitionViewModel? row) => Move(row, -1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown(LinuxPartitionViewModel? row) => Move(row, 1);

    private void Move(LinuxPartitionViewModel? row, int offset)
    {
        var list = _list();
        var index = row is null ? -1 : list.IndexOf(row.Model);
        if (index < 0 || index + offset < 0 || index + offset >= list.Count)
        {
            return;
        }

        (list[index], list[index + offset]) = (list[index + offset], list[index]);
        Changed();
    }

    private void Changed()
    {
        Load();
        _changed();
    }
}
