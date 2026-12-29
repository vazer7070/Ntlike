using System.ComponentModel;
using Ntlike.Cli.Commands.Host;
using Ntlike.Core.SecureBoot;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.SecureBoot;

/// <summary>Dit qui a signé chaque fichier de démarrage d'une source, et sur quels PC elle démarre.</summary>
internal sealed class SecureBootCheckCommand(IAnsiConsole console) : AsyncCommand<SecureBootCheckCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<source>")]
        [Description("Fichier EFI, ISO, WIM, dossier, clé USB, ou adresse http:// ou tftp:// d'un serveur PXE.")]
        public string[] Sources { get; set; } = [];

        [CommandOption("--cert <FICHIER>")]
        [Description("Certificat du site, que ses PC acceptent (.cer, .pem, .esl) ; répétable.")]
        public string[] Certificates { get; set; } = [];

        [CommandOption("--dbx <FICHIER>")]
        [Description("Base des révocations à appliquer en plus (DBXUpdate.bin, .esl).")]
        public string? Revocations { get; set; }

        [CommandOption("--require <PC>")]
        [Description("Code de sortie 10 si ces PC refusent la source, ou si elle n'a aucun chargeur : 2011, 2023 (les deux) ou revoked.")]
        public string[] Require { get; set; } = [];

        [CommandOption("-p|--preset <FICHIER>")]
        [Description("Prévoit aussi les chargeurs que ce preset produira à partir de la source.")]
        public string? Preset { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            Require.FirstOrDefault(r => Family(r) < 0) is { } unknown
                ? ValidationResult.Error($"PC inconnu : {unknown} (choix : 2011, 2023, revoked).")
                : ValidationResult.Success();

        /// <summary>Place dans <see cref="FirmwareTrust.Families"/>, ou -1.</summary>
        internal static int Family(string name) => Array.FindIndex(["2011", "2023", "revoked"], n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var auditor = BootAuditor.Create(settings.Certificates.Select(HostPaths.ToAbsolute), settings.Revocations is { } file ? HostPaths.ToAbsolute(file) : null);
        var audits = new List<BootAudit>();
        foreach (var source in settings.Sources)
        {
            var isAddress = source.Contains("://", StringComparison.Ordinal);
            audits.Add(await auditor.ReadAsync(isAddress ? source : HostPaths.ToAbsolute(source), cancellationToken).ConfigureAwait(false));
        }

        // Une source où rien ne démarre ne remplit aucune exigence.
        var isEmpty = audits.Exists(a => !a.Rows.Any(r => r.IsEntry));
        if (settings.Preset is { } path)
        {
            var preset = InstalledPresetSettings.LoadWindows(path);
            audits.AddRange(audits.ConvertAll(a => BootForecast.Of(preset, a) with { Source = "Prévision : " + a.Source }));
        }

        if (settings.Json)
        {
            console.WriteJson(audits.Select(BootAuditJson.From));
        }
        else
        {
            foreach (var audit in audits)
            {
                Write(audit, audits.Count > 1);
            }
        }

        return settings.Require.Any(r => isEmpty || audits.Exists(a => a.Blocked(auditor.Families[Settings.Family(r)]).Count > 0)) ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }

    private void Write(BootAudit audit, bool named)
    {
        if (named)
        {
            console.WriteMarkupLine($"[bold]{audit.Source}[/]");
        }

        if (audit.Rows.Count == 0)
        {
            console.WriteWarning("Aucun fichier de démarrage UEFI.");
        }
        else
        {
            var table = ConsoleOutput.CreateTable(["Emplacement", "Fichiers", "Signé par", "Niveau", .. audit.Families.Select(f => f.Name)]);
            foreach (var row in audit.Rows)
            {
                table.AddRow(
                [
                    new Text(row.Place.Length == 0 ? "—" : row.Place),
                    new Text(row.Names),
                    new Text(row.File.SignedBy),
                    new Text(row.File.Level),
                    .. row.Results.Select(r => r.Starts ? new Markup("[green]démarre[/]") : (Spectre.Console.Rendering.IRenderable)new Text(r.Reason, Color.Red)),
                ]);
            }

            console.WriteFull(table);
        }

        foreach (var problem in audit.Problems)
        {
            console.WriteWarning(problem);
        }
    }
}

/// <summary>Forme JSON d'un contrôle.</summary>
internal sealed record BootAuditJson(string Source, IReadOnlyList<BootAuditJson.Line> Files, IReadOnlyList<string> Problems)
{
    public static BootAuditJson From(BootAudit audit) => new(
        audit.Source,
        [.. audit.Rows.SelectMany(r => r.Files.Select(f => new Line(
            r.Place, f.Path, f.Architecture.ToString().ToLowerInvariant(), f.Version?.ToString(), [.. f.Signatures.Select(s => new Signature(s.AuthorityName, s.Signer, s.Problem))],
            f.SecurityVersion?.ToString(), f.Sbat.ToDictionary(e => e.Component, e => e.Generation), f.Hash, r.IsEntry, r.Shim,
            new Dictionary<string, Start> { ["2011"] = From(r.Results[0]), ["2023"] = From(r.Results[1]), ["revoked"] = From(r.Results[2]) })))],
        audit.Problems);

    private static Start From(StartResult result) => new(result.Starts, result.Reason);

    internal sealed record Line(
        string Place, string File, string Architecture, string? Version, IReadOnlyList<Signature> Signatures, string? Svn, IReadOnlyDictionary<string, int> Sbat, string Hash, bool IsEntry, string? Shim,
        IReadOnlyDictionary<string, Start> Pc);

    internal sealed record Signature(string Authority, string? Signer, string? Problem);

    internal sealed record Start(bool Starts, string Reason);
}
