namespace Ntlike.Core.Tests.Presets;

/// <summary>Accès aux fichiers du dépôt (schéma publié, exemples, documentation) depuis les tests.</summary>
internal static class PresetTestFiles
{
    private static readonly Lazy<string> RootPath = new(FindRoot);

    /// <summary>Racine du dépôt (dossier contenant <c>Ntlike.sln</c>).</summary>
    public static string Root => RootPath.Value;

    public static string InRepo(params string[] parts) => Path.Combine([Root, .. parts]);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ntlike.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Racine du dépôt introuvable (Ntlike.sln) depuis " + AppContext.BaseDirectory);
    }
}
