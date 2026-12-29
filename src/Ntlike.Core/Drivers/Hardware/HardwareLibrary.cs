using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Listes de matériel d'un preset (<c>drivers.hardware</c>), réunies.</summary>
/// <param name="List">Ordinateurs de tous les fichiers.</param>
/// <param name="Notes">Ce qui manque ou n'est pas certain dans un fichier lu.</param>
/// <param name="Problems">Fichiers absents ou non reconnus.</param>
public sealed record HardwareLibrary(HardwareList List, IReadOnlyList<HardwareFileNote> Notes, IReadOnlyList<HardwareFileNote> Problems)
{
    /// <summary>Extensions lues dans un dossier.</summary>
    private static readonly string[] Extensions = [".json", ".txt", ".xml", ".csv", ".nfo"];

    public static HardwareLibrary Empty { get; } = new(new HardwareList(), [], []);

    public bool IsEmpty => List.Computers.Count == 0;

    /// <summary>Lit des fichiers et des dossiers (sous-dossiers compris), chemins déjà développés.</summary>
    public static HardwareLibrary Read(IPlanInputs inputs, IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(paths);
        var computers = new List<HardwareComputer>();
        var notes = new List<HardwareFileNote>();
        var problems = new List<HardwareFileNote>();
        foreach (var path in paths)
        {
            var isFile = inputs.FileExists(path);
            if (!isFile && !inputs.DirectoryExists(path))
            {
                problems.Add(new HardwareFileNote(path, "Introuvable."));
                continue;
            }

            var files = isFile ? [path] : inputs.EnumerateFiles(path, "*", recurse: true)
                .Where(f => Extensions.Contains(WinPath.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
            var read = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var import = inputs.TryReadBytes(file) is { Length: > 0 } content ? HardwareImporter.Read(content, file) : new HardwareImport([], null, ["Fichier vide ou illisible."]);
                read += import.Computers.Count;
                computers.AddRange(import.Computers);

                // Un dossier peut contenir d'autres fichiers : ils sont dits, sans arrêter.
                (import.Computers.Count == 0 && isFile ? problems : notes).AddRange(import.Notes.Select(n => new HardwareFileNote(file, n)));
            }

            if (!isFile && read == 0)
            {
                problems.Add(new HardwareFileNote(path, "Aucune liste de matériel."));
            }
        }

        return new HardwareLibrary(HardwareList.Merge(computers), notes, problems);
    }
}

/// <summary>Remarque sur un fichier de matériel.</summary>
/// <param name="Path">Fichier ou dossier.</param>
/// <param name="Text">Remarque.</param>
public sealed record HardwareFileNote(string Path, string Text);
