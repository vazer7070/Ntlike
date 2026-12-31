using System.Globalization;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Conversion;

/// <summary>Noms des éditions et des fichiers d'une conversion.</summary>
public static class ConversionNames
{
    /// <summary>Extension d'un format.</summary>
    public static string ExtensionOf(InstallImageFormat format) => format switch
    {
        InstallImageFormat.Esd => ".esd",
        InstallImageFormat.Swm => ".swm",
        _ => ".wim",
    };

    /// <summary>Nom d'une partie d'un jeu découpé, comme DISM les écrit : <c>install.swm</c>, <c>install2.swm</c>…</summary>
    public static string PartName(string stem, int number) => number > 1 ? string.Create(CultureInfo.InvariantCulture, $"{stem}{number}.swm") : stem + ".swm";

    /// <summary>Résultat et format d'après une extension ; null si elle n'en désigne aucun.</summary>
    public static (ConversionResult Result, InstallImageFormat? Format)? FromExtension(string path) => WinPath.GetExtension(path ?? string.Empty).ToLowerInvariant() switch
    {
        ".wim" => (ConversionResult.Image, InstallImageFormat.Wim),
        ".esd" => (ConversionResult.Image, InstallImageFormat.Esd),
        ".swm" => (ConversionResult.Image, InstallImageFormat.Swm),
        ".vhdx" or ".vhd" => (ConversionResult.VirtualDisk, null),
        ".iso" => (ConversionResult.Iso, null),
        _ => null,
    };

    /// <summary>Nom proposé pour un résultat, sans son dossier : celui de la source, complété s'il en est déjà un.</summary>
    public static string Suggest(ConversionSource source, ConversionResult result, InstallImageFormat format)
    {
        ArgumentNullException.ThrowIfNull(source);
        var stem = source.Kind == ConversionSourceKind.MediaFolder ? source.Name : WinPath.GetFileNameWithoutExtension(source.Path);
        stem = IsoOutputPath.SanitizeFileName(stem.Length == 0 ? "Windows" : stem);
        return result switch
        {
            ConversionResult.Folder => stem,
            ConversionResult.Iso => stem + ".iso",
            ConversionResult.VirtualDisk => stem + ".vhdx",
            _ => stem + ExtensionOf(format),
        };
    }

    /// <summary>
    /// Éditions du résultat, avec leurs noms. Un nom choisi reste tel quel ; ceux des sources qui se répètent sont complétés par ce qui les
    /// distingue : langue, version, architecture, support, puis un numéro.
    /// </summary>
    public static IReadOnlyList<ConvertedEdition> Resolve(ConversionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wanted = (request.Editions.Count > 0 ? request.Editions : ConversionRequest.AllOf(request.Sources))
            .Where(e => e.Source >= 0 && e.Source < request.Sources.Count)
            .Select(e => (Edition: e, Image: request.Sources[e.Source].Images.FirstOrDefault(i => i.Info.Index == e.Index)))
            .Where(e => e.Image is not null).Select(e => (e.Edition, Image: e.Image!)).ToList();
        var names = wanted.Select(e => e.Edition.Name?.Trim() is { Length: > 0 } name ? name
            : e.Image.Info.Name.Length > 0 ? e.Image.Info.Name
            : WinPath.GetFileNameWithoutExtension(request.Sources[e.Edition.Source].Path)).ToList();
        var own = names.ToList();
        var renamed = MakeUnique(request, wanted, names);
        return wanted.Select((e, n) =>
        {
            var (edition, image) = e;
            var name = names[n];
            var isDisk = request.Sources[edition.Source].Kind == ConversionSourceKind.VirtualDisk;
            var newName = isDisk || name != image.Info.Name ? name : null;
            // Le nom traduit d'une édition complétée reçoit le même complément.
            var display = edition.DisplayName ?? (renamed.Contains(n) && !isDisk && !string.IsNullOrWhiteSpace(image.DisplayName) ? image.DisplayName + name[own[n].Length..] : newName);
            var description = edition.Description ?? (isDisk ? name : null);
            string?[] changes =
            [
                newName,
                Changed(description, image.Info.Description),
                Changed(display, image.DisplayName),
                Changed(edition.DisplayDescription ?? edition.Description ?? (isDisk ? name : null), image.DisplayDescription),
                Changed(edition.Flags, image.Flags),
            ];
            return new ConvertedEdition(n + 1, edition, image, name)
            {
                DisplayName = display is null ? image.DisplayName : display.Trim() is { Length: > 0 } text ? text : null,
                IsRenamed = renamed.Contains(n),
                Changes = changes,
            };
        }).ToList();

        static string? Changed(string? value, string? current) => value is null || value.Trim() == (current ?? string.Empty) ? null : value.Trim();
    }

    private static HashSet<int> MakeUnique(ConversionRequest request, List<(ConversionEdition Edition, ConversionImage Image)> editions, List<string> names)
    {
        var renamed = new HashSet<int>();
        foreach (var group in names.Select((name, n) => (name, n)).GroupBy(e => e.name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            var free = group.Select(g => g.n).Where(n => string.IsNullOrWhiteSpace(editions[n].Edition.Name)).ToList();
            if (free.Count == 0)
            {
                continue;
            }

            Func<int, string?>[] details =
            [
                n => editions[n].Image.Info.DefaultLanguage ?? editions[n].Image.Info.Languages.FirstOrDefault(),
                n => editions[n].Image.Info is { Build: { } build } info ? info.ServicePackBuild is { } revision ? string.Create(CultureInfo.InvariantCulture, $"{build}.{revision}") : build.ToString(CultureInfo.InvariantCulture) : null,
                n => editions[n].Image.Info.Architecture switch { ImageArchitecture.Amd64 => "x64", ImageArchitecture.X86 => "x86", ImageArchitecture.Arm64 => "ARM64", _ => null },
                n => request.Sources[editions[n].Edition.Source].Name,
            ];
            var all = group.Select(g => g.n).ToList();
            var useful = details.Where(d => all.Select(d).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1).ToList();
            foreach (var n in free)
            {
                // Le premier détail qui suffit à lui seul, sinon autant de détails qu'il en faut.
                var chosen = useful.FirstOrDefault(d => d != details[3] && all.Count(o => Same(d, o, n)) == 1) is { } single ? [single] : new List<Func<int, string?>>();
                if (chosen.Count == 0)
                {
                    var others = all;
                    foreach (var detail in useful.TakeWhile(_ => others.Count > 1))
                    {
                        chosen.Add(detail);
                        others = others.Where(o => Same(detail, o, n)).ToList();
                    }
                }

                var text = string.Join(", ", chosen.Select(d => d(n)).Where(t => !string.IsNullOrEmpty(t)));
                if (text.Length > 0)
                {
                    names[n] = $"{names[n]} ({text})";
                    renamed.Add(n);
                }
            }
        }

        // Copies d'une même édition, et ce qui se répète encore.
        for (var n = 0; n < names.Count; n++)
        {
            if (!string.IsNullOrWhiteSpace(editions[n].Edition.Name))
            {
                continue;
            }

            var name = names[n];
            for (var copy = 2; names.Where((other, o) => o != n && (o < n || !string.IsNullOrWhiteSpace(editions[o].Edition.Name))).Contains(names[n], StringComparer.OrdinalIgnoreCase); copy++)
            {
                names[n] = $"{name} ({copy.ToString(CultureInfo.InvariantCulture)})";
                renamed.Add(n);
            }
        }

        return renamed;

        static bool Same(Func<int, string?> detail, int a, int b) => string.Equals(detail(a), detail(b), StringComparison.OrdinalIgnoreCase);
    }
}
