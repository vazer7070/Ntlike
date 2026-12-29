using Ntlike.Core.Serialization;

namespace Ntlike.Core.Assistants;

/// <summary>Droits qu'une personne a donnés à une application qui se sert de <c>ntlike mcp</c>.</summary>
public sealed class AssistantAccess
{
    /// <summary>Nom donné par la personne.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>L'application peut changer un preset, construire et agir sur FOG ; sinon elle ne fait que lire.</summary>
    public bool AllowChanges { get; set; }

    /// <summary>L'application lit aussi les noms, les comptes, les adresses et les dossiers d'un preset.</summary>
    public bool ShowNames { get; set; }
}

/// <summary>Droits gardés pour l'utilisateur : propriété <c>assistants</c> du fichier de réglages de l'application.</summary>
/// <param name="path">Fichier ; null : <c>%APPDATA%\NTLike\settings.json</c>.</param>
public sealed class AssistantAccessFile(string? path = null)
{
    /// <summary>Propriété du fichier de réglages ; l'interface, qui le réécrit en entier, la recopie telle quelle.</summary>
    public const string Property = "assistants";

    public string Path { get; } = path ?? UserSettingsFile.DefaultPath;

    public IReadOnlyList<AssistantAccess> Load() => UserSettingsFile.Read<List<AssistantAccess>>(Path, Property) ?? [];

    /// <summary>Droits de cette application, ou null si elle n'est pas connue.</summary>
    public AssistantAccess? Find(string name) => Load().FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ajoute l'application, ou remplace ses droits.</summary>
    public void Save(AssistantAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentException.ThrowIfNullOrWhiteSpace(access.Name);
        UserSettingsFile.Write(Path, Property, Load().Where(a => !string.Equals(a.Name, access.Name, StringComparison.OrdinalIgnoreCase)).Append(access).ToList());
    }

    /// <returns>Faux si l'application n'était pas connue.</returns>
    public bool Remove(string name)
    {
        var all = Load();
        var kept = all.Where(a => !string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (kept.Count == all.Count)
        {
            return false;
        }

        UserSettingsFile.Write(Path, Property, kept);
        return true;
    }
}
