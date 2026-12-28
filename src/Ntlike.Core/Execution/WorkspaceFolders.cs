using System.Runtime.Versioning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Droits des dossiers où NTLike écrit ses scripts, ses images et ses fichiers à mots de passe.</summary>
public static class WorkspaceFolders
{
    /// <summary>Dossiers de NTLike dans l'espace de travail ; ce que l'utilisateur y ajoute d'autre garde ses droits.</summary>
    public static IReadOnlyList<string> Names { get; } =
        ["Logs", "Temp", "Media", "Mount", "Scratch", "Output", "Images", "Updates", "Drivers", "Software", "Capture", "Constructions"];

    /// <summary>Crée un dossier, réservé aux administrateurs sous Windows ; un dossier déjà présent garde ses droits.</summary>
    /// <remarks>Les droits vont au premier dossier créé : l'espace de travail entier s'il n'existait pas.</remarks>
    public static void Create(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (OperatingSystem.IsWindows())
        {
            FolderRights.Create(path);
        }
        else
        {
            Directory.CreateDirectory(path);
        }
    }

    /// <summary>
    /// Crée, avant un téléchargement, le dossier de NTLike qui contiendra ce chemin ; sans effet hors de l'espace de travail, où l'utilisateur
    /// choisit ses droits. Un échec n'est pas signalé : l'écriture qui suit en donne la raison.
    /// </summary>
    public static void Prepare(string path, string workspaceRoot)
    {
        if (!OperatingSystem.IsWindows() || FolderOf(new WorkspaceLayout(workspaceRoot), path) is not { } folder)
        {
            return;
        }

        try
        {
            FolderRights.Create(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Voir l'écriture qui suit.
        }
    }

    /// <summary>Dossier de NTLike qui contient ce chemin, ou null (<c>C:\NTLike\Temp</c> pour <c>C:\NTLike\Temp\Scripts\a.ps1</c>).</summary>
    internal static string? FolderOf(WorkspaceLayout layout, string path) =>
        Names.Select(name => WinPath.Combine(layout.Root, name)).FirstOrDefault(folder => WinPath.IsUnder(path, folder));
}

/// <content>API réservées à Windows.</content>
[SupportedOSPlatform("windows")]
public static partial class FolderRights;
