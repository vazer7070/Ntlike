using System.Text.Json;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.Protections;

/// <summary>État d'une fonction protégée dans l'image construite.</summary>
public enum ProtectionState
{
    /// <summary>Tout ce que contenait l'image d'origine est encore là.</summary>
    Complete,

    /// <summary>Un élément de l'image d'origine a disparu ou a été désactivé.</summary>
    Incomplete,

    /// <summary>L'image d'origine n'avait rien de cette fonction.</summary>
    Absent,

    /// <summary>Présente, sans image d'origine à laquelle la comparer.</summary>
    Present,
}

/// <summary>Élément qu'une fonction protégée a perdu.</summary>
/// <param name="List">Nature de l'élément.</param>
/// <param name="Name">Nom dans l'image.</param>
/// <param name="Disabled">Encore présent, mais désactivé.</param>
public sealed record MissingProtectedItem(RemovalList List, string Name, bool Disabled)
{
    public override string ToString() => Disabled ? Name + " (désactivé)" : Name;
}

/// <summary>Résultat du contrôle d'une fonction protégée.</summary>
/// <param name="Id">Identifiant du catalogue.</param>
/// <param name="Name">Nom affiché.</param>
/// <param name="State">État constaté.</param>
public sealed record ProtectedFunctionResult(string Id, string Name, ProtectionState State)
{
    /// <summary>Nombre d'éléments de la fonction dans l'image.</summary>
    public int ItemCount { get; init; }

    public IReadOnlyList<MissingProtectedItem> Missing { get; init; } = [];

    /// <summary>Listes de la fonction que l'image n'a pas laissé lire.</summary>
    public IReadOnlyList<RemovalList> Unread { get; init; } = [];

    /// <summary>Capacités et fonctionnalités que l'image connaît sans qu'elles soient installées.</summary>
    public IReadOnlyList<string> NotInstalled { get; init; } = [];

    /// <summary>Éléments que les retraits du preset auraient pris.</summary>
    public IReadOnlyList<string> Kept { get; init; } = [];

    /// <summary>Résultat en une phrase.</summary>
    public string Describe() => $"{Name} : {Result()}.";

    /// <summary>Résultat sans le nom de la fonction.</summary>
    internal string Result()
    {
        var installed = NotInstalled.Count == 0 ? string.Empty : $" (non installé : {PlanningSupport.FormatList(NotInstalled, 3)})";
        return State switch
        {
            ProtectionState.Incomplete => $"il manque {PlanningSupport.FormatList(Missing.Select(m => m.ToString()).ToList(), 5)}",
            ProtectionState.Absent when Unread.Count > 0 => "rien dans ce qui a pu être lu",
            ProtectionState.Absent => "rien dans l'image d'origine",
            ProtectionState.Present => $"{ItemCount} éléments présents" + installed,
            _ when Unread.Count > 0 => "rien ne manque dans ce qui a pu être lu" + installed,
            _ => "rien ne manque" + installed,
        };
    }
}

/// <summary>
/// Contrôle des fonctions protégées d'une édition, écrit par l'étape « Vérification des fonctions protégées » dans
/// <c>Logs\protections-&lt;index&gt;.json</c> de l'espace de travail.
/// </summary>
public sealed record ProtectionReport
{
    /// <summary>Édition du fichier d'installation.</summary>
    public int Index { get; init; }

    public string? Edition { get; init; }

    public IReadOnlyList<ProtectedFunctionResult> Functions { get; init; } = [];

    /// <summary>Listes que l'image n'a pas laissé lire : leur contenu n'est pas contrôlé.</summary>
    public IReadOnlyList<RemovalList> Unread { get; init; } = [];

    /// <summary>Vrai si rien ne manque à aucune fonction.</summary>
    public bool Succeeded => Functions.All(f => f.State != ProtectionState.Incomplete);

    /// <summary>Fichier du contrôle d'une édition.</summary>
    public static string FileFor(WorkspaceLayout layout, int index)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return WinPath.Combine(layout.LogDirectory, $"protections-{index}.json");
    }

    /// <summary>Contenu de l'image d'origine, lu avant les retraits.</summary>
    internal static string SourceFileFor(WorkspaceLayout layout, int index) => WinPath.Combine(layout.TempDirectory, $"protections-{index}.json");

    /// <summary>Lit le contrôle d'une édition ; null s'il n'existe pas ou est illisible.</summary>
    public static ProtectionReport? Read(Execution.IFileSystem files, WorkspaceLayout layout, int index)
    {
        ArgumentNullException.ThrowIfNull(files);
        return ReadJson<ProtectionReport>(files, FileFor(layout, index));
    }

    internal static T? ReadJson<T>(Execution.IFileSystem files, string path)
        where T : class
    {
        try
        {
            return files.FileExists(path) ? JsonSerializer.Deserialize<T>(files.ReadAllText(path), NtlikeJson.Options) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static void WriteJson<T>(Execution.IFileSystem files, string path, T value) =>
        files.WriteAllText(path, JsonSerializer.Serialize(value, NtlikeJson.Options), TextFileEncoding.Utf8);
}
