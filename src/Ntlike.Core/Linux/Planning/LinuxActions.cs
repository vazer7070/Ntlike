using System.Globalization;
using Ntlike.Core.Downloads;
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

    /// <summary>Image source, dont la taille donne la place nécessaire à la construction.</summary>
    public string? Source { get; init; }

    /// <summary>Place nécessaire sur le système qui construit, en octets ; null = environ trois fois la source.</summary>
    public long? Space { get; init; }

    /// <summary>Système présent, droits, programmes, place : tout est contrôlé avant la première étape.</summary>
    public override async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = Sessions(context).Host;
        var lines = new List<string>();
        await using var session = await host.OpenAsync(context.Warn, cancellationToken).ConfigureAwait(false);
        var script = new LinuxScript
        {
            Name = "tools",
            Place = LinuxPlace.Host,
            Body = "for name in \"$@\"; do command -v \"$name\" >/dev/null || printf 'missing=%s\\n' \"$name\"; done\n"
                + "printf 'free=%s\\n' \"$(df --output=avail -B1 -- \"$NTL_SESSION\" | tail -n 1 | tr -d ' ')\"",
            Arguments = Tools,
        };
        await session.RunAsync(script, lines.Add, cancellationToken).ConfigureAwait(false);
        var missing = Values("missing=").ToList();
        if (missing.Count > 0)
        {
            context.Fail($"{host.Name} : {(missing.Count == 1 ? "programme absent" : "programmes absents")} ({string.Join(", ", missing)}).");
        }

        // Couches dépliées, modifiées, compressées, puis nouvelle image : environ trois fois la source, sauf avis du plan.
        var free = Values("free=").Select(v => long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : (long?)null).FirstOrDefault();
        if (host.DiskFreeSpace is { } disk)
        {
            free = Math.Min(free ?? long.MaxValue, disk);
        }

        if (free is { } available && (Space ?? Tripled()) is { } needed && available < needed)
        {
            context.Warn($"{host.Name} : {DownloadText.Size(available)} libres, environ {DownloadText.Size(needed)} nécessaires.");
        }

        long? Tripled() => Source is not null && new FileInfo(OperatingSystem.IsWindows() ? Source : Source.Replace('\\', '/')) is { Exists: true } source ? source.Length * 3 : null;

        IEnumerable<string> Values(string name) => lines.Where(l => l.StartsWith(name, StringComparison.Ordinal)).Select(l => l[name.Length..].Trim());
    }

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Sessions(context).OpenAsync(context.Warn, cancellationToken);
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
        var isFull = false;
        var code = await session.RunAsync(
            Script,
            line =>
            {
                last = Show(context, line) ?? last;
                isFull |= line.Contains("No space left on device", StringComparison.Ordinal);
            },
            cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            throw new InvalidOperationException((isFull ? "Disque plein. " : string.Empty) + (last is null ? string.Empty : last + " ") + $"(code {code.ToString(CultureInfo.InvariantCulture)})");
        }
    }

    /// <summary>Progression, avertissement ou simple ligne ; rend la ligne si elle peut expliquer un échec.</summary>
    private static string? Show(IHostedActionContext context, string line)
    {
        const string progress = "##ntlike progress ", warning = "##ntlike warning ";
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
