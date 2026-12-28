using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Additions;

/// <summary>Tâches planifiées au format XML de Windows (schéma 1.2, <c>Task Scheduler Schema</c>).</summary>
internal static class ScheduledTasks
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>Dossier (<c>\</c> ou <c>\Dossier\</c>) et nom, ou null si le nom ne convient pas.</summary>
    public static (string Folder, string Name)? SplitName(string? value)
    {
        var parts = (value ?? string.Empty).Trim().Replace('/', '\\').TrimStart('\\').Split('\\');
        if (parts.Any(p => p.Trim().Length == 0 || p.Trim() is "." or ".." || p.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 || p.Any(char.IsControl)))
        {
            return null;
        }

        return (parts.Length == 1 ? "\\" : "\\" + string.Join('\\', parts[..^1]) + "\\", parts[^1].Trim());
    }

    public static bool IsTime(string? value) => TimeOnly.TryParseExact(value?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>Null si le texte est une tâche exportée, sinon le motif du refus.</summary>
    public static string? CheckXml(string text)
    {
        try
        {
            var root = XDocument.Parse(text).Root;
            return root?.Name == Ns + "Task" && root.Element(Ns + "Actions") is not null ? null : "ce n'est pas une tâche exportée par Windows";
        }
        catch (XmlException ex)
        {
            return "XML invalide, ligne " + ex.LineNumber.ToString(CultureInfo.InvariantCulture);
        }
    }

    public static string BuildXml(ScheduledTaskAddition task)
    {
        var system = task.RunAs == TaskPrincipalKind.System;
        var document = new XElement(
            Ns + "Task",
            new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo", new XElement(Ns + "URI", string.Concat(SplitName(task.Name)!.Value.Folder, SplitName(task.Name)!.Value.Name))),
            new XElement(Ns + "Triggers", Trigger(task)),
            new XElement(
                Ns + "Principals",
                new XElement(
                    Ns + "Principal",
                    new XAttribute("id", "Author"),
                    system ? new XElement(Ns + "UserId", "S-1-5-18") : new XElement(Ns + "GroupId", "S-1-5-32-545"),
                    new XElement(Ns + "RunLevel", task.HighestPrivileges ? "HighestAvailable" : "LeastPrivilege"))),
            new XElement(
                Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "StartWhenAvailable", "true"),
                new XElement(Ns + "Enabled", "true"),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S")),
            new XElement(
                Ns + "Actions",
                new XAttribute("Context", "Author"),
                new XElement(
                    Ns + "Exec",
                    new XElement(Ns + "Command", task.Program!.Trim()),
                    string.IsNullOrWhiteSpace(task.Arguments) ? null : new XElement(Ns + "Arguments", task.Arguments.Trim()))));
        return "<?xml version=\"1.0\"?>\r\n" + document.ToString().ReplaceLineEndings("\r\n") + "\r\n";
    }

    /// <summary>
    /// Tâche <c>\NTLike\NetworkDrives</c> : dans la session de l'utilisateur, à son ouverture et à chaque connexion à un réseau
    /// (événement 10000 de <c>NetworkProfile</c> : Wi-Fi ou VPN établi plus tard).
    /// </summary>
    public static string BuildNetworkDrivesXml()
    {
        const string Channel = "Microsoft-Windows-NetworkProfile/Operational";
        var query = new XElement(
            "QueryList",
            new XElement("Query", new XAttribute("Id", "0"), new XAttribute("Path", Channel), new XElement("Select", new XAttribute("Path", Channel), "*[System[EventID=10000]]")));
        var document = new XElement(
            Ns + "Task",
            new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo", new XElement(Ns + "URI", @"\NTLike\NetworkDrives")),
            new XElement(
                Ns + "Triggers",
                new XElement(Ns + "LogonTrigger", new XElement(Ns + "Enabled", "true")),
                new XElement(Ns + "EventTrigger", new XElement(Ns + "Enabled", "true"), new XElement(Ns + "Subscription", query.ToString(SaveOptions.DisableFormatting)))),
            new XElement(
                Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", "Author"), new XElement(Ns + "GroupId", "S-1-5-32-545"), new XElement(Ns + "RunLevel", "LeastPrivilege"))),
            new XElement(
                Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "Parallel"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "StartWhenAvailable", "true"),
                new XElement(Ns + "Enabled", "true"),
                new XElement(Ns + "ExecutionTimeLimit", "PT15M")),
            new XElement(
                Ns + "Actions",
                new XAttribute("Context", "Author"),
                new XElement(
                    Ns + "Exec",
                    new XElement(Ns + "Command", @"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"),
                    new XElement(Ns + "Arguments", $@"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{PayloadConventions.RootCmdExpression}\{NetworkAdapters.Folder}\{NetworkDrives.ScriptName}"""))));
        return document.ToString();
    }

    private static XElement Trigger(ScheduledTaskAddition task)
    {
        var enabled = new XElement(Ns + "Enabled", "true");
        switch (task.Trigger)
        {
            case TaskTriggerKind.Startup:
                return new XElement(Ns + "BootTrigger", enabled);
            case TaskTriggerKind.Logon:
                return new XElement(Ns + "LogonTrigger", enabled);
            default:
                // Date passée, un lundi : seule l'heure compte.
                var start = new XElement(Ns + "StartBoundary", "2024-01-01T" + task.Time.Trim() + ":00");
                var schedule = task.Trigger == TaskTriggerKind.Daily
                    ? new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", "1"))
                    : new XElement(
                        Ns + "ScheduleByWeek",
                        new XElement(Ns + "DaysOfWeek", new XElement(Ns + "Monday")),
                        new XElement(Ns + "WeeksInterval", "1"));
                return new XElement(Ns + "CalendarTrigger", start, enabled, schedule);
        }
    }
}
