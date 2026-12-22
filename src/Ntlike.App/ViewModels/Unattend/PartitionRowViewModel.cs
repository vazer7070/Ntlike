using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Partition du découpage manuel.</summary>
public sealed class PartitionRowViewModel : ObservableObject
{
    private readonly Action<PartitionRowViewModel> _edited;
    private ManualPartition _partition;
    private string _size;

    public PartitionRowViewModel(ManualPartition partition, Action<PartitionRowViewModel> edited)
    {
        _partition = partition ?? throw new ArgumentNullException(nameof(partition));
        _edited = edited ?? throw new ArgumentNullException(nameof(edited));
        _size = partition.SizeMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public static IReadOnlyList<Choice<PartitionKind>> AllKinds => UnattendText.PartitionKinds;

    public static IReadOnlyList<Choice<string?>> AllFormats => UnattendText.Formats;

    public IReadOnlyList<Choice<PartitionKind>> Kinds => AllKinds;

    public IReadOnlyList<Choice<string?>> Formats => AllFormats;

    /// <summary>Le système de fichiers et la taille habituels du type sont proposés avec lui.</summary>
    public PartitionKind Kind
    {
        get => _partition.Kind;
        set
        {
            if (value == _partition.Kind)
            {
                return;
            }

            var next = _partition with { Kind = value, TypeId = null };
            next = value switch
            {
                PartitionKind.Efi => next with { Format = "FAT32", SizeMb = next.SizeMb ?? 300, IsWindows = false, IsActive = false, Letter = null },
                PartitionKind.Msr => next with { Format = null, Label = null, SizeMb = 16, IsWindows = false, IsActive = false, Letter = null },
                PartitionKind.Extended => next with { Format = null, Label = null, IsWindows = false, IsActive = false, Letter = null },
                _ => next with { Format = next.Format is null or "FAT32" ? "NTFS" : next.Format },
            };
            _size = next.SizeMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            Set(next);
        }
    }

    /// <summary>Taille en Mo ; vide : reste du disque.</summary>
    public string Size
    {
        get => _size;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _size, text))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                Set(_partition with { SizeMb = null });
            }
            else if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0)
            {
                Set(_partition with { SizeMb = size });
            }

            OnPropertyChanged(nameof(IsSizeInvalid));
        }
    }

    /// <summary>Saisie illisible : la partition garde sa taille précédente.</summary>
    public bool IsSizeInvalid => _size.Trim() != (_partition.SizeMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

    public bool UsesRest => _partition.SizeMb is null;

    public string? Format
    {
        get => _partition.Format;
        set => Set(_partition with { Format = value });
    }

    public string? Label
    {
        get => _partition.Label;
        set => Set(_partition with { Label = string.IsNullOrWhiteSpace(value) ? null : value });
    }

    public string? Letter
    {
        get => _partition.Letter;
        set => Set(_partition with { Letter = string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd(':').ToUpperInvariant() });
    }

    /// <summary>Partition de démarrage d'un disque MBR.</summary>
    public bool IsActive
    {
        get => _partition.IsActive;
        set => Set(_partition with { IsActive = value });
    }

    public bool IsWindows
    {
        get => _partition.IsWindows;
        set => Set(_partition with { IsWindows = value });
    }

    /// <summary>Une partition MSR ou étendue n'est ni formatée ni nommée.</summary>
    public bool HasVolume => Kind is not (PartitionKind.Msr or PartitionKind.Extended);

    public ManualPartition ToPartition() => _partition;

    /// <summary>Une autre partition reçoit Windows.</summary>
    internal void ClearWindows()
    {
        if (_partition.IsWindows)
        {
            _partition = _partition with { IsWindows = false };
            OnPropertyChanged(nameof(IsWindows));
        }
    }

    private void Set(ManualPartition partition)
    {
        if (partition == _partition)
        {
            return;
        }

        _partition = partition;
        OnPropertyChanged(string.Empty);
        _edited(this);
    }
}
