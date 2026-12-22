using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Tâches planifiées d'une image : cache du registre (<c>Schedule\TaskCache</c>) et définitions XML
/// (<c>Windows\System32\Tasks</c>). Une tâche présente d'un seul côté est listée aussi.
/// </summary>
internal sealed class ScheduledTaskReader(ImageFileTree files, ImageHives hives, IndirectStringResolver texts)
{
    private const string TaskFolder = @"Windows\System32\Tasks";
    private const string CacheKey = @"Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache";
    private const int MaxFolderDepth = 32;
    private const string BootText = "Démarrage";
    private const string LogonText = "Ouverture de session";
    private const string MaintenanceText = "Maintenance automatique";
    private const ushort ExecAction = 0x6666;
    private const ushort ComAction = 0x7777;

    /// <summary>Clés du cache qui listent les tâches selon leur déclenchement : seule indication quand la définition XML manque.</summary>
    private static readonly (string Key, string Trigger)[] CachedStarts = [("Boot", BootText), ("Logon", LogonText), ("Maintenance", MaintenanceText)];

    public IReadOnlyList<ImageTaskInfo> Read(CancellationToken cancellationToken)
    {
        var tasks = new SortedDictionary<string, ImageTaskInfo>(StringComparer.OrdinalIgnoreCase);
        var cache = hives.TryOpen(OfflineHiveKind.Software)?.OpenKey(CacheKey);
        var definitions = cache?.OpenSubKey("Tasks")?.EnumerateSubKeys().GroupBy(k => TrimId(k.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase) ?? [];
        var starts = CachedStarts.Select(s => (s.Trigger, Ids: (cache?.OpenSubKey(s.Key)?.EnumerateSubKeys() ?? []).Select(k => TrimId(k.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase))).ToList();
        if (cache?.OpenSubKey("Tree") is { } tree)
        {
            foreach (var (path, id) in Tree(tree, string.Empty, 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var task = new ImageTaskInfo(path) { Id = id, Triggers = [.. starts.Where(s => s.Ids.Contains(id)).Select(s => s.Trigger)] };
                tasks[path] = definitions.TryGetValue(id, out var definition) ? FromRegistry(task, definition) : task;
            }
        }

        if (files.FindDirectory(TaskFolder) is { } folder)
        {
            foreach (var (path, file) in Files(folder, string.Empty, 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var known = tasks.GetValueOrDefault(path) ?? new ImageTaskInfo(path);
                tasks[path] = FromFile(known with { HasDefinitionFile = true }, file);
            }
        }

        return [.. tasks.Values];
    }

    /// <summary>Complète une tâche d'après sa définition XML ; la rend telle quelle si le document est illisible.</summary>
    internal ImageTaskInfo FromXml(ImageTaskInfo task, byte[] content)
    {
        XElement? root;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(content), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            root = XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return task;
        }

        var registration = Child(root, "RegistrationInfo");
        var settings = Child(root, "Settings");
        var triggers = (Child(root, "Triggers")?.Elements() ?? []).Where(t => !IsFalse(Child(t, "Enabled"))).Select(DescribeTrigger).Distinct().ToList();
        if (Child(settings, "MaintenanceSettings") is not null)
        {
            triggers.Add(MaintenanceText);
        }

        return task with
        {
            Enabled = !IsFalse(Child(settings, "Enabled")),
            IsHidden = string.Equals(Child(settings, "Hidden")?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            Description = texts.Resolve(Child(registration, "Description")?.Value) ?? task.Description,
            Author = texts.Resolve(Child(registration, "Author")?.Value) ?? task.Author,
            Action = Join((Child(root, "Actions")?.Elements() ?? []).Select(DescribeAction)) ?? task.Action,
            Account = Child(Child(root, "Principals")?.Elements().FirstOrDefault(), "UserId")?.Value.Trim()
                ?? Child(Child(root, "Principals")?.Elements().FirstOrDefault(), "GroupId")?.Value.Trim()
                ?? task.Account,
            Triggers = triggers,
        };
    }

    /// <summary>Actions codées dans la valeur <c>Actions</c> du cache ; null si elles sont illisibles.</summary>
    internal static string? DecodeActions(ReadOnlySpan<byte> data)
    {
        var reader = new BlobReader(data);
        if (!reader.TryReadUInt16(out var version) || version is < 1 or > 3 || (version > 1 && !reader.TryReadText(out _)))
        {
            return null;
        }

        var actions = new List<string>();
        while (reader.TryReadUInt16(out var kind) && reader.TryReadText(out _))
        {
            if (kind == ExecAction)
            {
                if (!reader.TryReadText(out var command) || !reader.TryReadText(out var arguments) || !reader.TryReadText(out _))
                {
                    break;
                }

                actions.Add(string.IsNullOrEmpty(arguments) ? command : command + " " + arguments);
                if (version == 3 && !reader.TryReadUInt16(out _))
                {
                    break;
                }
            }
            else if (kind == ComAction)
            {
                if (!reader.TryReadGuid(out var handler) || !reader.TryReadText(out _))
                {
                    break;
                }

                actions.Add(handler.ToString("B").ToUpperInvariant());
            }
            else
            {
                break;
            }
        }

        return Join(actions);
    }

    /// <summary>
    /// État codé dans la valeur <c>Triggers</c> du cache : l'en-tête contient un entier de 32 bits dont le bit 0x400000 dit que la
    /// tâche est active ; null si la valeur est illisible.
    /// </summary>
    internal static bool? DecodeEnabled(ReadOnlySpan<byte> data) =>
        data.Length >= 44 && data[0] is >= 0x15 and <= 0x17 ? (BinaryPrimitives.ReadUInt32LittleEndian(data[40..]) & 0x400000) != 0 : null;

    private ImageTaskInfo FromRegistry(ImageTaskInfo task, RegistryHiveKey definition) => task with
    {
        Description = texts.Resolve(definition.GetString("Description")),
        Author = texts.Resolve(definition.GetString("Author")),
        Action = DecodeActions(definition.GetValue("Actions")?.GetData()),
        Enabled = DecodeEnabled(definition.GetValue("Triggers")?.GetData()) ?? true,
    };

    private ImageTaskInfo FromFile(ImageTaskInfo task, FileInfo file) =>
        ImageFileTree.TryRead(file) is { } content ? FromXml(task, content) : task;

    private static IEnumerable<(string Path, string Id)> Tree(RegistryHiveKey key, string path, int depth)
    {
        foreach (var child in key.EnumerateSubKeys())
        {
            var childPath = path + "\\" + child.Name;
            if (child.GetString("Id") is { Length: > 0 } id)
            {
                yield return (childPath, TrimId(id));
            }

            if (depth < MaxFolderDepth)
            {
                foreach (var task in Tree(child, childPath, depth + 1))
                {
                    yield return task;
                }
            }
        }
    }

    private IEnumerable<(string Path, FileInfo File)> Files(DirectoryInfo folder, string path, int depth)
    {
        foreach (var entry in files.Enumerate(folder))
        {
            var entryPath = path + "\\" + entry.Name;
            if (entry is FileInfo file)
            {
                yield return (entryPath, file);
            }
            else if (depth < MaxFolderDepth)
            {
                foreach (var task in Files((DirectoryInfo)entry, entryPath, depth + 1))
                {
                    yield return task;
                }
            }
        }
    }

    private static string TrimId(string id) => id.Trim('\0', ' ');

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static bool IsFalse(XElement? element) => string.Equals(element?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    private static string? Join(IEnumerable<string> actions) => string.Join(" ; ", actions.Where(a => a.Length > 0)) is { Length: > 0 } text ? text : null;

    private static string DescribeAction(XElement action) => action.Name.LocalName switch
    {
        "Exec" => string.Join(' ', new[] { Child(action, "Command")?.Value.Trim(), Child(action, "Arguments")?.Value.Trim() }.Where(p => !string.IsNullOrEmpty(p))),
        "ComHandler" => Child(action, "ClassId")?.Value.Trim() ?? string.Empty,
        "SendEmail" => "Courrier électronique",
        "ShowMessage" => "Message",
        _ => action.Name.LocalName,
    };

    private static string DescribeTrigger(XElement trigger) => trigger.Name.LocalName switch
    {
        "BootTrigger" => BootText,
        "LogonTrigger" => LogonText,
        "IdleTrigger" => "Inactivité",
        "RegistrationTrigger" => "Inscription de la tâche",
        "EventTrigger" => "Événement",
        "SessionStateChangeTrigger" => "Changement de session",
        "WnfStateChangeTrigger" => "État de Windows",
        "TimeTrigger" => Child(trigger, "Repetition") is null ? "Date" + StartTime(trigger, "dd/MM/yyyy HH:mm", " ") : "Répétition" + Interval(trigger),
        "CalendarTrigger" => DescribeCalendar(trigger) + StartTime(trigger, "HH:mm", " à "),
        _ => trigger.Name.LocalName,
    };

    private static string DescribeCalendar(XElement trigger)
    {
        if (Child(trigger, "ScheduleByDay") is { } day)
        {
            return Every(day, "DaysInterval", "Tous les", "jours");
        }

        return Child(trigger, "ScheduleByWeek") is { } week ? Every(week, "WeeksInterval", "Toutes les", "semaines") : "Tous les mois";

        static string Every(XElement schedule, string name, string prefix, string unit) =>
            int.TryParse(Child(schedule, name)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 1
                ? string.Create(CultureInfo.InvariantCulture, $"{prefix} {count} {unit}")
                : $"{prefix} {unit}";
    }

    private static string StartTime(XElement trigger, string format, string separator) =>
        DateTimeOffset.TryParse(Child(trigger, "StartBoundary")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            ? separator + start.ToString(format, CultureInfo.InvariantCulture)
            : string.Empty;

    private static string Interval(XElement trigger)
    {
        try
        {
            return XmlConvert.ToTimeSpan(Child(Child(trigger, "Repetition"), "Interval")?.Value ?? string.Empty) switch
            {
                { TotalDays: >= 1 } days => string.Create(FrenchFormat.Culture, $" ({days.TotalDays:0.#} j)"),
                { TotalHours: >= 1 } hours => string.Create(FrenchFormat.Culture, $" ({hours.TotalHours:0.#} h)"),
                var minutes => string.Create(FrenchFormat.Culture, $" ({minutes.TotalMinutes:0.#} min)"),
            };
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>Lecture bornée d'une valeur binaire du cache des tâches.</summary>
    private ref struct BlobReader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _rest = data;

        public bool TryReadUInt16(out ushort value) => BinaryPrimitives.TryReadUInt16LittleEndian(_rest, out value) && Skip(2);

        public bool TryReadGuid(out Guid value)
        {
            value = _rest.Length >= 16 ? new Guid(_rest[..16]) : Guid.Empty;
            return _rest.Length >= 16 && Skip(16);
        }

        /// <summary>Texte UTF-16 précédé de sa taille en octets.</summary>
        public bool TryReadText(out string value)
        {
            value = string.Empty;
            if (!BinaryPrimitives.TryReadUInt32LittleEndian(_rest, out var size) || size > _rest.Length - 4)
            {
                return false;
            }

            value = Encoding.Unicode.GetString(_rest.Slice(4, (int)size));
            return Skip(4 + (int)size);
        }

        private bool Skip(int count)
        {
            _rest = _rest[count..];
            return true;
        }
    }
}
