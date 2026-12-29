using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Listes de matériel d'un preset (<c>drivers.hardware</c>), réunies.</summary>
/// <param name="List">Ordinateurs de tous les fichiers.</param>
/// <param name="Notes">Ce qui manque ou n'est pas certain dans un fichier lu.</param>
/// <param name="Problems">Fichiers absents ou non reconnus, y compris dans un dossier quand leur nom annonce une liste.</param>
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
        var computers = new List<(string File, HardwareComputer Computer)>();
        var notes = new List<HardwareFileNote>();
        var problems = new List<HardwareFileNote>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var isFile = inputs.FileExists(path);
            if (!isFile && !inputs.DirectoryExists(path))
            {
                problems.Add(new HardwareFileNote(path, "Introuvable."));
                continue;
            }

            List<string> files = isFile ? [path] : inputs.EnumerateFiles(path, "*", recurse: true)
                .Where(f => Extensions.Contains(WinPath.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
            var read = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!known.Add(WinPath.Normalize(file)))
                {
                    read++;
                    continue;
                }

                var import = inputs.TryReadBytes(file) is { Length: > 0 } content ? HardwareImporter.Read(content, file) : new HardwareImport([], null, ["Fichier vide ou illisible."]);
                read += import.Computers.Count;
                computers.AddRange(import.Computers.Select(c => (file, c)));

                // Un dossier peut contenir d'autres fichiers : ils sont dits, sans plus.
                (import.Computers.Count == 0 && (isFile || IsNamedAsList(file)) ? problems : notes).AddRange(import.Notes.Select(n => new HardwareFileNote(file, n)));
            }

            if (!isFile && read == 0)
            {
                problems.Add(new HardwareFileNote(path, "Aucune liste de matériel."));
            }
        }

        return new HardwareLibrary(HardwareList.Merge(Named(computers)), notes, problems);
    }

    /// <summary>Le nom du fichier annonce une liste : illisible, un ordinateur manque sans doute (relevé coupé pendant son écriture).</summary>
    private static bool IsNamedAsList(string file) => file.EndsWith(HardwareList.Extension, StringComparison.OrdinalIgnoreCase) || WinPath.GetExtension(file).Equals(".nfo", StringComparison.OrdinalIgnoreCase);

    /// <summary>Des fichiers du même nom, rangés par poste (<c>PC1\pnputil.txt</c>, <c>PC2\pnputil.txt</c>), donnent à chaque ordinateur le nom de son dossier.</summary>
    private static IEnumerable<HardwareComputer> Named(List<(string File, HardwareComputer Computer)> computers)
    {
        var shared = computers.Where(c => c.Computer.IsNameFromFile).GroupBy(c => c.Computer.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return computers.Select(c => c.Computer.IsNameFromFile && shared.Contains(c.Computer.Name) && WinPath.GetDirectoryName(c.File) is { } folder && WinPath.GetFileName(folder) is { Length: > 0 } name
            ? c.Computer with { Name = name }
            : c.Computer);
    }
}

/// <summary>Remarque sur un fichier de matériel.</summary>
/// <param name="Path">Fichier ou dossier.</param>
/// <param name="Text">Remarque.</param>
public sealed record HardwareFileNote(string Path, string Text);
