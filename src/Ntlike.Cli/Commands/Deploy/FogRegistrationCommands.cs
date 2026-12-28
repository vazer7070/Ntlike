using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Écart d'un hôte, en JSON.</summary>
internal sealed record FogHostDifferenceJson(string Label, string? Before, string After);

/// <summary>Hôte de <c>fog hosts sync --json</c>.</summary>
internal sealed record FogHostSyncJson(int Id, string Name, FogHostSyncState State, IReadOnlyList<FogHostDifferenceJson>? Changes, IReadOnlyList<string>? Notes);

/// <summary>Corrige les hôtes des groupes d'un preset qui en diffèrent.</summary>
internal sealed class FogHostSyncCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogHostSyncCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogServerSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--rename")]
        [Description("Renomme aussi les hôtes d'après leur adresse principale et le modèle de nom.")]
        public bool Rename { get; set; }

        [CommandOption("--password")]
        [Description("Envoie le mot de passe de jonction à tous les hôtes, même conformes.")]
        public bool Password { get; set; }

        [CommandOption("--what-if")]
        [Description("Montre les écarts, sans rien écrire.")]
        public bool WhatIf { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        internal override string? PresetFile => PresetPath;
    }

    protected override void BeforeConnection(Settings settings)
    {
        if (!settings.WhatIf)
        {
            Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes, ou --what-if pour comparer seulement.");
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        if (FogHostSync.Groups(connection.Preset).Count == 0)
        {
            throw new CliException(ExitCodes.ValidationFailed, "Ce preset ne nomme aucun groupe FOG.", "Ajoutez un groupe à la publication ou à l'inscription.");
        }

        if (settings.Rename && FogHostSync.NameRule(connection.Preset) is null)
        {
            throw new CliException(ExitCodes.ValidationFailed, "Ce preset n'a pas de modèle de nom à appliquer.", null);
        }

        var sync = new FogHostSync(connection.Client, connection.Preset, new FogPublishInputs(), new FogHostSyncOptions { Rename = settings.Rename, SendPassword = settings.Password });
        IReadOnlyList<FogHostSyncRow> rows;
        try
        {
            rows = await sync.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            throw new CliException(ExitCodes.RemoteServiceFailed, ex.Message, null, ex);
        }

        if (sync.MissingGroups.Count > 0)
        {
            Errors.WriteWarning($"{(sync.MissingGroups.Count > 1 ? "Groupes absents" : "Groupe absent")} du serveur : {string.Join(", ", sync.MissingGroups)}.");
        }

        var count = rows.Count(r => r.State == FogHostSyncState.ToUpdate);
        if (!settings.WhatIf && count > 0)
        {
            if (!settings.Yes)
            {
                Write(Prompts, rows);
                if (!await Confirmation.AskAsync(Prompts, $"Corriger {count} hôte(s) sur {connection.Server} ?", cancellationToken).ConfigureAwait(false))
                {
                    return ExitCodes.Cancelled;
                }
            }

            rows = await sync.ApplyAsync(rows, null, cancellationToken).ConfigureAwait(false);
        }

        if (settings.Json)
        {
            Console.WriteJson(rows.Select(r => new FogHostSyncJson(
                r.Id,
                r.Name,
                r.State,
                r.Changes.Count == 0 ? null : r.Changes.Select(c => new FogHostDifferenceJson(c.Label, c.Before, c.After)).ToList(),
                r.Notes.Count == 0 ? null : r.Notes)));
        }
        else if (rows.Count == 0)
        {
            Console.WriteRawLine("Aucun hôte dans les groupes du preset.");
        }
        else
        {
            Write(Console, rows);
        }

        return sync.MissingGroups.Count > 0 || rows.Any(r => r.State == FogHostSyncState.Failed) ? ExitCodes.CompletedWithErrors : ExitCodes.Success;
    }

    /// <summary>Les hôtes qui diffèrent ou qui demandent une décision ; les autres sont comptés.</summary>
    private static void Write(IAnsiConsole console, IReadOnlyList<FogHostSyncRow> rows)
    {
        var shown = rows.Where(r => r.State != FogHostSyncState.Unchanged || r.Notes.Count > 0).ToList();
        if (shown.Count > 0)
        {
            var table = ConsoleOutput.CreateTable("N°", "Hôte", "Écarts", "État", "Remarques");
            foreach (var row in shown)
            {
                table.AddTextRow(
                    row.Id.ToString(CultureInfo.InvariantCulture),
                    row.Name,
                    string.Join('\n', row.Changes.Select(c => string.IsNullOrEmpty(c.Before) ? $"{c.Label} : {c.After}" : $"{c.Label} : {c.Before} → {c.After}")),
                    row.State switch
                    {
                        FogHostSyncState.ToUpdate => "à corriger",
                        FogHostSyncState.Updated => "corrigé",
                        FogHostSyncState.Failed => "échec",
                        _ => "gardé",
                    },
                    string.Join('\n', row.Notes));
            }

            console.WriteFull(table);
        }

        if (rows.Count > shown.Count)
        {
            console.WriteRawLine($"{rows.Count - shown.Count} hôte(s) conforme(s) au preset.");
        }
    }
}

/// <summary>État de l'extension, en JSON.</summary>
internal sealed record FogPluginJson(bool Active, bool UpToDate, IReadOnlyList<string> Rules);

/// <summary>Montre l'extension d'inscription, ou retire la règle d'un preset.</summary>
internal sealed class FogPluginCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector, FogSsh ssh, IFogShells shells)
    : FogCommand<FogPluginCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogServerSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--remove")]
        [Description("Retire la règle du preset, et l'extension si aucune autre règle ne reste.")]
        public bool Remove { get; set; }

        [CommandOption("--host-key <EMPREINTE>")]
        [Description("Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset.")]
        public string? HostKey { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        internal override string? PresetFile => PresetPath;

        public override ValidationResult Validate() => FogSsh.ValidateHostKey(HostKey) ?? base.Validate();
    }

    protected override void BeforeConnection(Settings settings)
    {
        if (settings.Remove)
        {
            Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes.");
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var fog = connection.Fog;
        if (FogSshSettings.FromPreset(fog) is not { } access)
        {
            throw new CliException(ExitCodes.ValidationFailed, "Ce preset n'a pas d'accès SSH au serveur FOG.", null);
        }

        var trusted = await ssh.TrustAsync(access, settings.HostKey, Prompts, cancellationToken).ConfigureAwait(false);
        var password = trusted.KeyFile is null ? connection.Secrets.Resolver.Resolve(trusted.Password, "Mot de passe SSH du serveur FOG") : null;
        using var shell = await shells.ConnectAsync(trusted, connection.Secrets.Resolver, cancellationToken).ConfigureAwait(false);
        var slug = fog.Registration.Slug.Trim();
        if (settings.Remove)
        {
            if (!settings.Yes && !await Confirmation.AskAsync(Prompts, $"Retirer la règle {slug} de {connection.Server} ?", cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }

            var isGone = await FogPluginStatus.RemoveAsync(connection.Client, shell, password, slug, cancellationToken).ConfigureAwait(false);
            if (!settings.Json)
            {
                Console.WriteRawLine(isGone ? "Extension retirée du serveur." : $"Règle {slug} retirée.");
                return ExitCodes.Success;
            }
        }

        var plugin = FogRegistrationPlugin.FromPreset(connection.Preset, new FogPublishInputs().ImageName(connection.Preset));
        var status = await FogPluginStatus.ReadAsync(connection.Client, shell, password, plugin, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(new FogPluginJson(status.IsActive, status.IsUpToDate, status.Rules));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Extension", status.Rules.Count == 0 ? "absente" : status.IsActive ? "active" : "inactive");
        table.AddTextRow("Règle " + slug, !status.Rules.Contains(slug) ? "absente" : status.IsUpToDate ? "à jour" : "différente du preset");
        if (status.Rules.Where(r => r != slug).ToList() is { Count: > 0 } others)
        {
            table.AddTextRow("Autres règles", string.Join(", ", others));
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}
