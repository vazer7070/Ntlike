using System.Globalization;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Registry;

/// <summary>Dossiers du menu Démarrer de Windows 11 : une valeur binaire, l'identifiant de chaque dossier à la suite.</summary>
public static class StartFolders
{
    /// <summary>Clé du menu Démarrer, propre à chaque utilisateur.</summary>
    public const string Key = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Start";

    public const string ValueName = "VisiblePlaces";

    /// <summary>Première build de Windows 11 : avant elle, le menu Démarrer ne lit pas cette valeur.</summary>
    public const int FirstBuild = 22000;

    private static readonly Dictionary<StartFolder, Guid> Identifiers = new()
    {
        [StartFolder.Settings] = new("52730886-51aa-4243-9f7b-2776584659d4"),
        [StartFolder.FileExplorer] = new("148a24bc-d60c-4289-a080-6ed9bba24882"),
        [StartFolder.Documents] = new("2d34d5ce-fa5a-4543-82f2-22e6eaf7773c"),
        [StartFolder.Downloads] = new("e367b32f-89de-4355-bfce-61f37b18a937"),
        [StartFolder.Music] = new("b00b0620-7f51-4c32-aa1e-34cc547f7315"),
        [StartFolder.Pictures] = new("383f07a0-e80a-4c80-b05a-86db845dbc4d"),
        [StartFolder.Videos] = new("42b3a5c5-7d86-42f4-80a4-93faca7a88b5"),
        [StartFolder.Network] = new("fe758144-080d-42ae-8bda-34ed97b66394"),
        [StartFolder.PersonalFolder] = new("74bdb04a-f94a-4f68-8bd6-4398071da8bc"),
    };

    /// <summary>Opération qui montre ces dossiers, dans l'ordre de Windows ; null si la liste est vide.</summary>
    public static RegistryOperation? Operation(IEnumerable<StartFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var bytes = folders.Where(Identifiers.ContainsKey).Distinct().Order().SelectMany(f => Identifiers[f].ToByteArray()).ToList();
        return bytes.Count == 0 ? null : new RegistryOperation
        {
            Key = Key,
            Name = ValueName,
            Type = RegistryValueType.Binary,
            Data = string.Join(',', bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture))),
        };
    }
}
