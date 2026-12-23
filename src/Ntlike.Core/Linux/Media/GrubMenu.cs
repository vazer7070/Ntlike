using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Menu GRUB 2 (<c>grub.cfg</c>, <c>loopback.cfg</c>) : les entrées sont repérées dans le script, le reste n'est pas interprété.</summary>
internal sealed partial class GrubMenu
{
    private readonly string _text;
    private readonly List<Entry> _entries = [];

    /// <summary>Place des entrées ajoutées : avant la première, hors de toute condition.</summary>
    private int _insertAt = -1;

    private string? _default;
    private int? _timeout;

    public GrubMenu(string text)
    {
        _text = text;
        Parse();
    }

    public bool HasEntries => _entries.Count > 0;

    /// <summary>Entrées d'un premier niveau : celles que compte <c>default</c>.</summary>
    private IEnumerable<Entry> Top => _entries.Where(e => e.Parent is null);

    public IEnumerable<LinuxMenuEntry> Read()
    {
        var first = OriginalDefault();
        return _entries.Select(e => new LinuxMenuEntry(e.Title)
        {
            Kernel = e.Kernels.FirstOrDefault() is { Words.Count: > 0 } kernel ? kernel.Words[0].Value : null,
            Initrds = e.Initrd?.Words.Select(w => w.Value).ToList() ?? [],
            Parameters = Line(e)?.Media.Select(w => w.Value).ToList() ?? [],
            InstalledParameters = Line(e)?.Installed.Select(w => w.Value).ToList() ?? [],
            IsDefault = e == first,
        });
    }

    /// <summary>Texte du menu changé, ou null s'il reste le même.</summary>
    public string? Apply(BootMenuChanges changes)
    {
        var edits = new List<(int Start, int End, string Text)>();
        var removed = _entries.Where(e => changes.IsRemoved(e.Title)).ToHashSet();
        foreach (var entry in removed.Where(e => !e.Parents.Any(removed.Contains)))
        {
            // Un bloc vide est une erreur de syntaxe : une affectation sans effet garde sa place dans une condition ou un sous-menu.
            edits.Add((entry.Start, entry.End, entry.IsNested ? entry.Indent + "set ntlike=1\n" : string.Empty));
        }

        removed.UnionWith(_entries.Where(e => e.Parents.Any(removed.Contains)));
        var kept = _entries.Where(e => !removed.Contains(e)).ToList();
        foreach (var command in kept.Where(e => e.StartsImage).SelectMany(e => e.Kernels).Where(c => c.Words.Count > 0))
        {
            var line = new KernelLine(command.Words.Skip(1), Quote);
            var before = line.ToString();
            var after = line.Change(changes, command.Words[0].Value).ToString();
            if (after != before)
            {
                edits.Add((command.ArgumentsStart, command.End, after.Length > 0 ? " " + after : string.Empty));
            }
        }

        if (changes.Initrds.Count > 0)
        {
            edits.AddRange(kept.Where(e => e.StartsImage).Select(e => (e.Initrd!.End, e.Initrd.End, string.Concat(changes.Initrds.Select(i => " " + Quote(i))))));
        }

        var main = _entries.FirstOrDefault(e => e.StartsImage);
        var end = new StringBuilder();
        if (main is not null)
        {
            if (changes.Entries.Count > 0)
            {
                edits.Add((_insertAt, _insertAt, string.Concat(changes.Entries.Select(e => Text(e, main, changes)))));
            }

            if (DefaultFor(changes, kept) is { } value)
            {
                end.Append("set default=").Append(Quote(value)).Append('\n');
            }

            if (changes.TimeoutFor(_timeout is < 0 ? null : _timeout) is { } seconds)
            {
                end.Append("set timeout_style=menu\nset timeout=").Append(Math.Max(-1, seconds).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        if (edits.Count == 0 && end.Length == 0)
        {
            return null;
        }

        var text = Edit(_text, edits);

        // Les dernières valeurs écrites l'emportent, quelles que soient celles du menu.
        return end.Length == 0 ? text : text + (text.EndsWith('\n') ? string.Empty : "\n") + end;
    }

    /// <summary>Entrée ajoutée : copie de l'entrée principale, avec ses paramètres.</summary>
    private string Text(LinuxBootEntry entry, Entry main, BootMenuChanges changes)
    {
        var kernel = main.Kernels[0];
        var initrd = main.Initrd!;
        var line = Line(main)!.Change(changes, kernel.Words[0].Value);
        line.Remove(entry.Without);
        line.Add(entry.Parameters);
        var body = Edit(
            _text[main.BodyStart..main.BodyEnd],
            [
                (kernel.Start - main.BodyStart, kernel.End - main.BodyStart, string.Join(' ', new[] { entry.Kernel is { } k ? Quote(k) : kernel.Words[0].Raw, line.ToString() }.Where(s => s.Length > 0))),
                (initrd.Start - main.BodyStart, initrd.End - main.BodyStart, string.Join(' ', (entry.Initrd is { } i ? [Quote(i)] : initrd.Words.Select(w => w.Raw)).Concat(changes.Initrds.Concat(entry.Initrds).Select(Quote)))),
            ]);
        var classes = string.Concat(main.Classes.Select(c => " --class " + c));
        return $"menuentry {Literal(entry.Title)}{classes} --id {BootMenuChanges.NameOf(entry)} {{{(body.StartsWith('\n') ? string.Empty : "\n")}{body}}}\n";
    }

    /// <summary>Valeur de <c>default</c> à écrire, ou null si celle du menu convient encore.</summary>
    private string? DefaultFor(BootMenuChanges changes, List<Entry> kept)
    {
        if (changes.DefaultEntry is { } added)
        {
            return BootMenuChanges.NameOf(added);
        }

        var asked = changes.DefaultIndex is { } index
            ? kept.Where(e => e.Parent is null).ElementAtOrDefault(index - changes.Entries.Count)
            : kept.FirstOrDefault(e => changes.IsDefaultTitle(e.Title));
        if (asked is not null)
        {
            return Reference(asked, changes, kept);
        }

        if (changes.Entries.Count == 0 && kept.Count == _entries.Count)
        {
            return null;
        }

        // Les entrées ont changé de numéro : celle que le menu choisissait est redonnée par son nom.
        var original = OriginalDefault();
        return (original is not null && kept.Contains(original) ? original : kept.FirstOrDefault()) is { } entry ? Reference(entry, changes, kept) : null;
    }

    /// <summary>Entrée que le menu d'origine démarre seul.</summary>
    private Entry? OriginalDefault() => int.TryParse(_default ?? "0", System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
        ? Top.ElementAtOrDefault(index)
        : _entries.FirstOrDefault(e => e.Id == _default || e.Title == _default || Path(e) == _default);

    /// <summary>Nom d'une entrée pour <c>default</c> : son identifiant ou son titre, avec ceux de ses sous-menus ; son numéro si le titre se calcule.</summary>
    private static string Reference(Entry entry, BootMenuChanges changes, List<Entry> kept) => entry.Parent is null && entry.Id is null && entry.Title.Contains('$', StringComparison.Ordinal)
        ? (changes.Entries.Count + kept.Where(e => e.Parent is null).TakeWhile(e => e != entry).Count()).ToString(System.Globalization.CultureInfo.InvariantCulture)
        : Path(entry);

    private static string Path(Entry entry) => (entry.Parent is { } parent ? Path(parent) + ">" : string.Empty) + (entry.Id ?? entry.Title).Replace(">", ">>", StringComparison.Ordinal);

    private static KernelLine? Line(Entry entry) => entry.Kernels.FirstOrDefault() is { Words.Count: > 0 } kernel ? new KernelLine(kernel.Words.Skip(1), Quote) : null;

    private static string Edit(string text, IEnumerable<(int Start, int End, string Text)> edits)
    {
        var result = new StringBuilder(text);
        foreach (var (start, end, replacement) in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
        {
            result.Remove(start, end - start).Insert(start, replacement);
        }

        return result.ToString();
    }

    /// <summary>« ; &amp; | &lt; &gt; $ { } » et les espaces ont un sens pour GRUB : le mot est alors mis entre apostrophes.</summary>
    private static string Quote(string word) => PlainWord().IsMatch(word) ? word : Literal(word);

    private static string Literal(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    [GeneratedRegex(@"^[\w./:=,@%+-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainWord();

    private enum TokenKind
    {
        Word,

        /// <summary>Fin d'une commande : saut de ligne ou « ; ».</summary>
        End,

        Open,

        Close,
    }

    private readonly record struct Token(TokenKind Kind, int Start, int End);

    /// <summary>Commande <c>linux</c> ou <c>initrd</c> : ses mots et leur place, sans le nom de la commande.</summary>
    private sealed record Command(int Start, int ArgumentsStart, int End, IReadOnlyList<KernelWord> Words);

    private sealed class Entry
    {
        public required int Start { get; init; }

        public required string Indent { get; init; }

        /// <summary>Dans une condition ou un sous-menu.</summary>
        public required bool IsNested { get; init; }

        public Entry? Parent { get; init; }

        public string Title { get; set; } = string.Empty;

        public string? Id { get; set; }

        /// <summary>Classes, telles qu'écrites, pour l'icône des thèmes.</summary>
        public List<string> Classes { get; } = [];

        public int BodyStart { get; set; }

        public int BodyEnd { get; set; }

        public int End { get; set; }

        public List<Command> Kernels { get; } = [];

        public Command? Initrd { get; set; }

        public bool StartsImage => Kernels.Count > 0 && Kernels[0].Words.Count > 0 && Initrd is { Words.Count: > 0 };

        public IEnumerable<Entry> Parents
        {
            get
            {
                for (var parent = Parent; parent is not null; parent = parent.Parent)
                {
                    yield return parent;
                }
            }
        }
    }

    /// <summary>Bloc ouvert par une accolade : une entrée, ou autre chose (fonction).</summary>
    private sealed class Block(Entry? entry)
    {
        public Entry? Entry { get; } = entry;

        /// <summary>Conditions et boucles ouvertes dans ce bloc.</summary>
        public int Conditions { get; set; }
    }

    private void Parse()
    {
        var tokens = Tokenize(_text);
        var blocks = new Stack<Block>([new Block(null)]);
        var first = -1;
        var outer = -1;
        var isCommand = true;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            switch (token.Kind)
            {
                case TokenKind.End:
                    isCommand = true;
                    continue;
                case TokenKind.Open:
                    blocks.Push(new Block(null));
                    isCommand = true;
                    continue;
                case TokenKind.Close:
                    if (blocks.Count > 1 && blocks.Pop().Entry is { } closed)
                    {
                        closed.BodyEnd = token.Start;
                        closed.End = EndOfLine(token.End);
                    }

                    isCommand = true;
                    continue;
            }

            if (!isCommand)
            {
                continue;
            }

            var block = blocks.Peek();
            var name = _text[token.Start..token.End];
            isCommand = false;
            switch (name)
            {
                case "if" or "while" or "until" or "for":
                    outer = blocks.Count == 1 && block.Conditions == 0 ? StartOfLine(token.Start) : outer;
                    block.Conditions++;
                    isCommand = name != "for";
                    break;
                case "elif" or "then" or "else" or "do":
                    isCommand = true;
                    break;
                case "fi" or "done":
                    block.Conditions = Math.Max(0, block.Conditions - 1);
                    break;
                case "set" when blocks.Count == 1 && i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Word:
                    ReadSetting(Value(tokens[i + 1]));
                    break;
                case "menuentry" or "submenu":
                    var parent = blocks.Select(b => b.Entry).FirstOrDefault(e => e is not null);
                    var start = StartOfLine(token.Start);
                    var entry = new Entry
                    {
                        Start = start,
                        Indent = _text[start..token.Start],
                        IsNested = parent is not null || blocks.Any(b => b.Conditions > 0) || blocks.Count > 1,
                        Parent = parent,
                    };
                    for (i++; i < tokens.Count && tokens[i].Kind == TokenKind.Word; i++)
                    {
                        i += ReadHeader(entry, tokens, i);
                    }

                    if (i >= tokens.Count || tokens[i].Kind != TokenKind.Open)
                    {
                        // Entrée sans bloc : rien à en faire.
                        i--;
                        break;
                    }

                    entry.BodyStart = tokens[i].End;
                    entry.BodyEnd = entry.End = _text.Length;
                    _entries.Add(entry);
                    first = first >= 0 ? first : blocks.Any(b => b.Conditions > 0) && outer >= 0 ? outer : start;
                    blocks.Push(new Block(entry));
                    isCommand = true;
                    break;
                case "linux" or "linuxefi" or "linux16" or "initrd" or "initrdefi" or "initrd16" when blocks.Select(b => b.Entry).FirstOrDefault(e => e is not null) is { } current:
                    var words = tokens.Skip(i + 1).TakeWhile(t => t.Kind == TokenKind.Word).ToList();
                    if (words.Count > 0)
                    {
                        var command = new Command(words[0].Start, words[0].End, words[^1].End, words.Select(w => new KernelWord(_text[w.Start..w.End], Value(w))).ToList());
                        if (name[0] == 'l')
                        {
                            current.Kernels.Add(command);
                        }
                        else
                        {
                            current.Initrd ??= command;
                        }
                    }

                    i += words.Count;
                    break;
            }
        }

        _insertAt = first;
    }

    /// <summary>Lit un mot de l'en-tête d'une entrée ; rend le nombre de mots de plus qu'il prend.</summary>
    private int ReadHeader(Entry entry, List<Token> tokens, int index)
    {
        var word = Value(tokens[index]);
        var next = index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Word ? tokens[index + 1] : (Token?)null;
        switch (word)
        {
            case "--id" or "$menuentry_id_option" or "${menuentry_id_option}" when next is { } id:
                entry.Id = Value(id);
                return 1;
            case "--class" when next is { } name:
                entry.Classes.Add(_text[name.Start..name.End]);
                return 1;
            case "--users" or "--hotkey" or "--source" when next is not null:
                return 1;
        }

        if (word.StartsWith("--id=", StringComparison.Ordinal))
        {
            entry.Id = word["--id=".Length..];
        }
        else if (word.StartsWith("--class=", StringComparison.Ordinal))
        {
            entry.Classes.Add(Quote(word["--class=".Length..]));
        }
        else if (entry.Title.Length == 0 && !word.StartsWith("--", StringComparison.Ordinal))
        {
            entry.Title = word;
        }

        return 0;
    }

    private void ReadSetting(string setting)
    {
        if (setting.StartsWith("default=", StringComparison.Ordinal))
        {
            _default = setting["default=".Length..];
        }
        else if (setting.StartsWith("timeout=", StringComparison.Ordinal)
            && int.TryParse(setting["timeout=".Length..], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            _timeout = seconds;
        }
    }

    /// <summary>Début de la ligne si seul du blanc précède, sinon la position elle-même.</summary>
    private int StartOfLine(int position)
    {
        var start = position;
        while (start > 0 && _text[start - 1] is ' ' or '\t')
        {
            start--;
        }

        return start == 0 || _text[start - 1] == '\n' ? start : position;
    }

    /// <summary>Position après le saut de ligne si seul du blanc suit, sinon la position elle-même.</summary>
    private int EndOfLine(int position)
    {
        var end = position;
        while (end < _text.Length && _text[end] is ' ' or '\t' or '\r')
        {
            end++;
        }

        return end == _text.Length ? end : _text[end] == '\n' ? end + 1 : position;
    }

    private string Value(Token token) => Unquote(_text[token.Start..token.End]);

    private static string Unquote(string raw)
    {
        if (raw.IndexOfAny(['\'', '"', '\\']) < 0)
        {
            return raw;
        }

        var value = new StringBuilder(raw.Length);
        var quote = '\0';
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (quote == '\0' && c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == quote && quote != '\0')
            {
                quote = '\0';
            }
            else if (c == '\\' && quote != '\'' && i + 1 < raw.Length && (quote == '\0' || raw[i + 1] is '"' or '\\' or '$'))
            {
                value.Append(raw[++i]);
            }
            else
            {
                value.Append(c);
            }
        }

        return value.ToString();
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '\n' or ';' or '{' or '}')
            {
                tokens.Add(new Token(c switch { '{' => TokenKind.Open, '}' => TokenKind.Close, _ => TokenKind.End }, i, i + 1));
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '\\' && IsLineBreak(text, i + 1, out var length))
            {
                // Ligne continuée.
                i += 1 + length;
            }
            else if (c == '#')
            {
                i = IndexOrEnd(text, '\n', i);
            }
            else
            {
                var start = i;
                i = EndOfWord(text, i);
                tokens.Add(new Token(TokenKind.Word, start, i));
            }
        }

        return tokens;
    }

    private static int EndOfWord(string text, int i)
    {
        while (i < text.Length)
        {
            switch (text[i])
            {
                case '\\' when IsLineBreak(text, i + 1, out _):
                    return i;
                case '\\':
                    i = Math.Min(text.Length, i + 2);
                    break;
                case '\'':
                    i = Math.Min(text.Length, IndexOrEnd(text, '\'', i + 1) + 1);
                    break;
                case '"':
                    for (i++; i < text.Length && text[i] != '"'; i++)
                    {
                        i += text[i] == '\\' ? 1 : 0;
                    }

                    i = Math.Min(text.Length, i + 1);
                    break;
                case '$' when i + 1 < text.Length && text[i + 1] == '{':
                    i = Math.Min(text.Length, IndexOrEnd(text, '}', i) + 1);
                    break;
                case ';' or '{' or '}':
                    return i;
                case var c when char.IsWhiteSpace(c):
                    return i;
                default:
                    i++;
                    break;
            }
        }

        return i;
    }

    private static bool IsLineBreak(string text, int i, out int length)
    {
        length = i < text.Length && text[i] == '\n' ? 1 : i + 1 < text.Length && text[i] == '\r' && text[i + 1] == '\n' ? 2 : 0;
        return length > 0;
    }

    private static int IndexOrEnd(string text, char c, int from) => text.IndexOf(c, Math.Min(from, text.Length)) is >= 0 and var at ? at : text.Length;
}
