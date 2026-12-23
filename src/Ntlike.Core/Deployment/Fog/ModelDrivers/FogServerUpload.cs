namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Envoi par un dossier d'attente du serveur, qu'un envoi interrompu retrouve.</summary>
internal static class FogServerUpload
{
    private static readonly TimeSpan DatePrecision = TimeSpan.FromSeconds(2);

    /// <summary>Vrai si le serveur a déjà ce fichier : même taille, même date.</summary>
    public static bool Has(IReadOnlyDictionary<string, FogServerFile> known, string path, long length, DateTime modifiedUtc) =>
        known.TryGetValue(path, out var there) && there.Length == length && (there.ModifiedUtc - modifiedUtc).Duration() <= DatePrecision;

    /// <summary>Contenu d'un dossier du serveur, par chemin.</summary>
    public static async Task<IReadOnlyDictionary<string, FogServerFile>> ReadAsync(IFogServerShell shell, string directory, CancellationToken cancellationToken) =>
        (await shell.ListAsync(directory, cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.RelativePath, StringComparer.Ordinal);
}
