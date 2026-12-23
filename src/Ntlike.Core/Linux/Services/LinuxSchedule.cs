using System.Globalization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Services;

/// <summary>Moment d'une tâche planifiée : calendrier de systemd, ligne de cron ou raccourci (<c>@daily</c>, <c>@reboot</c>).</summary>
public static partial class LinuxSchedule
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static readonly string[] Days = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    private static readonly string[] Words = ["minutely", "hourly", "daily", "weekly", "monthly", "quarterly", "semiannually", "yearly"];

    /// <summary>Calendrier de systemd : jours, date et heure ; un jour de la semaine s'écrit en anglais.</summary>
    [GeneratedRegex(@"^((Mon|Tue|Wed|Thu|Fri|Sat|Sun)[a-z]*([,.]{1,2}(Mon|Tue|Wed|Thu|Fri|Sat|Sun)[a-z]*)*,?)?\s*([0-9*.,/~]+(-[0-9*.,/~]+){1,2})?\s*([0-9*.,/]+(:[0-9*.,/]+){1,2})?(\s+[A-Za-z_]+(/[A-Za-z_+-]+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Calendar();

    [GeneratedRegex(@"^(?<from>\*|[0-9A-Za-z]+)(-(?<to>[0-9A-Za-z]+))?(/(?<step>[0-9]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Item();

    /// <summary>Lignes de la section <c>[Timer]</c> ; null si le moment n'est pas compris.</summary>
    public static IReadOnlyList<string>? Timer(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Contains('\n', StringComparison.Ordinal))
        {
            return null;
        }

        if (value[0] == '@')
        {
            return value.ToLowerInvariant() switch
            {
                "@reboot" => ["OnBootSec=1min"],
                "@midnight" => ["OnCalendar=daily"],
                "@annually" => ["OnCalendar=yearly"],
                var word when Words.Contains(word[1..], StringComparer.Ordinal) => [$"OnCalendar={word[1..]}"],
                _ => null,
            };
        }

        if (Words.Contains(value.ToLowerInvariant(), StringComparer.Ordinal))
        {
            return [$"OnCalendar={value.ToLowerInvariant()}"];
        }

        var fields = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length == 5 ? Cron(fields) : Calendar().IsMatch(value) ? [$"OnCalendar={value}"] : null;
    }

    /// <summary>Minute, heure, jour du mois, mois, jour de la semaine.</summary>
    private static IReadOnlyList<string>? Cron(string[] fields)
    {
        if (Field(fields[0], 0, 59) is not { } minutes || Field(fields[1], 0, 23) is not { } hours || Field(fields[2], 1, 31) is not { } days
            || Field(fields[3], 1, 12, Months) is not { } months || Weekdays(fields[4]) is not { } weekdays)
        {
            return null;
        }

        var time = $"{hours}:{minutes}:00";
        // Quand les deux jours sont donnés, cron prend l'un ou l'autre.
        return weekdays.Length > 0 && days != "*"
            ? [$"OnCalendar=*-{months}-{days} {time}", $"OnCalendar={weekdays} *-{months}-* {time}"]
            : [$"OnCalendar={(weekdays.Length > 0 ? weekdays + " " : string.Empty)}*-{months}-{days} {time}"];
    }

    private static string? Field(string text, int first, int last, string[]? names = null)
    {
        var items = new List<string>();
        foreach (var part in text.Split(','))
        {
            if (Read(part, first, last, names) is not { } item)
            {
                return null;
            }

            var from = item.From.ToString("00", CultureInfo.InvariantCulture);
            var to = item.To.ToString("00", CultureInfo.InvariantCulture);
            items.Add(item switch
            {
                { All: true, Step: null } => "*",
                { All: true } => $"{from}/{item.Step}",
                { Step: null } when item.From == item.To => from,
                { Step: null } => $"{from}..{to}",
                _ => $"{from}..{to}/{item.Step}",
            });
        }

        return items.Contains("*") ? "*" : string.Join(',', items);
    }

    /// <summary>Jours nommés un par un ; vide = tous.</summary>
    private static string? Weekdays(string text)
    {
        var chosen = new HashSet<int>();
        foreach (var part in text.Split(','))
        {
            if (Read(part, 0, 7, Days) is not { } item)
            {
                return null;
            }

            for (var day = item.From; day <= (item.All ? 6 : item.To); day += item.Step ?? 1)
            {
                chosen.Add(day % 7);
            }
        }

        return chosen.Count == 7 ? string.Empty : string.Join(',', chosen.OrderBy(d => (d + 6) % 7).Select(d => Days[d]));
    }

    private static (int From, int To, int? Step, bool All)? Read(string part, int first, int last, string[]? names)
    {
        if (Item().Match(part) is not { Success: true } match)
        {
            return null;
        }

        int? step = match.Groups["step"].Success ? int.Parse(match.Groups["step"].Value, CultureInfo.InvariantCulture) : null;
        if (step == 0)
        {
            return null;
        }

        if (match.Groups["from"].Value == "*")
        {
            return match.Groups["to"].Success ? null : (first, last, step == 1 ? null : step, true);
        }

        if (Number(match.Groups["from"].Value) is not { } from)
        {
            return null;
        }

        var to = match.Groups["to"].Success ? Number(match.Groups["to"].Value) : step is null ? from : last;
        if (to == 0 && from > 0 && names == Days)
        {
            // « Fri-Sun » : dimanche ferme aussi la semaine ; seul, il reste un jour.
            to = 7;
        }

        return to is { } end && from >= first && end <= last && from <= end ? (from, end, step, false) : null;

        int? Number(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number
            : names is not null && Array.FindIndex(names, n => string.Equals(n, value, StringComparison.OrdinalIgnoreCase)) is var index and >= 0 ? index + (names == Months ? 1 : 0)
            : null;
    }
}
