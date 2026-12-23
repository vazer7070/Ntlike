using CommunityToolkit.Mvvm.ComponentModel;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Snap ou application Flatpak de l'image.</summary>
public sealed partial class LinuxBundleRow : ObservableObject
{
    private readonly Action<LinuxBundleRow, bool> _choose;
    private bool _isRemoved;

    internal LinuxBundleRow(string id, string name, string detail, long size, Action<LinuxBundleRow, bool> choose)
    {
        (Id, Name, Detail, Size, _choose) = (id, name, detail, size, choose);
    }

    public string Id { get; }

    public string Name { get; }

    /// <summary>Canal ou environnement.</summary>
    public string Detail { get; }

    public long Size { get; }

    /// <summary>« Retiré par un groupe », « Inutile ».</summary>
    [ObservableProperty]
    private string _choice = string.Empty;

    public bool IsRemoved
    {
        get => _isRemoved;
        set
        {
            if (value != _isRemoved)
            {
                _choose(this, value);
            }
        }
    }

    internal void Show(bool isRemoved, string choice)
    {
        _isRemoved = isRemoved;
        Choice = choice;
        OnPropertyChanged(nameof(IsRemoved));
    }
}
