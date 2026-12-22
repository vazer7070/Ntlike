using System.Windows;

namespace Ntlike.Gui.Dialogs;

/// <summary>Placement des boîtes de dialogue.</summary>
internal static class DialogPlacement
{
    /// <summary>Centre la boîte sur sa fenêtre propriétaire, ou sur l'écran s'il n'y en a pas (ou si elle n'est pas affichée).</summary>
    public static void PlaceOver(this Window dialog, Window? owner)
    {
        // WPF refuse comme propriétaire une fenêtre qui n'a jamais été affichée.
        if (owner is { IsLoaded: true } && !ReferenceEquals(owner, dialog))
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }
}
