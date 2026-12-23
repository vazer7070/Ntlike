using System.Globalization;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Menu de systemd-boot : <c>loader/loader.conf</c> et un fichier par entrée dans <c>loader/entries</c>.</summary>
/// <remarks>Le micrologiciel lit ces fichiers dans la partition EFI du support ; la fonction <c>ntl_efi_menus</c> les y reporte.</remarks>
internal sealed class SystemdBootMenu
{
    private const string Loader = "loader/loader.conf";
    private const string Folder = "loader/entries/";

    private readonly List<string> _loader;
    private readonly List<Entry> _entries;

    private SystemdBootMenu(string loader, List<Entry> entries) => (_loader, _entries) = ([.. loader.Split('\n')], entries);

    /// <summary>Menu du support, ou null.</summary>
    public static SystemdBootMenu? Find(LinuxImageInfo image)
    {
        var entries = image.Texts
            .Where(t => t.Key.StartsWith(Folder, StringComparison.OrdinalIgnoreCase) && t.Key.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
            .Select(t => new Entry(t.Key, [.. t.Value.Split('\n')]))
            // Ordre du menu : « sort-key » d'abord, puis le nom du fichier.
            .OrderBy(e => e["sort-key"] is null).ThenBy(e => e["sort-key"], StringComparer.Ordinal).ThenBy(e => e.Path, StringComparer.Ordinal)
            .ToList();
        return entries.Count == 0 ? null : new SystemdBootMenu(image.Texts.FirstOrDefault(t => t.Key.Equals(Loader, StringComparison.OrdinalIgnoreCase)).Value ?? string.Empty, entries);
    }

    public IEnumerable<LinuxMenuEntry> Read()
    {
        var first = OriginalDefault();
        return _entries.Select(e =>
        {
            var line = e.Line();
            return new LinuxMenuEntry(e.Title)
            {
                Kernel = e["linux"],
                Initrds = e.All("initrd"),
                Parameters = line.Media.Select(w => w.Value).ToList(),
                InstalledParameters = line.Installed.Select(w => w.Value).ToList(),
                IsDefault = e == first,
            };
        });
    }

    public IEnumerable<LinuxFile> Apply(BootMenuChanges changes)
    {
        var main = _entries.FirstOrDefault(e => e.StartsImage);
        var kept = _entries.Where(e => !changes.IsRemoved(e.Title)).ToList();
        foreach (var entry in _entries.Except(kept))
        {
            // Sans noyau ni programme, un fichier n'est pas une entrée.
            yield return new LinuxFile { Path = entry.Path, Content = "# Entrée retirée\n" };
        }

        foreach (var entry in kept.Where(e => e.StartsImage))
        {
            var line = entry.Line().Change(changes, entry["linux"]);
            var text = entry.With(line.ToString(), changes.Initrds);
            if (text != entry.Text)
            {
                yield return new LinuxFile { Path = entry.Path, Content = text };
            }
        }

        if (main is null)
        {
            yield break;
        }

        for (var i = 0; i < changes.Entries.Count; i++)
        {
            var added = changes.Entries[i];
            var line = main.Line().Change(changes, main["linux"]);
            line.Remove(added.Without);
            line.Add(added.Parameters);
            var initrds = (added.Initrd is { } own ? [own] : main.All("initrd")).Concat(changes.Initrds).Concat(added.Initrds);
            yield return new LinuxFile
            {
                Path = $"{Folder}{BootMenuChanges.NameOf(added)}.conf",
                Content = string.Create(CultureInfo.InvariantCulture, $"title {added.Title}\nsort-key 0-{i:00}\nlinux {added.Kernel ?? main["linux"]}\n")
                    + string.Concat(initrds.Select(p => $"initrd {p}\n")) + $"options {line}\n",
            };
        }

        var chosen = changes.DefaultEntry is { } first ? BootMenuChanges.NameOf(first) + ".conf"
            : (changes.DefaultIndex is { } index ? kept.ElementAtOrDefault(index - changes.Entries.Count) : kept.FirstOrDefault(e => changes.IsDefaultTitle(e.Title)))?.File
            ?? (OriginalDefault() is { } original && !kept.Contains(original) ? kept.FirstOrDefault()?.File : null);
        var seconds = changes.TimeoutFor(Timeout());
        if (chosen is null && seconds is null)
        {
            yield break;
        }

        var lines = _loader.Where(l => !(chosen is not null && Is(l, "default")) && !(seconds is not null && Is(l, "timeout"))).ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (chosen is not null)
        {
            lines.Add("default " + chosen);
        }

        if (seconds is { } wait)
        {
            lines.Add("timeout " + (wait < 0 ? "menu-force" : wait == 0 ? "menu-hidden" : wait.ToString(CultureInfo.InvariantCulture)));
        }

        yield return new LinuxFile { Path = Loader, Content = string.Join('\n', lines) + "\n" };
    }

    private int? Timeout() => _loader.LastOrDefault(l => Is(l, "timeout")) is { } line && int.TryParse(Value(line), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;

    private Entry? OriginalDefault() => _loader.LastOrDefault(l => Is(l, "default")) is { } line && Value(line) is { Length: > 0 } pattern
        ? _entries.FirstOrDefault(e => Utilities.Wildcard.IsMatch(e.File, pattern) || Utilities.Wildcard.IsMatch(e.File[..^5], pattern)) ?? _entries.FirstOrDefault()
        : _entries.FirstOrDefault();

    private static bool Is(string line, string key) => line.TrimStart() is var text && text.StartsWith(key, StringComparison.Ordinal) && text.Length > key.Length && char.IsWhiteSpace(text[key.Length]);

    private static string Value(string line) => line.Trim().Split([' ', '\t'], 2, StringSplitOptions.TrimEntries) is [_, var value] ? value : string.Empty;

    private sealed class Entry(string path, List<string> lines)
    {
        public string Path { get; } = path;

        public string File => Path[(Path.LastIndexOf('/') + 1)..];

        public string Text => string.Join('\n', lines);

        public string Title => this["title"] ?? File;

        public bool StartsImage => this["linux"] is not null && All("initrd").Count > 0;

        public string? this[string key] => lines.FirstOrDefault(l => Is(l, key)) is { } line ? Value(line) : null;

        public List<string> All(string key) => lines.Where(l => Is(l, key)).Select(Value).ToList();

        public KernelLine Line() => new(All("options").SelectMany(o => o.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries)).Select(w => new KernelWord(w, w)), word => word);

        /// <summary>Texte de l'entrée avec d'autres paramètres et d'autres initrd à la suite des siens.</summary>
        public string With(string options, IReadOnlyList<string> initrds)
        {
            if (options == Line().ToString() && initrds.Count == 0)
            {
                return Text;
            }

            var result = lines.Where(l => !Is(l, "options")).ToList();
            var at = result.FindLastIndex(l => Is(l, "initrd")) + 1;
            result.InsertRange(at, initrds.Select(i => "initrd " + i).Append("options " + options));
            return string.Join('\n', result);
        }
    }
}
