using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Linux;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux.Source;

/// <summary>
/// Choix du système dont les pages montrent le contenu (<see cref="LinuxContents.Target"/>), visible seulement s'il y en a plusieurs.
/// Toute page qui lit l'image peut l'afficher.
/// </summary>
public sealed class LinuxTargetPickerViewModel : ObservableObject
{
    private readonly LinuxContents _contents;

    public LinuxTargetPickerViewModel(LinuxContents contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        _contents = contents;
        contents.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LinuxContents.Targets))
            {
                OnPropertyChanged(nameof(Targets));
                OnPropertyChanged(nameof(IsVisible));
            }

            OnPropertyChanged(nameof(Target));
        };
    }

    public IReadOnlyList<LinuxTarget> Targets => _contents.Targets;

    public LinuxTarget? Target
    {
        get => _contents.Target;
        set
        {
            // La liste propose null pendant qu'elle se reconstruit.
            if (value is not null)
            {
                _contents.Target = value;
            }
        }
    }

    public bool IsVisible => Targets.Count > 1;
}
