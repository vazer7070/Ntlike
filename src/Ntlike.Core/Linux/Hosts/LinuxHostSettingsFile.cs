using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Réglages du système Linux gardés pour l'utilisateur : propriété <c>linux</c> du fichier de réglages de l'application, que la ligne de
/// commande lit et change aussi.
/// </summary>
/// <param name="path">Fichier ; null : <c>%APPDATA%\NTLike\settings.json</c>.</param>
public sealed class LinuxHostSettingsFile(string? path = null)
{
    private const string Property = "linux";

    public string Path { get; } = path ?? UserSettingsFile.DefaultPath;

    /// <summary>Réglages gardés, ou réglages par défaut.</summary>
    public LinuxHostSettings Load() => UserSettingsFile.Read<LinuxHostSettings>(Path, Property) ?? new LinuxHostSettings();

    /// <summary>Garde ces réglages ; les autres propriétés du fichier restent.</summary>
    public void Save(LinuxHostSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        UserSettingsFile.Write(Path, Property, settings);
    }
}
