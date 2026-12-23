using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Modèles d'imprimantes que les pilotes d'un système nomment, lus sans l'exécuter.</summary>
/// <remarks>Les archives de <c>/usr/lib/cups/driver</c> sont des programmes : seul <c>lpinfo -m</c>, à la construction, connaît leurs modèles.</remarks>
public static partial class LinuxPrinterInventory
{
    /// <summary>Au-delà, ce n'est pas un fichier de pilote.</summary>
    private const long MaxSize = 16 << 20;

    private static readonly string[] PpdFolders = ["/usr/share/ppd", "/usr/share/cups/model", "/usr/local/share/ppd", "/opt/share/ppd"];

    /// <summary>Modèles triés par nom : <c>Id</c> s'écrit dans <c>model</c>, <c>Name</c> est le fichier qui les décrit.</summary>
    public static IReadOnlyList<LinuxNamedItem> Read(ILinuxRoot root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        var models = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var entry in root.List("/usr/share/cups/drv").Where(e => e.Name.EndsWith(".drv", StringComparison.Ordinal) && e.Size <= MaxSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var model in Models(root.ReadText("/usr/share/cups/drv/" + entry.Name) ?? string.Empty))
            {
                models.TryAdd(model, entry.Name);
            }
        }

        foreach (var (path, entry) in PpdFolders.SelectMany(root.Walk).Where(f => f.Entry.Type == LinuxEntryType.File && f.Entry.Size <= MaxSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((path.EndsWith(".ppd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ppd.gz", StringComparison.OrdinalIgnoreCase)) && PpdName(root, path) is { } name)
            {
                models.TryAdd(name, entry.Name);
            }
        }

        return models.Select(m => new LinuxNamedItem(m.Key, m.Value)).ToList();
    }

    /// <summary>Noms des modèles d'un fichier <c>.drv</c>, tels que <c>lpinfo -m</c> les commence.</summary>
    internal static IEnumerable<string> Models(string text)
    {
        var manufacturer = string.Empty;
        string? model = null;
        foreach (Match match in Statement().Matches(text))
        {
            var value = match.Groups[2].Value.Trim();
            switch (match.Groups[1].Value)
            {
                case "Manufacturer":
                    manufacturer = value;
                    break;
                case "ModelName":
                    if (model is not null)
                    {
                        yield return model;
                    }

                    model = value.Length == 0 ? null : value.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase) ? value : manufacturer + " " + value;
                    break;
                default:
                    // « HP LaserJet 4250, hpcups 3.23 » : ce nom complet remplace le précédent.
                    model = model is null || value.Length == 0 ? model : value.Split(',')[0].Trim();
                    break;
            }
        }

        if (model is not null)
        {
            yield return model;
        }
    }

    private static string? PpdName(ILinuxRoot root, string path)
    {
        try
        {
            using var file = root.OpenRead(path);
            using var plain = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(file, CompressionMode.Decompress) : file;
            using var reader = new StreamReader(plain, Encoding.Latin1);
            for (var i = 0; i < 400 && reader.ReadLine() is { } line; i++)
            {
                if (line.StartsWith("*NickName:", StringComparison.Ordinal) && line.Split('"') is { Length: >= 2 } parts && parts[1].Trim() is { Length: > 0 } name)
                {
                    return name;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // Un fichier illisible ne propose rien.
        }

        return null;
    }

    [GeneratedRegex("""^[ \t]*(Manufacturer|ModelName|Attribute[ \t]+"?NickName"?[ \t]+"")[ \t]+"([^"\r\n]*)""", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Statement();
}
