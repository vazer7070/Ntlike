using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>
/// Catalogue des systèmes qu'une image Ubuntu installe (<c>casper/install-sources.yaml</c>). Seules les clés changées sont réécrites :
/// le reste du texte est rendu tel quel.
/// </summary>
internal sealed class InstallSources
{
    private readonly List<string> _before = [];
    private readonly List<string> _after = [];
    private int _indent;
    private bool _endsWithNewLine;

    private InstallSources()
    {
    }

    public List<InstallSource> Items { get; } = [];

    /// <summary>Lit un catalogue ; null si le texte n'en est pas un.</summary>
    public static InstallSources? Read(string? text)
    {
        var lines = (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').ToList();
        var start = lines.FindIndex(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal));
        if (start < 0)
        {
            return null;
        }

        var sources = new InstallSources { _indent = Indent(lines[start]), _endsWithNewLine = lines[^1].Length == 0 };
        sources._before.AddRange(lines[..start]);
        List<string>? item = null;
        var at = start;
        for (; at < lines.Count; at++)
        {
            var line = lines[at];
            var isItem = Indent(line) == sources._indent && line.TrimStart().StartsWith("- ", StringComparison.Ordinal);
            if (!isItem && line.Trim().Length > 0 && Indent(line) <= sources._indent)
            {
                break;
            }

            if (isItem)
            {
                Close();
                item = [];
                line = string.Concat(line.AsSpan(0, sources._indent), "  ", line.AsSpan(sources._indent + 2));
            }

            item!.Add(line);
        }

        Close();
        sources._after.AddRange(lines[at..]);
        return sources.Items.Any(i => i.Path is not null) ? sources : null;

        void Close()
        {
            if (item is not null)
            {
                sources.Items.Add(new InstallSource(item, sources._indent + 2));
            }
        }
    }

    /// <summary>Paquet du noyau que l'installeur pose (<c>kernel: default:</c>) ; null si le catalogue n'en nomme pas.</summary>
    public string? Kernel
    {
        get => KernelLine() is { } at ? Section(at)[at][(Section(at)[at].IndexOf(':', StringComparison.Ordinal) + 1)..].Trim() : null;
        set
        {
            if (KernelLine() is { } at)
            {
                var section = Section(at);
                section[at] = section[at][..(section[at].IndexOf(':', StringComparison.Ordinal) + 1)] + " " + value;
            }
        }
    }

    public override string ToString()
    {
        var text = new List<string>(_before);
        foreach (var item in Items)
        {
            var lines = item.Lines().ToList();
            lines[0] = string.Concat(lines[0].AsSpan(0, _indent), "- ", lines[0].AsSpan(_indent + 2));
            text.AddRange(lines);
        }

        // Le dernier système portait la fin du texte : elle reste quand il est retiré.
        var result = string.Join('\n', text.Concat(_after));
        return _endsWithNewLine && !result.EndsWith('\n') ? result + "\n" : result;
    }

    /// <summary>Le catalogue place ses clés par ordre alphabétique : « kernel » peut précéder ou suivre « sources ».</summary>
    private List<string> Section(int line) => _before.Count > line && Find(_before) == line ? _before : _after;

    private int? KernelLine() => Find(_before) ?? Find(_after);

    private static int? Find(List<string> lines)
    {
        var start = lines.FindIndex(l => l.StartsWith("kernel:", StringComparison.Ordinal));
        for (var i = start + 1; start >= 0 && i < lines.Count && Indent(lines[i]) > 0; i++)
        {
            if (lines[i].TrimStart().StartsWith("default:", StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }

    internal static int Indent(string line) => line.Length - line.TrimStart(' ').Length;
}

/// <summary>Système du catalogue : ses clés, chacune avec ses lignes.</summary>
internal sealed class InstallSource
{
    private readonly List<(string Key, List<string> Lines)> _keys = [];
    private readonly string _indent;

    internal InstallSource(IEnumerable<string> lines, int indent)
    {
        _indent = new string(' ', indent);
        foreach (var line in lines)
        {
            var rest = line.Length > indent ? line[indent..] : string.Empty;
            var colon = rest.IndexOf(':', StringComparison.Ordinal);
            if (_keys.Count == 0 || (InstallSources.Indent(line) == indent && !rest.StartsWith('-') && colon > 0))
            {
                _keys.Add((colon > 0 ? rest[..colon] : rest, [line]));
            }
            else
            {
                _keys[^1].Lines.Add(line);
            }
        }
    }

    public string? Id => this["id"];

    /// <summary>Fichier du système sans son extension (<c>minimal.standard</c>).</summary>
    public string? Path
    {
        get => Name(this["path"]);
        set => this["path"] = value + ".squashfs";
    }

    public bool IsDefault
    {
        get => this["default"] == "true";
        set => this["default"] = value ? "true" : "false";
    }

    /// <summary>Le système est fait de plusieurs couches, que nomme son chemin.</summary>
    public bool IsLayered
    {
        get => this["type"] == "fsimage-layered";
        set => this["type"] = value ? "fsimage-layered" : "fsimage";
    }

    /// <summary>Langues livrées dans une couche à part ; « » : sans langue. Vide si le catalogue n'en nomme pas.</summary>
    public IReadOnlyList<string> Languages
    {
        get => Lines("preinstalled_langs").Skip(1).Select(l => l.Trim().TrimStart('-').Trim().Trim('\'', '"')).ToList();
        set
        {
            var at = _keys.FindIndex(k => k.Key == "preinstalled_langs");
            if (value.Count == 0)
            {
                Remove("preinstalled_langs");
            }
            else if (at >= 0)
            {
                _keys[at] = ("preinstalled_langs", [_indent + "preinstalled_langs:", .. value.Select(v => $"{_indent}- {(v.Length > 0 ? v : "''")}")]);
            }
        }
    }

    /// <summary>Systèmes de remplacement (chiffrement par TPM), sans leur extension.</summary>
    public IReadOnlyList<string> Variations => Lines("variations").Select(l => l.Trim()).Where(l => l.StartsWith("path:", StringComparison.Ordinal)).Select(l => Name(l["path:".Length..].Trim())!).ToList();

    /// <summary>Valeur d'une clé d'une ligne ; null si elle est absente. L'écrire garde sa place.</summary>
    public string? this[string key]
    {
        get => Lines(key) is [var line, ..] ? line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().Trim('\'', '"') : null;
        set
        {
            var line = $"{_indent}{key}: {value}";
            var at = _keys.FindIndex(k => k.Key == key);
            if (at >= 0)
            {
                _keys[at] = (key, [line]);
            }
            else
            {
                _keys.Add((key, [line]));
            }
        }
    }

    public void Remove(string key) => _keys.RemoveAll(k => k.Key == key);

    internal IEnumerable<string> Lines() => _keys.SelectMany(k => k.Lines);

    private List<string> Lines(string key) => _keys.FirstOrDefault(k => k.Key == key).Lines ?? [];

    private static string? Name(string? path)
    {
        var name = path?.Trim('\'', '"');
        return name is null ? null : name[..(name.LastIndexOf('.') is > 0 and var dot ? dot : name.Length)];
    }

    /// <summary>Couches d'un système en couches, de la plus basse à la plus haute (<c>a</c>, <c>a.b</c>, <c>a.b.c</c>).</summary>
    public static IEnumerable<string> Stack(string path)
    {
        for (var dot = path.IndexOf('.', StringComparison.Ordinal); dot >= 0; dot = path.IndexOf('.', dot + 1))
        {
            yield return path[..dot];
        }

        yield return path;
    }

    /// <summary>Toutes les couches que l'installeur peut employer pour ce système.</summary>
    public IEnumerable<string> Layers()
    {
        var paths = new List<string> { Path ?? string.Empty };
        paths.AddRange(Variations);
        var languages = Languages.Select(l => l.Length > 0 ? l : LinuxImageModule.NoLanguage).ToList();
        return paths.SelectMany(p => (IsLayered ? Stack(p) : [p]).Concat(languages.Select(l => $"{p}.{l}"))).Distinct(StringComparer.Ordinal);
    }
}
