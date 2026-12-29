using System.ComponentModel;
using Ntlike.Cli.Commands.Online;
using Ntlike.Cli.Planning;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Drivers;

/// <summary>Pack du disque en JSON.</summary>
internal sealed record ShelvedPackJson(string Folder, long Size, DateTimeOffset LastUsed, bool IsSuperseded, IReadOnlyList<DriverPackJson> Packs)
{
    public static ShelvedPackJson Of(ShelvedDriverPack pack) => new(pack.Folder, pack.SizeBytes, pack.LastUsed, pack.IsSuperseded, [.. pack.Packs.Select(DriverPackJson.Of)]);
}

/// <summary>Dossier des packs.</summary>
internal class DriverShelfSettings : CommandSettings
{
    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail. Par défaut : C:\\NTLike.")]
    public string? Workspace { get; set; }

    [CommandOption("--packs-dir <DOSSIER>")]
    [Description("Autre dossier de packs (celui de « drivers packs get --output »).")]
    public string? PacksDirectory { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }

    public override ValidationResult Validate() => Workspace is not null && PacksDirectory is not null ? ValidationResult.Error("--workspace et --packs-dir s'excluent.") : ValidationResult.Success();

    internal string Root(IHostEnvironment host) => PacksDirectory is not null ? HostPaths.ToAbsolute(PacksDirectory)
        : DriverPackStore.DefaultRoot(host.ToLocalPath(HostPaths.Workspace(Workspace, null, host.IsWindows)) ?? HostPaths.Workspace(Workspace, null, host.IsWindows));
}

/// <summary>Affichage commun des packs du disque.</summary>
internal static class DriverShelf
{
    public static void Write(IAnsiConsole console, IReadOnlyList<ShelvedDriverPack> packs)
    {
        var table = ConsoleOutput.CreateTable("Fabricant", "Modèle", "Système", "Version", "Taille", "Dernier emploi", "Révision");
        foreach (var shelved in packs)
        {
            table.AddTextRow(
                shelved.Pack.Manufacturer, string.Join(", ", shelved.Packs.Select(p => p.Model.Length == 0 ? "tous" : p.Model)), shelved.Pack.Os?.Text, shelved.Pack.Version ?? UpdateSource.Date(shelved.Pack.Date),
                FrenchFormat.Size(shelved.SizeBytes), UpdateSource.Date(DateOnly.FromDateTime(shelved.LastUsed.ToLocalTime().DateTime)), shelved.IsSuperseded ? "remplacée" : null);
        }

        console.WriteFull(table);
        console.WriteMarkupLine($"{packs.Count} pack{(packs.Count > 1 ? "s" : string.Empty)}, {FrenchFormat.Size(packs.Sum(p => p.SizeBytes))}");
    }

    /// <summary>Supprime après confirmation et rend la place gagnée.</summary>
    public static async Task<int> DeleteAsync(IAnsiConsole console, ErrorConsole errors, string root, IReadOnlyList<ShelvedDriverPack> packs, bool yes, bool json, CancellationToken cancellationToken)
    {
        if (packs.Count > 0 && !yes)
        {
            var prompts = errors.ForPrompts(console);
            Confirmation.EnsurePossible(prompts, yes, "Ajoutez --yes.");
            Write(errors.Console, packs);
            if (!await Confirmation.AskAsync(prompts, packs.Count == 1 ? "Supprimer ce pack ?" : $"Supprimer ces {packs.Count} packs ?", cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }
        }

        var deleted = new List<ShelvedDriverPack>();
        foreach (var pack in packs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await Task.Run(() => DriverPackShelf.Delete(root, pack), cancellationToken).ConfigureAwait(false);
                deleted.Add(pack);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Console.WriteWarning($"{pack.Folder} : {ex.Message}");
            }
        }

        if (json)
        {
            console.WriteJson(deleted.Select(ShelvedPackJson.Of));
        }
        else
        {
            console.WriteMarkupLine($"{deleted.Count} pack{(deleted.Count > 1 ? "s" : string.Empty)} supprimé{(deleted.Count > 1 ? "s" : string.Empty)}, {FrenchFormat.Size(deleted.Sum(p => p.SizeBytes))} libérés");
        }

        return deleted.Count == packs.Count ? ExitCodes.Success : ExitCodes.CompletedWithErrors;
    }
}

/// <summary>Liste les packs gardés sur le disque.</summary>
internal sealed class DriverPackListCommand(IAnsiConsole console, IHostEnvironment host) : Command<DriverShelfSettings>
{
    public override int Execute(CommandContext context, DriverShelfSettings settings, CancellationToken cancellationToken)
    {
        var packs = DriverPackShelf.Read(settings.Root(host), cancellationToken);
        if (settings.Json)
        {
            console.WriteJson(packs.Select(ShelvedPackJson.Of));
        }
        else
        {
            DriverShelf.Write(console, packs);
        }

        return ExitCodes.Success;
    }
}

/// <summary>Supprime le pack d'un modèle.</summary>
internal sealed class DriverPackDeleteCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host) : AsyncCommand<DriverPackDeleteCommand.Settings>
{
    internal sealed class Settings : DriverShelfSettings
    {
        [CommandArgument(0, "<modele>")]
        [Description("Modèle, identifiant, ou dossier du pack.")]
        public string Model { get; set; } = string.Empty;

        [CommandOption("--os <SYSTEME>")]
        [Description("Système (« 11 24H2 »).")]
        public string? Os { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        public override ValidationResult Validate() => Os is not null && DriverPackOs.Parse(Os) is null ? ValidationResult.Error($"Système inconnu : « {Os} ».") : base.Validate();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = settings.Root(host);
        var os = DriverPackOs.Parse(settings.Os);
        var packs = DriverPackShelf.Read(root, cancellationToken)
            .Where(p => os is null || p.Packs.Any(k => Equals(k.Os, os)))
            .Where(p => WinPath.EqualsPath(p.Folder, HostPaths.ToAbsoluteOrToken(settings.Model)) || DriverPackFinder.OfModel(p.Packs, new DriverPackQuery { Model = settings.Model }).Count > 0)
            .ToList();
        return packs.Count == 0
            ? throw new CliException(ExitCodes.InvalidArguments, $"Aucun pack de « {settings.Model} » sur le disque.", "« ntlike drivers packs list » les montre.")
            : await DriverShelf.DeleteAsync(console, errors, root, packs, settings.Yes, settings.Json, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Supprime les anciennes révisions et les packs inutilisés.</summary>
internal sealed class DriverPackPruneCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host) : AsyncCommand<DriverPackPruneCommand.Settings>
{
    internal sealed class Settings : DriverShelfSettings
    {
        [CommandOption("--old-revisions")]
        [Description("Packs dont une révision plus récente est sur le disque.")]
        public bool OldRevisions { get; set; }

        [CommandOption("--unused-for <JOURS>")]
        [Description("Packs sans emploi depuis ce nombre de jours.")]
        public int? UnusedFor { get; set; }

        [CommandOption("--not-in <PRESET>")]
        [Description("Packs qu'aucun de ces presets ne demande ; répétable, dossier accepté.")]
        public string[] NotIn { get; set; } = [];

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        public override ValidationResult Validate() =>
            !OldRevisions && UnusedFor is null && NotIn.Length == 0 ? ValidationResult.Error("Indiquez --old-revisions, --unused-for ou --not-in.")
            : UnusedFor is < 0 ? ValidationResult.Error("--unused-for attend un nombre de jours.")
            : base.Validate();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = settings.Root(host);
        var packs = DriverPackShelf.Read(root, cancellationToken);
        var presets = settings.NotIn.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*.ntlike.json", SearchOption.AllDirectories) : [p]).Select(p => PresetFiles.Load(p).Preset).ToList();
        if (settings.NotIn.Length > 0 && presets.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Aucun preset dans ce dossier.");
        }

        // Plusieurs critères se complètent : un pack part s'il répond à l'un d'eux.
        var unused = presets.Count > 0 ? DriverPackShelf.Unused(packs, presets) : [];
        var chosen = packs.Where(p => (settings.OldRevisions && p.IsSuperseded)
            || (settings.UnusedFor is { } days && p.LastUsed < host.Now.AddDays(-days))
            || unused.Contains(p)).ToList();
        return await DriverShelf.DeleteAsync(console, errors, root, chosen, settings.Yes, settings.Json, cancellationToken).ConfigureAwait(false);
    }
}
