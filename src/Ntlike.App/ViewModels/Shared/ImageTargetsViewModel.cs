using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Choix des images ciblées (installation, WinRE, boot.wim) pour un élément du preset (mise à jour, source de pilotes...).
/// Lit et écrit la valeur par accesseurs : l'élément du preset reste la seule source de vérité.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Shared.ImageTargetsView</c> (cases à cocher en ligne).</remarks>
public sealed class ImageTargetsViewModel : ObservableObject
{
    private readonly Func<ImageTargets> _get;
    private readonly Action<ImageTargets> _set;
    private readonly Action _changed;

    /// <param name="get">Lecture de la valeur dans le preset.</param>
    /// <param name="set">Écriture de la valeur dans le preset.</param>
    /// <param name="changed">Appelé après chaque modification (ex. <c>session.MarkDirty</c>).</param>
    public ImageTargetsViewModel(Func<ImageTargets> get, Action<ImageTargets> set, Action changed)
    {
        _get = get ?? throw new ArgumentNullException(nameof(get));
        _set = set ?? throw new ArgumentNullException(nameof(set));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    /// <summary>Valeur courante.</summary>
    public ImageTargets Value => _get();

    /// <summary>Image d'installation (install.wim).</summary>
    public bool Install
    {
        get => Has(ImageTargets.Install);
        set => Set(ImageTargets.Install, value);
    }

    /// <summary>Environnement de récupération (Winre.wim).</summary>
    public bool WinRE
    {
        get => Has(ImageTargets.WinRE);
        set => Set(ImageTargets.WinRE, value);
    }

    /// <summary>boot.wim index 1 (Windows PE).</summary>
    public bool BootWinPE
    {
        get => Has(ImageTargets.BootWinPE);
        set => Set(ImageTargets.BootWinPE, value);
    }

    /// <summary>boot.wim index 2 (programme d'installation).</summary>
    public bool BootSetup
    {
        get => Has(ImageTargets.BootSetup);
        set => Set(ImageTargets.BootSetup, value);
    }

    /// <summary>Aucune cible : l'élément ne sera appliqué nulle part (avertissement affiché).</summary>
    public bool IsEmpty => _get() == ImageTargets.None;

    /// <summary>Résumé français (ex. « Installation, WinRE »).</summary>
    public string Summary => Describe(_get());

    /// <summary>Description française d'une combinaison de cibles.</summary>
    public static string Describe(ImageTargets targets)
    {
        if (targets == ImageTargets.None)
        {
            return "Aucune image";
        }

        var parts = new List<string>();
        if (targets.HasFlag(ImageTargets.Install))
        {
            parts.Add("Installation");
        }

        if (targets.HasFlag(ImageTargets.WinRE))
        {
            parts.Add("WinRE");
        }

        if (targets.HasFlag(ImageTargets.BootWinPE))
        {
            parts.Add("WinPE (boot.wim 1)");
        }

        if (targets.HasFlag(ImageTargets.BootSetup))
        {
            parts.Add("Installation de Windows (boot.wim 2)");
        }

        return string.Join(", ", parts);
    }

    /// <summary>Relit la valeur (après remplacement de l'élément ou du preset).</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    private bool Has(ImageTargets flag) => (_get() & flag) == flag;

    private void Set(ImageTargets flag, bool value)
    {
        var current = _get();
        var updated = value ? current | flag : current & ~flag;
        if (updated == current)
        {
            return;
        }

        _set(updated);
        _changed();
        OnPropertyChanged(string.Empty);
    }
}
