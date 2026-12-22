using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Ouvre la session du plan ; à placer dans l'étape qui ouvre la portée.</summary>
public sealed record OpenLinuxSessionAction : HostedAction
{
    /// <summary>Programmes que les étapes emploient sur le système qui construit.</summary>
    public IReadOnlyList<string> Tools { get; init; } = [];

    public override string Summary => "Ouvrir le système Linux";

    public override IReadOnlyList<string> Details => Tools.Count == 0 ? ["Session Linux"] : ["Programmes : " + string.Join(", ", Tools)];

    public override string? Command => null;

    /// <summary>Système présent, droits, programmes : tout est contrôlé avant la première étape.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        await using var session = await Sessions(context).Host.OpenAsync(cancellationToken).ConfigureAwait(false);
        var script = new LinuxScript
        {
            Name = "tools",
            Place = LinuxPlace.Host,
            Body = "for name in \"$@\"; do command -v \"$name\" >/dev/null || printf '%s\\n' \"$name\"; done",
            Arguments = Tools,
        };
        await session.RunAsync(script, missing.Add, cancellationToken).ConfigureAwait(false);
        if (missing.Count > 0)
        {
            context.Fail($"{Sessions(context).Host.Name} : {(missing.Count == 1 ? "programme absent" : "programmes absents")} ({string.Join(", ", missing)}).");
        }
    }

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Sessions(context).OpenAsync(cancellationToken);
    }

    internal static LinuxSessions Sessions(IHostedActionContext context) =>
        context.GetService<LinuxSessions>() ?? throw new LinuxHostException("Aucun système Linux n'est configuré.");
}

/// <summary>Ferme la session : processus, montages et dossier de travail disparaissent. Sert aussi de retour arrière.</summary>
public sealed record CloseLinuxSessionAction : HostedAction
{
    public override string Summary => "Fermer le système Linux";

    public override IReadOnlyList<string> Details { get; } = ["Montages retirés, dossier de travail effacé"];

    public override string? Command => null;

    public override bool HasChecks => false;

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return OpenLinuxSessionAction.Sessions(context).CloseAsync();
    }
}

/// <summary>Étape bash exécutée dans la session ouverte.</summary>
public sealed record LinuxScriptAction(LinuxScript Script) : HostedAction
{
    /// <summary>Détails de l'aperçu.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];

    public override string Summary => Script.Name;

    public override IReadOnlyList<string> Details => Lines.Count > 0 ? Lines : [Script.Name + ".sh"];

    public override string? Command => null;

    public override bool HasChecks => false;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = OpenLinuxSessionAction.Sessions(context).Current ?? throw new LinuxHostException("Aucune session Linux n'est ouverte.");
        string? last = null;
        var code = await session.RunAsync(Script, line => last = Show(context, line) ?? last, cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            throw new InvalidOperationException((last is null ? string.Empty : last + " ") + $"(code {code.ToString(CultureInfo.InvariantCulture)})");
        }
    }

    /// <summary>Progression, avertissement ou simple ligne ; rend la ligne si elle peut expliquer un échec.</summary>
    private static string? Show(IHostedActionContext context, string line)
    {
        const string progress = "##ntlike progression ", warning = "##ntlike avertissement ";
        if (line.StartsWith(progress, StringComparison.Ordinal))
        {
            if (double.TryParse(line[progress.Length..], CultureInfo.InvariantCulture, out var percent))
            {
                context.ReportProgress(percent);
            }

            return null;
        }

        if (line.StartsWith(warning, StringComparison.Ordinal))
        {
            context.Warn(line[warning.Length..]);
            return null;
        }

        context.Report(line);
        return string.IsNullOrWhiteSpace(line) ? null : line;
    }
}
