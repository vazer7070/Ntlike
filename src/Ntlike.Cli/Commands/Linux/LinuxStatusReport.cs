using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Linux.Hosts;
using Spectre.Console;

namespace Ntlike.Cli.Commands.Linux;

/// <summary>État du système Linux en JSON.</summary>
internal sealed record LinuxStatusJson
{
    public required LinuxHostKind Kind { get; init; }

    public required string Name { get; init; }

    public required bool Ready { get; init; }

    public required LinuxHostState State { get; init; }

    public required LinuxHostAction Action { get; init; }

    public required string Message { get; init; }

    public string? Detail { get; init; }

    public string? System { get; init; }

    public string? Kernel { get; init; }

    public string? Architecture { get; init; }

    public string? WslVersion { get; init; }

    public long? FreeSpace { get; init; }

    public long? CacheSize { get; init; }

    public long? LeftoverSize { get; init; }

    public required IReadOnlyList<string> MissingPrograms { get; init; }

    public required bool CanInstallTools { get; init; }

    public string? HostKey { get; init; }

    public static LinuxStatusJson Of(LinuxHostStatus status) => new()
    {
        Kind = status.Kind,
        Name = status.Name,
        Ready = status.IsReady,
        State = status.State,
        Action = status.Action,
        Message = status.Message,
        Detail = status.Detail,
        System = status.System,
        Kernel = status.Kernel,
        Architecture = status.Architecture,
        WslVersion = status.WslVersion,
        FreeSpace = status.FreeSpace,
        CacheSize = status.CacheSize,
        LeftoverSize = status.LeftoverSize,
        MissingPrograms = status.MissingPrograms,
        CanInstallTools = status.CanInstallTools,
        HostKey = status.HostKey,
    };
}

/// <summary>Réglages gardés du système Linux en JSON ; aucun secret.</summary>
internal sealed record LinuxSettingsJson
{
    public required LinuxHostKind Host { get; init; }

    /// <summary><c>compte@machine:port</c>.</summary>
    public string? Ssh { get; init; }

    public string? KeyFile { get; init; }

    public string? HostKey { get; init; }

    public required string WorkDirectory { get; init; }

    public required int CacheLimit { get; init; }

    public required string WslDirectory { get; init; }

    public string? Mirror { get; init; }

    public static LinuxSettingsJson Of(LinuxHostSettings settings) => new()
    {
        Host = settings.Host,
        Ssh = settings.Ssh.IsConfigured ? settings.Ssh.Address : null,
        KeyFile = settings.Ssh.KeyFile,
        HostKey = settings.Ssh.HostKeyFingerprint,
        WorkDirectory = LinuxHostSettings.WorkFolder(settings.WorkDirectory),
        CacheLimit = settings.CacheLimit,
        WslDirectory = settings.WslDirectoryOrDefault,
        Mirror = settings.Mirror,
    };
}

/// <summary>Résultat de <c>linux clean</c> en JSON.</summary>
/// <param name="Freed">Place libérée, en octets.</param>
internal sealed record LinuxCleanJson(long Freed);

/// <summary>Présentation de l'état du système Linux.</summary>
internal static class LinuxStatusReport
{
    public static Table Table(LinuxHostStatus status)
    {
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Système", status.Name);
        table.AddTextRow("État", status.Message);
        Add("Détail", status.Detail);
        Add("Linux", status.System is null ? null : string.Join(", ", new[] { status.System, status.Architecture, status.Kernel }.Where(t => !string.IsNullOrEmpty(t))));
        Add("WSL", status.WslVersion);
        Add("Place libre", Size(status.FreeSpace));
        Add("Cache", Size(status.CacheSize));
        Add("Restes de constructions", status.LeftoverSize > 0 ? Size(status.LeftoverSize) : null);
        Add("Programmes absents", status.MissingPrograms.Count == 0 ? null : string.Join(", ", status.MissingPrograms));
        return table;

        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                table.AddTextRow(name, value);
            }
        }

        static string? Size(long? bytes) => bytes is { } value ? DownloadText.Size(value) : null;
    }

    /// <summary>Commande qui remet le système en état, ou null.</summary>
    public static string? Advice(LinuxHostStatus status) => status switch
    {
        { State: LinuxHostState.SshNotConfigured } => "ntlike linux set --linux-host [compte@]machine",
        { Action: LinuxHostAction.Install } => "ntlike linux install",
        { Action: LinuxHostAction.Repair } => "ntlike linux repair",
        { Action: LinuxHostAction.TrustKey, HostKey: { } key } => $"Après contrôle : --linux-host-key {key}",
        _ => null,
    };
}

/// <summary>Avancement d'une installation : barres dans un terminal, une ligne par étape et par tranche de 10 % ailleurs.</summary>
internal static class LinuxProgressView
{
    private const int LineStep = 10;

    public static async Task<T> RunAsync<T>(IAnsiConsole console, Func<IProgress<LinuxHostProgress>, Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(operation);
        if (!console.Profile.Out.IsTerminal || !console.Profile.Capabilities.Ansi)
        {
            return await operation(new Lines(console)).ConfigureAwait(false);
        }

        return await console.Progress()
            .AutoClear(false)
            .Columns(new DismProgress.PlainDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new ElapsedTimeColumn())
            .StartAsync(async context =>
            {
                var bars = new Bars(context);
                var result = await operation(bars).ConfigureAwait(false);
                bars.Finish();
                return result;
            }).ConfigureAwait(false);
    }

    private sealed class Lines(IAnsiConsole console) : IProgress<LinuxHostProgress>
    {
        private readonly Lock _lock = new();
        private string? _text;
        private int _next;

        public void Report(LinuxHostProgress value)
        {
            lock (_lock)
            {
                if (_text != value.Text)
                {
                    _text = value.Text;
                    _next = 0;
                    if (value.Percent is null)
                    {
                        console.WriteRawLine(value.Text);
                        _next = LineStep;
                    }
                }

                if (value.Percent is { } percent && percent >= _next)
                {
                    _next = ((int)percent / LineStep * LineStep) + LineStep;
                    console.WriteRawLine(string.Create(CultureInfo.InvariantCulture, $"{value.Text} {(int)percent,3} %"));
                }
            }
        }
    }

    private sealed class Bars(ProgressContext context) : IProgress<LinuxHostProgress>
    {
        private readonly Lock _lock = new();
        private string? _text;
        private ProgressTask? _task;

        public void Report(LinuxHostProgress value)
        {
            lock (_lock)
            {
                if (_text != value.Text || _task is null)
                {
                    Complete();
                    _text = value.Text;
                    _task = context.AddTask(value.Text);
                }

                _task.IsIndeterminate = value.Percent is null;
                _task.Value = value.Percent ?? 0;
            }
        }

        public void Finish()
        {
            lock (_lock)
            {
                Complete();
            }
        }

        private void Complete()
        {
            if (_task is { } task)
            {
                task.IsIndeterminate = false;
                task.Value = task.MaxValue;
            }
        }
    }
}
