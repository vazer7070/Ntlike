namespace Ntlike.App.Services.Deploy;

/// <summary>Ouverture d'un dossier dans l'Explorateur, l'échec étant montré à l'utilisateur.</summary>
internal static class WdsFolders
{
    public static void Open(IShellService shell, IDialogService dialogs, string folder)
    {
        try
        {
            shell.OpenFolder(folder);
        }
        catch (InvalidOperationException ex)
        {
            dialogs.ShowError("Ouvrir le dossier", ex.Message);
        }
    }
}
