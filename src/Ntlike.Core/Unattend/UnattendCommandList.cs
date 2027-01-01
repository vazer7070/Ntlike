using Ntlike.Core.Files;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Unattend;

/// <summary>Liste de commandes d'un fichier de réponses.</summary>
internal enum CommandListKind
{
    /// <summary><c>Microsoft-Windows-Setup/RunSynchronous</c> (windowsPE).</summary>
    WindowsPE,

    /// <summary><c>Microsoft-Windows-Deployment/RunSynchronous</c> (specialize).</summary>
    Specialize,

    /// <summary><c>Microsoft-Windows-Shell-Setup/FirstLogonCommands</c> (oobeSystem).</summary>
    FirstLogon,
}

/// <summary>Commande normalisée, numérotée dans l'ordre final.</summary>
internal sealed record NormalizedCommand(int Order, string CommandLine, string? Description, bool RequiresUserInput, string? WillReboot);

/// <summary>
/// Fusion des commandes : d'abord les commandes générées par NTLike (dans l'ordre d'insertion), puis celles de
/// l'utilisateur (triées par <see cref="UnattendCommand.Order"/>, ordre d'origine en cas d'égalité), puis celles des
/// autres modules (même tri). Les commandes sont renumérotées de 1 à N.
/// </summary>
internal static class UnattendCommandList
{
    /// <summary>Commandes de première session dans le preset.</summary>
    public const string FirstLogonPath = "unattend.firstLogonCommands";

    private static readonly string[] WillRebootValues = ["Always", "Never", "OnRequest"];

    /// <summary>Commandes de première session retenues, dans leur ordre ; celles qui sont invalides sont signalées par le fichier de réponses.</summary>
    public static IReadOnlyList<UnattendCommand> FirstLogon(UnattendOptions options) =>
        [.. Filter(new IssueSink(), CommandListKind.FirstLogon, options.FirstLogonCommands ?? [], FirstLogonPath)];

    public static IReadOnlyList<NormalizedCommand> Merge(
        IssueSink issues,
        CommandListKind kind,
        IEnumerable<UnattendCommand> generated,
        IReadOnlyList<UnattendCommand> user,
        string userPath,
        IReadOnlyList<UnattendCommand> extra,
        string extraPath)
    {
        var accepted = new List<UnattendCommand>();
        accepted.AddRange(generated);
        accepted.AddRange(Filter(issues, kind, user, userPath));
        accepted.AddRange(Filter(issues, kind, extra, extraPath));

        if (accepted.Count > UnattendValidation.MaxCommandCount)
        {
            issues.Error(
                UnattendIssueCodes.CommandCount,
                $"{accepted.Count} commandes dans la liste {Label(kind)} : {UnattendValidation.MaxCommandCount} au plus.",
                userPath);
        }

        var result = new List<NormalizedCommand>(accepted.Count);
        for (var i = 0; i < accepted.Count; i++)
        {
            var command = accepted[i];
            result.Add(new NormalizedCommand(
                i + 1,
                command.CommandLine.Trim(),
                string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
                kind == CommandListKind.FirstLogon && command.RequiresUserInput,
                kind == CommandListKind.FirstLogon ? null : NormalizeWillReboot(command.WillReboot)));
        }

        return result;
    }

    /// <summary>Commandes activées et valides, dans leur ordre ; les commandes invalides sont signalées dès l'appel.</summary>
    public static IEnumerable<UnattendCommand> Filter(IssueSink issues, CommandListKind kind, IReadOnlyList<UnattendCommand> commands, string path)
    {
        var valid = new List<(int Position, UnattendCommand Command)>();
        for (var i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            var itemPath = $"{path}[{i}]";
            if (command is { Enabled: false })
            {
                continue;
            }

            if (command is null || string.IsNullOrWhiteSpace(command.CommandLine))
            {
                issues.Warn(UnattendIssueCodes.CommandEmpty, $"Commande vide ignorée dans la liste {Label(kind)}.", itemPath);
                continue;
            }

            var line = command.CommandLine.Trim();
            if (line.Any(c => char.IsControl(c) && c != '\t'))
            {
                issues.Error(
                    UnattendIssueCodes.CommandInvalid,
                    $"Commande ignorée dans la liste {Label(kind)} : saut de ligne ou caractère de contrôle.",
                    itemPath,
                    detail: "Utilisez un script.");
                continue;
            }

            if (kind != CommandListKind.FirstLogon && line.Length > UnattendValidation.MaxCommandPathLength)
            {
                issues.Error(
                    UnattendIssueCodes.CommandTooLong,
                    $"Commande ignorée dans la liste {Label(kind)} : {line.Length} caractères, {UnattendValidation.MaxCommandPathLength} au plus.",
                    itemPath,
                    detail: "Utilisez un script.");
                continue;
            }

            if (kind != CommandListKind.FirstLogon && command.WillReboot is not null && NormalizeWillReboot(command.WillReboot) is null)
            {
                issues.Warn(
                    UnattendIssueCodes.CommandWillRebootInvalid,
                    $"Redémarrage {ShortText.Quote(command.WillReboot, 20)} ignoré : Always, Never ou OnRequest attendu.",
                    itemPath);
            }

            valid.Add((i, command));
        }

        return valid.OrderBy(v => v.Command.Order).ThenBy(v => v.Position).Select(v => v.Command);
    }

    private static string? NormalizeWillReboot(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return WillRebootValues.FirstOrDefault(v => string.Equals(v, value.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static string Label(CommandListKind kind) => kind switch
    {
        CommandListKind.WindowsPE => "windowsPE (RunSynchronous)",
        CommandListKind.Specialize => "specialize (RunSynchronous)",
        _ => "FirstLogonCommands",
    };
}
