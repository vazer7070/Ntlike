using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Noms, motifs et chemins écrits à la main.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxPackageListsView</c>.</remarks>
public sealed class LinuxPackageListsViewModel
{
    public LinuxPackageListsViewModel(LinuxPackageChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        Removed = Create("Retirer", "Aucun paquet", p => p.Remove);
        Alone = Create("Retirer seuls", "Aucun paquet", p => p.RemoveOnly);
        Kept = Create("Garder", "Aucun paquet", p => p.Keep);
        Blocked = Create("Bloquer", "Aucun paquet", p => p.Block);
        Held = Create("Garder à leur version", "Aucun paquet", p => p.Hold);
        Files = Create("Fichiers à effacer", "Aucun fichier", p => p.ExcludeFiles);
        All = [Removed, Alone, Kept, Blocked, Held, Files];
        choices.OptionsChanged += (_, _) =>
        {
            foreach (var list in All)
            {
                list.Reload(choices);
            }
        };

        LinuxLines Create(string header, string empty, Func<LinuxPackageOptions, List<string>> list) => new(choices, header, empty, o => list(o.Packages));
    }

    public LinuxLines Removed { get; }

    public LinuxLines Alone { get; }

    public LinuxLines Kept { get; }

    public LinuxLines Blocked { get; }

    public LinuxLines Held { get; }

    public LinuxLines Files { get; }

    private IReadOnlyList<LinuxLines> All { get; }
}
