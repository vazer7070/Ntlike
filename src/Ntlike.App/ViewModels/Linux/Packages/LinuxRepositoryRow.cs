using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Dépôt déclaré dans l'image.</summary>
public sealed class LinuxRepositoryRow(LinuxInstalledRepository repository, Action<LinuxRepositoryRow, LinuxRepositoryState> choose) : ObservableObject
{
    private LinuxRepositoryState _state;

    public LinuxInstalledRepository Repository { get; } = repository;

    public string Name => Repository.Id;

    public string ToolTip => Repository.Name is { Length: > 0 } name && name != Repository.Id ? $"{name}\n{Repository.File}" : Repository.File;

    public string Address => Repository.Address;

    public string Suites => string.Join(' ', Repository.Suites);

    public string Components => string.Join(' ', Repository.Components);

    public IReadOnlyList<Choice<LinuxRepositoryState>> States { get; } =
        [new(LinuxRepositoryState.Enabled, "Actif"), new(LinuxRepositoryState.Disabled, "Désactivé"), new(LinuxRepositoryState.Removed, "Retiré")];

    public LinuxRepositoryState State
    {
        get => _state;
        set
        {
            if (value != _state)
            {
                choose(this, value);
            }
        }
    }

    /// <summary>Le preset change ce dépôt.</summary>
    public bool IsChanged => _state != LinuxRepositoryEdits.Original(Repository);

    internal void Show(LinuxRepositoryState state)
    {
        _state = state;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsChanged));
    }

    internal bool Matches(string search) =>
        new[] { Name, Repository.Name, Address, Suites, Components }.Any(t => t?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true);
}
