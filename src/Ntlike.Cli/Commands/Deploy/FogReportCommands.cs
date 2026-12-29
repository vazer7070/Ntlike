using System.ComponentModel;
using System.Globalization;
using System.Text;
using Ntlike.Cli.Commands.Report;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Options communes : les rapports viennent de FOG, ou d'un dossier partagé.</summary>
internal abstract class FogReportSettings : FogTaskSettings
{
    [CommandOption("--folder <DOSSIER>")]
    [Description("Dossier partagé où les ordinateurs déposent leur rapport, au lieu de FOG.")]
    public string? Folder { get; set; }

    [CommandOption("--only-preset")]
    [Description("Seulement les ordinateurs de ce preset.")]
    public bool OnlyPreset { get; set; }

    public override ValidationResult Validate()
    {
        if (OnlyPreset && string.IsNullOrWhiteSpace(PresetPath))
        {
            return ValidationResult.Error("--only-preset demande un preset (--preset).");
        }

        return string.IsNullOrWhiteSpace(Folder) ? base.Validate()
            : Server is null ? ValidationResult.Success()
            : ValidationResult.Error("--folder et --server ne vont pas ensemble.");
    }
}

/// <summary>Un ordinateur de la liste en JSON : le rapport complet est dans <c>report</c>.</summary>
internal sealed record ComputerJson
{
    public required string Name { get; init; }

    public required ComputerVerdict Verdict { get; init; }

    public required IReadOnlyList<string> Reasons { get; init; }

    public required string Model { get; init; }

    public required string Serial { get; init; }

    public required string Image { get; init; }

    public required string Domain { get; init; }

    /// <summary>« actif, 2011 et 2023 ».</summary>
    public required string SecureBoot { get; init; }

    public DateTimeOffset? Deployed { get; init; }

    public DateTimeOffset? AgentSeen { get; init; }

    public int? HostId { get; init; }

    public string? File { get; init; }

    public ComputerReport? Report { get; init; }

    public static ComputerJson Of(ComputerReportEntry entry) => new()
    {
        Name = entry.Name,
        Verdict = entry.Verdict,
        Reasons = entry.Reasons,
        Model = entry.Model,
        Serial = entry.Serial,
        Image = entry.Image,
        Domain = entry.Domain,
        SecureBoot = entry.SecureBoot,
        Deployed = entry.Deployed,
        AgentSeen = entry.AgentSeen,
        HostId = entry.HostId,
        File = entry.File,
        Report = entry.Report,
    };
}

/// <summary>Base des commandes qui lisent les rapports.</summary>
internal abstract class FogReportCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogCommand<TSettings>(console, errors, connector)
    where TSettings : FogReportSettings
{
    protected override async Task<int?> WithoutServerAsync(TSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Folder))
        {
            return null;
        }

        var preset = string.IsNullOrWhiteSpace(settings.PresetPath) ? null : PresetFiles.Load(settings.PresetPath).Preset;
        FolderReports reports;
        try
        {
            reports = FolderReports.Read(settings.Folder.Trim(), preset, settings.OnlyPreset, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Dossier des rapports illisible : {ex.Message}", null, ex);
        }

        if (reports.Unreadable.Count > 0)
        {
            Errors.WriteWarning($"Fichiers illisibles : {string.Join(", ", reports.Unreadable.Take(10))}{(reports.Unreadable.Count > 10 ? "…" : string.Empty)}");
        }

        return await UseAsync(null, reports.Entries, settings, cancellationToken).ConfigureAwait(false);
    }

    protected sealed override async Task<int> RunAsync(FogConnection connection, TSettings settings, CancellationToken cancellationToken)
    {
        var entries = await FogReportSource.ReadAsync(connection.Client, string.IsNullOrWhiteSpace(settings.PresetPath) ? null : connection.Preset, settings.OnlyPreset, cancellationToken).ConfigureAwait(false);
        return await UseAsync(connection, entries, settings, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="connection">Serveur ; null pour un dossier.</param>
    /// <param name="entries">Ordinateurs lus.</param>
    /// <param name="settings">Options.</param>
    /// <param name="cancellationToken">Annulation.</param>
    protected abstract Task<int> UseAsync(FogConnection? connection, IReadOnlyList<ComputerReportEntry> entries, TSettings settings, CancellationToken cancellationToken);

    protected static int Result(IEnumerable<ComputerReportEntry> entries) => entries.Any(e => e.NeedsAttention) ? ExitCodes.ChecksFailed : ExitCodes.Success;

    /// <summary>Ordinateurs désignés par leur nom ou leur numéro de série.</summary>
    protected static IReadOnlyList<ComputerReportEntry> Find(IReadOnlyList<ComputerReportEntry> entries, IEnumerable<string> names)
    {
        var found = new List<ComputerReportEntry>();
        foreach (var name in names)
        {
            var matches = entries.Where(e => Same(e.Name, name) || Same(e.Serial, name)).ToList();
            if (matches.Count == 0)
            {
                throw new CliException(ExitCodes.InvalidArguments, $"Aucun rapport ni déploiement connu pour {name}.", "ntlike fog report list");
            }

            found.AddRange(matches);
        }

        return found;

        static bool Same(string a, string b) => a.Length > 0 && string.Equals(a, b.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Liste les ordinateurs déployés et leur verdict.</summary>
internal sealed class FogReportListCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogReportCommand<FogReportListCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogReportSettings
    {
        [CommandOption("--problems")]
        [Description("Seulement les ordinateurs à vérifier, en échec ou sans rapport.")]
        public bool Problems { get; set; }
    }

    protected override Task<int> UseAsync(FogConnection? connection, IReadOnlyList<ComputerReportEntry> entries, Settings settings, CancellationToken cancellationToken)
    {
        var shown = settings.Problems ? [.. entries.Where(e => e.NeedsAttention)] : entries;
        if (settings.Json)
        {
            Console.WriteJson(shown.Select(ComputerJson.Of).ToList());
            return Task.FromResult(Result(entries));
        }

        if (shown.Count == 0)
        {
            Console.WriteRawLine(entries.Count == 0 ? "Aucun rapport." : "Tous les ordinateurs sont conformes.");
            return Task.FromResult(Result(entries));
        }

        var table = ConsoleOutput.CreateTable("Verdict", "Nom", "Modèle", "Image", "Domaine", "Pilotes", "Logiciels", "Rapport");
        foreach (var e in shown)
        {
            table.AddTextRow(ComputerReportText.Verdict(e.Verdict), e.Name, e.Model, e.Image, e.Domain, ComputerReportText.Drivers(e), ComputerReportText.SoftwareCount(e), ComputerReportText.Date(e));
        }

        Console.WriteFull(table);
        if (SecureBootFleet.Of(entries).Text is { Length: > 0 } fleet)
        {
            Console.WriteRawLine("Secure Boot : " + fleet);
        }

        foreach (var e in shown.Where(e => e.NeedsAttention))
        {
            Console.WriteRawLine($"{e.Name} : {string.Join(" ; ", e.Reasons)}");
        }

        return Task.FromResult(Result(entries));
    }
}

/// <summary>Affiche le rapport d'un ordinateur.</summary>
internal sealed class FogReportShowCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector, ReportSource builds) : FogReportCommand<FogReportShowCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogReportSettings
    {
        [CommandArgument(0, "<ordinateur>")]
        [Description("Nom ou numéro de série.")]
        public string Computer { get; set; } = string.Empty;
    }

    protected override Task<int> UseAsync(FogConnection? connection, IReadOnlyList<ComputerReportEntry> entries, Settings settings, CancellationToken cancellationToken)
    {
        var found = Find(entries, [settings.Computer]);
        if (settings.Json)
        {
            Console.WriteJson(found.Select(ComputerJson.Of).ToList());
            return Task.FromResult(Result(found));
        }

        foreach (var entry in found)
        {
            Write(entry);
        }

        return Task.FromResult(Result(found));
    }

    private void Write(ComputerReportEntry entry)
    {
        var color = entry.Verdict switch { ComputerVerdict.Right => "green", ComputerVerdict.Failed => "red", _ => "yellow" };
        Console.WriteMarkupLine($"[bold]{entry.Name}[/] : [{color}]{ComputerReportText.Verdict(entry.Verdict)}[/]");
        foreach (var reason in entry.Reasons)
        {
            Console.WriteRawLine("  " + reason);
        }

        foreach (var section in ComputerReportText.Details(entry))
        {
            var table = ConsoleOutput.CreatePropertyTable();
            foreach (var line in section.Lines)
            {
                table.AddTextRow(line.Label, line.Value);
            }

            Console.WriteLine();
            Console.WriteRawLine(section.Title);
            Console.WriteFull(table);
        }

        if (entry.Report is { } report && builds.PageOf(report.Image.Id) is { } image)
        {
            Console.WriteRawLine($"Rapport de l'image : {image}");
        }

        foreach (var line in entry.Report?.Journal ?? [])
        {
            Console.WriteRawLine(line);
        }
    }
}

/// <summary>Écrit la liste, ou le rapport d'un ordinateur, dans un fichier CSV, HTML ou JSON.</summary>
internal sealed class FogReportExportCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogReportCommand<FogReportExportCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogReportSettings
    {
        [CommandArgument(0, "<fichier>")]
        [Description("Fichier à écrire : .csv, .html ou .json.")]
        public string File { get; set; } = string.Empty;

        [CommandOption("--computer <NOM>")]
        [Description("Seulement cet ordinateur, en détail (.html ou .json).")]
        public string? Computer { get; set; }

        [CommandOption("--problems")]
        [Description("Seulement les ordinateurs à vérifier, en échec ou sans rapport.")]
        public bool Problems { get; set; }

        public string Extension => Path.GetExtension(File).ToLowerInvariant();

        public override ValidationResult Validate() => Extension is not (".csv" or ".html" or ".htm" or ".json")
            ? ValidationResult.Error("Le fichier se termine par .csv, .html ou .json.")
            : base.Validate();
    }

    protected override Task<int> UseAsync(FogConnection? connection, IReadOnlyList<ComputerReportEntry> entries, Settings settings, CancellationToken cancellationToken)
    {
        var chosen = settings.Computer is { } computer ? Find(entries, [computer]) : settings.Problems ? [.. entries.Where(e => e.NeedsAttention)] : entries;
        var text = settings.Extension switch
        {
            ".csv" => ComputerReportExport.Csv(chosen),
            ".json" => Core.Serialization.NtlikeJson.Serialize(chosen.Select(ComputerJson.Of).ToList()),
            _ when settings.Computer is not null && chosen.Count == 1 => ComputerReportExport.Html(chosen[0]),
            _ => ComputerReportExport.Html(chosen),
        };
        var written = OutputFiles.WriteText(HostPaths.ToAbsolute(settings.File), text, settings.Extension == ".csv" ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) : null);
        if (settings.Json)
        {
            Console.WriteJson(new { file = written, computers = chosen.Count });
        }
        else
        {
            Console.WriteMarkupLine($"[green]Écrit[/] : {written} ({chosen.Count.ToString(CultureInfo.InvariantCulture)} ordinateur{(chosen.Count > 1 ? "s" : string.Empty)})");
        }

        return Task.FromResult(ExitCodes.Success);
    }
}

/// <summary>Demande un nouveau rapport à des ordinateurs, par leur client FOG.</summary>
internal sealed class FogReportRequestCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogReportCommand<FogReportRequestCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogReportSettings
    {
        [CommandArgument(0, "[ordinateurs]")]
        [Description("Noms ou numéros de série. Par défaut : tous ceux qui sont à vérifier, en échec ou sans rapport.")]
        public string[] Computers { get; set; } = [];

        [CommandOption("--waiting")]
        [Description("Seulement les ordinateurs dont le dernier rapport attend encore une étape.")]
        public bool Waiting { get; set; }

        public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Folder) ? base.Validate() : ValidationResult.Error("La demande passe par FOG : --folder ne convient pas.");
    }

    protected override async Task<int> UseAsync(FogConnection? connection, IReadOnlyList<ComputerReportEntry> entries, Settings settings, CancellationToken cancellationToken)
    {
        IEnumerable<ComputerReportEntry> chosen = settings.Computers.Length > 0 ? Find(entries, settings.Computers) : entries.Where(e => e.NeedsAttention);
        if (settings.Waiting)
        {
            chosen = chosen.Where(e => e.IsWaiting);
        }

        var requests = await FogReportSource.RequestAsync(connection!.Client, chosen, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(requests);
        }
        else if (requests.Count == 0)
        {
            Console.WriteRawLine("Aucun ordinateur à interroger.");
        }

        foreach (var request in settings.Json ? [] : requests)
        {
            if (request.Error is { } error)
            {
                Errors.WriteError($"{request.Host} : {error}");
            }
            else
            {
                Console.WriteRawLine($"{request.Host} : demandé");
            }
        }

        return requests.Any(r => r.Error is not null) ? ExitCodes.RemoteServiceFailed : ExitCodes.Success;
    }
}
