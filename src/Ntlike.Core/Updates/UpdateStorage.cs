using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;

namespace Ntlike.Core.Updates;

/// <summary>Place occupée par les mises à jour gardées, en octets.</summary>
/// <param name="Downloads">Mises à jour téléchargées (<c>Updates</c> de l'espace de travail).</param>
/// <param name="Extracted">Paquets extraits, communs aux presets.</param>
/// <param name="Images">Éditions gardées après leurs mises à jour.</param>
public sealed record UpdateStorageSize(long Downloads, long Extracted, long Images)
{
    public long Total => Downloads + Extracted + Images;
}

/// <summary>Fichiers gardés d'une construction à l'autre pour les mises à jour : tous se refont ou se téléchargent de nouveau.</summary>
/// <param name="cache">Paquets extraits.</param>
/// <param name="time">Horloge.</param>
public sealed class UpdateStorage(PackageCache cache, TimeProvider? time = null)
{
    public UpdateStorageSize Read(string workspaceRoot) => new(
        UpdateStore.All(workspaceRoot).SelectMany(s => s.Read()).Sum(u => u.Files.Sum(f => f.Size)),
        cache.Size,
        ServicedImages.List(workspaceRoot).Sum(i => i.Bytes));

    /// <summary>Supprime tout, ou ce qui n'a pas servi depuis une durée.</summary>
    /// <returns>Place libérée.</returns>
    public UpdateStorageSize Clear(string workspaceRoot, TimeSpan? age = null)
    {
        var limit = age is { } old ? (time ?? TimeProvider.System).GetUtcNow() - old : (DateTimeOffset?)null;
        return new UpdateStorageSize(
            UpdateStore.All(workspaceRoot).Sum(s => s.Remove(limit)),
            age is null ? cache.Clear() : cache.Clean(age),
            ServicedImages.Clear(workspaceRoot, age, time));
    }
}
