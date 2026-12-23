using System.Globalization;
using System.Text;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Menu isolinux ou syslinux : un fichier principal et ceux qu'il inclut.</summary>
internal sealed class SyslinuxMenu
{
    /// <summary>Entrées ajoutées, à côté du fichier principal.</summary>
    private const string AddedFile = "ntlike.cfg";

    private static readonly string[] MenuModules = ["vesamenu.c32", "menu.c32"];

    /// <summary>Mots qui appartiennent à une étiquette ; tout autre mot la termine.</summary>
    private static readonly HashSet<string> LabelWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "kernel", "linux", "boot", "bss", "pxe", "fdimage", "comboot", "com32", "config", "localboot", "initrd", "append", "ipappend", "sysappend", "fdt", "fdtdir", "devicetree",
    };

    private static readonly HashSet<string> LabelMenuWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "label", "hide", "default", "disable", "indent", "passwd", "exit", "quit", "goto", "save", "nosave",
    };

    private readonly LinuxImageInfo _image;
    private readonly string _folder;

    /// <summary>Fichiers du menu, dans l'ordre de lecture ; le principal d'abord.</summary>
    private readonly List<(string Path, List<string> Lines)> _files = [];

    private readonly List<Label> _labels = [];
    private readonly List<Block> _submenus = [];
    private readonly List<string> _defaults = [];

    /// <summary>Attente, en dixièmes de seconde ; 0 = sans fin.</summary>
    private int _timeout;

    private SyslinuxMenu(LinuxImageInfo image, string path)
    {
        _image = image;
        _folder = path[..(path.LastIndexOf('/') + 1)];
        Visit(path, 0);
    }

    /// <summary>Menus du support : un par fichier principal qu'aucun autre n'inclut.</summary>
    public static IReadOnlyList<SyslinuxMenu> Find(LinuxImageInfo image)
    {
        var menus = image.Texts.Keys
            .Where(p => !LinuxBootMenus.IsNetworkTree(p) && p[(p.LastIndexOf('/') + 1)..].ToLowerInvariant() is "isolinux.cfg" or "syslinux.cfg" or "extlinux.conf" or "archiso_sys.cfg")
            .Order(StringComparer.Ordinal)
            .Select(p => new SyslinuxMenu(image, p))
            .ToList();
        return menus.Where(m => m._labels.Count > 0 && !menus.Any(o => o != m && o._files.Skip(1).Any(f => f.Path == m._files[0].Path))).ToList();
    }

    public IEnumerable<LinuxMenuEntry> Read()
    {
        var first = OriginalDefault();
        return _labels.Where(l => !l.IsNavigation).Select(l =>
        {
            var line = Line(l);
            return new LinuxMenuEntry(l.Title)
            {
                Kernel = l.Kernel,
                Initrds = Initrds(l),
                Parameters = line.Media.Where(w => w.Key != "initrd").Select(w => w.Value).ToList(),
                InstalledParameters = line.Installed.Select(w => w.Value).ToList(),
                IsDefault = l == first,
            };
        });
    }

    public IEnumerable<LinuxFile> Apply(BootMenuChanges changes)
    {
        var result = _files.ToDictionary(f => f.Path, f => f.Lines.Select(l => (string?)l).ToArray(), StringComparer.Ordinal);
        var main = _labels.FirstOrDefault(l => l.StartsImage);
        var kept = _labels.Where(l => !l.IsNavigation && !changes.IsRemoved(l.Title)).ToList();
        foreach (var block in _submenus.Where(b => changes.IsRemoved(b.Title)))
        {
            Clear(result[block.Path], block.Start, block.End);
            kept.RemoveAll(l => block.Labels.Contains(l));
        }

        foreach (var label in _labels.Where(l => !l.IsNavigation && !kept.Contains(l)))
        {
            Clear(result[label.Path], label.Start, label.End);
        }

        foreach (var label in kept.Where(l => l.StartsImage && l.AppendLine >= 0))
        {
            var line = Line(label);
            var before = line.ToString();
            line.Change(changes, label.Kernel);
            if (changes.Initrds.Count > 0 && Initrds(label) is { Count: > 0 } initrds)
            {
                line.Add(["initrd=" + string.Join(',', initrds.Concat(changes.Initrds))]);
                for (var i = label.Start; i < label.End; i++)
                {
                    // Écrite aussi à part, la liste l'emporterait sur celle des paramètres.
                    result[label.Path][i] = result[label.Path][i] is { } text && First(text, "initrd") ? null : result[label.Path][i];
                }
            }

            var after = line.ToString();
            if (after != before)
            {
                result[label.Path][label.AppendLine] = Replace(label.Lines[label.AppendLine], after);
            }
        }

        var files = new List<LinuxFile>();
        if (main is not null)
        {
            files.AddRange(Order(changes, main, kept, result));
        }

        files.AddRange(_files
            .Select(f => (f.Path, Text: string.Join('\n', result[f.Path].Where(l => l is not null)), Before: string.Join('\n', f.Lines)))
            .Where(f => f.Text != f.Before)
            .Select(f => new LinuxFile { Path = f.Path, Content = f.Text }));
        return files;
    }

    /// <summary>Entrées ajoutées, choix par défaut et attente.</summary>
    private IEnumerable<LinuxFile> Order(BootMenuChanges changes, Label main, List<Label> kept, Dictionary<string, string?[]> result)
    {
        var principal = _files[0].Path;
        var current = _timeout > 0 ? _timeout / 10 : (int?)null;
        var chosen = DefaultLabel(changes, kept);
        if (changes.Entries.Count == 0 && changes.Default is null)
        {
            if (changes.Timeout is { } asked)
            {
                Remove(result, l => First(l, "timeout") || First(l, "totaltimeout") || First(l, "menu", "autoboot"));
                Append(result, principal, $"timeout {Tenths(asked)}\n");
                if (_image.Texts.TryGetValue(_folder + "gfxboot.cfg", out var graphic) && graphic.Contains("hidden-timeout", StringComparison.Ordinal))
                {
                    // Le menu graphique d'Ubuntu reste caché pendant sa propre attente.
                    yield return new LinuxFile
                    {
                        Path = _folder + "gfxboot.cfg",
                        Content = string.Join('\n', graphic.Split('\n').Where(l => !l.TrimStart().StartsWith("hidden-timeout", StringComparison.Ordinal))),
                    };
                }
            }

            yield break;
        }

        // « ui » (menu graphique d'Ubuntu) ne connaît que les entrées de l'image, et la dernière attente lue l'emporte.
        Remove(result, l => First(l, "ui") || First(l, "timeout") || First(l, "totaltimeout") || First(l, "ontimeout") || First(l, "menu", "autoboot") || First(l, "menu", "default"));
        string? name = null;
        if (changes.Entries.Count > 0)
        {
            var lines = result[principal];
            var path = Array.FindIndex(lines, l => l is not null && First(l, "path"));
            var include = "include " + AddedFile;
            if (path >= 0)
            {
                lines[path] += "\n" + include;
            }
            else
            {
                lines[0] = include + "\n" + lines[0];
            }

            yield return new LinuxFile { Path = _folder + AddedFile, Content = string.Concat(changes.Entries.Select(e => Text(e, main, changes, e == changes.DefaultEntry))) };
        }

        if (changes.DefaultEntry is { } added)
        {
            name = BootMenuChanges.NameOf(added);
        }
        else if (chosen is not null)
        {
            name = chosen.Name;
            result[chosen.Path][chosen.Start] += "\n\tmenu default";
        }

        var seconds = changes.TimeoutFor(current);
        var tenths = seconds is { } wait ? Tenths(wait) : _timeout;
        var menu = MenuModules.FirstOrDefault(IsPresent) ?? name;
        Append(
            result, principal,
            (menu is null ? string.Empty : $"default {menu}\nprompt 0\n") + $"timeout {tenths.ToString(CultureInfo.InvariantCulture)}\n" + (name is not null && tenths > 0 ? $"ontimeout {name}\n" : string.Empty));
    }

    private Label? DefaultLabel(BootMenuChanges changes, List<Label> kept)
    {
        if (changes.DefaultEntry is not null)
        {
            return null;
        }

        var asked = changes.DefaultIndex is { } index ? kept.ElementAtOrDefault(index - changes.Entries.Count) : kept.FirstOrDefault(l => changes.IsDefaultTitle(l.Title));
        var original = OriginalDefault();
        return asked ?? (original is not null && kept.Contains(original) ? original : kept.FirstOrDefault());
    }

    /// <summary>Étiquette que le menu d'origine démarre seule.</summary>
    private Label? OriginalDefault() => _labels.FirstOrDefault(l => l.IsDefault)
        ?? _defaults.AsEnumerable().Reverse().Select(d => _labels.FirstOrDefault(l => l.Name == d)).FirstOrDefault(l => l is not null)
        ?? _labels.FirstOrDefault(l => !l.IsNavigation);

    private static string Text(LinuxBootEntry entry, Label main, BootMenuChanges changes, bool isDefault)
    {
        var line = Line(main).Change(changes, main.Kernel);
        line.Remove(entry.Without);
        line.Remove(["initrd=*"]);
        line.Add(entry.Parameters);
        var initrds = string.Join(',', (entry.Initrd is { } own ? [own] : Initrds(main)).Concat(changes.Initrds).Concat(entry.Initrds));
        return $"label {BootMenuChanges.NameOf(entry)}\n\tmenu label {entry.Title}\n{(isDefault ? "\tmenu default\n" : string.Empty)}"
            + $"\tkernel {entry.Kernel ?? main.Kernel}\n\tappend initrd={initrds} {line}".TrimEnd() + "\n";
    }

    /// <summary>« timeout 0 » attend sans fin : le démarrage immédiat s'écrit 1, un dixième de seconde.</summary>
    private static int Tenths(int seconds) => seconds < 0 ? 0 : Math.Max(1, seconds * 10);

    private bool IsPresent(string module) => _image.BootFiles.Count > 0
        ? _image.BootFiles.Contains(_folder + module, StringComparer.OrdinalIgnoreCase)
        : _files.Any(f => f.Lines.Any(l => l.Contains(module, StringComparison.OrdinalIgnoreCase)));

    private static KernelLine Line(Label label) => new(
        label.AppendLine < 0 ? [] : Rest(label.Lines[label.AppendLine]).Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(w => new KernelWord(w, w)), word => word);

    private static List<string> Initrds(Label label) => (label.Initrd ?? Line(label).Media.Concat(Line(label).Installed).Where(w => w.Key == "initrd").Select(w => w.Value["initrd=".Length..]).LastOrDefault())?
        .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() ?? [];

    private static void Clear(string?[] lines, int start, int end) => Array.Fill(lines, null, start, end - start);

    private static void Remove(Dictionary<string, string?[]> result, Func<string, bool> condition)
    {
        foreach (var lines in result.Values)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                lines[i] = lines[i] is { } line && condition(line) ? null : lines[i];
            }
        }
    }

    private static void Append(Dictionary<string, string?[]> result, string path, string text)
    {
        var lines = result[path];
        var last = Array.FindLastIndex(lines, l => l is not null);
        lines[Math.Max(0, last)] = last < 0 || lines[last]!.Trim().Length == 0 ? text : lines[last] + "\n" + text;
    }

    private static bool First(string line, params ReadOnlySpan<string> words)
    {
        var parts = Words(line);
        for (var i = 0; i < words.Length; i++)
        {
            if (i >= parts.Length || !parts[i].Equals(words[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string[] Words(string line) => line.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Texte après le premier mot.</summary>
    private static string Rest(string line)
    {
        var text = line.TrimStart();
        var end = text.IndexOfAny([' ', '\t']);
        return end < 0 ? string.Empty : text[end..].Trim();
    }

    /// <summary>Remplace le texte après le premier mot, sans toucher à ce qui le précède.</summary>
    private static string Replace(string line, string rest)
    {
        var start = line.Length - line.TrimStart().Length;
        var end = line.IndexOfAny([' ', '\t'], start);
        return (end < 0 ? line : line[..end]) + " " + rest + (line.EndsWith('\r') ? "\r" : string.Empty);
    }

    private sealed class Label
    {
        public required string Path { get; init; }

        public required List<string> Lines { get; init; }

        public required string Name { get; init; }

        public required int Start { get; init; }

        public int End { get; set; }

        public string Title { get; set; } = string.Empty;

        public string? Kernel { get; set; }

        public string? Initrd { get; set; }

        public int AppendLine { get; set; } = -1;

        public bool IsDefault { get; set; }

        /// <summary>Retour au menu précédent, aide : rien ne démarre.</summary>
        public bool IsNavigation { get; set; }

        public bool StartsImage => Kernel is not null && Initrds(this).Count > 0;
    }

    /// <summary>Sous-menu, de <c>menu begin</c> à <c>menu end</c>.</summary>
    private sealed class Block
    {
        public required string Path { get; init; }

        public required int Start { get; init; }

        public int End { get; set; }

        public string Title { get; set; } = string.Empty;

        public List<Label> Labels { get; } = [];
    }

    private readonly Stack<Block> _open = new();

    private void Visit(string path, int depth)
    {
        if (depth > 16 || _files.Any(f => f.Path == path) || !_image.Texts.TryGetValue(path, out var text))
        {
            return;
        }

        var lines = text.Split('\n').ToList();
        _files.Add((path, lines));
        Label? label = null;
        var isText = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var words = Words(lines[i]);
            if (words.Length == 0 || words[0][0] == '#')
            {
                continue;
            }

            var word = words[0].ToLowerInvariant();
            if (isText || word == "text")
            {
                isText = word != "endtext";
                Extend(label, i);
                continue;
            }

            if (word == "label")
            {
                label = new Label { Path = path, Lines = lines, Name = Rest(lines[i]), Title = Rest(lines[i]), Start = i, End = i + 1 };
                _labels.Add(label);
                foreach (var block in _open)
                {
                    block.Labels.Add(label);
                }

                continue;
            }

            if (label is not null && (LabelWords.Contains(word) || (word == "menu" && words.Length > 1 && LabelMenuWords.Contains(words[1]))))
            {
                Read(label, word, words, i);
                Extend(label, i);
                continue;
            }

            label = null;
            switch (word)
            {
                case "include":
                    Visit(Resolve(Rest(lines[i])), depth + 1);
                    break;
                case "menu" when words.Length > 1:
                    ReadMenu(words, lines[i], path, i, depth);
                    break;
                case "default" when words.Length > 1:
                    _defaults.Add(words[1]);
                    break;
                case "timeout" when words.Length > 1 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var tenths):
                    _timeout = tenths;
                    break;
            }
        }
    }

    private static void Extend(Label? label, int line)
    {
        if (label is not null)
        {
            label.End = line + 1;
        }
    }

    private static void Read(Label label, string word, string[] words, int line)
    {
        switch (word)
        {
            case "kernel" or "linux" or "boot" when words.Length > 1:
                label.Kernel = words[1];

                // « kernel vesamenu.c32 » ouvre un menu.
                label.IsNavigation = words[1].EndsWith("menu.c32", StringComparison.OrdinalIgnoreCase);
                break;
            case "initrd" when words.Length > 1:
                label.Initrd = words[1];
                break;
            case "append":
                label.AppendLine = line;
                break;
            case "config":
            case "com32" when words.Length > 1 && words[1].EndsWith("whichsys.c32", StringComparison.OrdinalIgnoreCase):
                label.IsNavigation = true;
                break;
            case "menu":
                switch (words[1].ToLowerInvariant())
                {
                    case "label":
                        label.Title = Title(words.Skip(2));
                        break;
                    case "default":
                        label.IsDefault = true;
                        break;
                    case "exit" or "goto" or "quit":
                        label.IsNavigation = true;
                        break;
                }

                break;
        }
    }

    private void ReadMenu(string[] words, string line, string path, int index, int depth)
    {
        switch (words[1].ToLowerInvariant())
        {
            case "include" when words.Length > 2:
                Visit(Resolve(words[2]), depth + 1);
                break;
            case "begin":
                var block = new Block { Path = path, Start = index, End = index + 1 };
                _open.Push(block);
                _submenus.Add(block);
                break;
            case "end" when _open.TryPop(out var closed) && closed.Path == path:
                closed.End = index + 1;
                break;
            case "label" when _open.TryPeek(out var named):
                named.Title = Title(words.Skip(2));
                break;
            case "title" when _open.TryPeek(out var titled) && titled.Title.Length == 0:
                titled.Title = Title(words.Skip(2));
                break;
        }
    }

    /// <summary>« ^ » précède la lettre de raccourci.</summary>
    private static string Title(IEnumerable<string> words) => string.Join(' ', words).Replace("^", string.Empty, StringComparison.Ordinal);

    /// <summary>Un chemin relatif part du dossier du fichier principal, même dans un fichier inclus.</summary>
    private string Resolve(string path)
    {
        var parts = new List<string>();
        foreach (var part in (path.StartsWith('/') ? path : _folder + path).Split('/'))
        {
            if (part == "..")
            {
                parts.RemoveRange(Math.Max(0, parts.Count - 1), Math.Min(1, parts.Count));
            }
            else if (part.Length > 0 && part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }
}
