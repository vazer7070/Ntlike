using System.ComponentModel;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Élément publié, en JSON.</summary>
internal sealed record FogPublishItemJson(
    FogPublishKind Kind,
    string Name,
    FogPublishOutcome Outcome,
    int? Id,
    IReadOnlyList<string>? Changes,
    IReadOnlyList<string>? Notes,
    IReadOnlyList<string>? Warnings,
    string? Error);

/// <summary>Bilan de <c>fog publish --json</c>.</summary>
internal sealed record FogPublishJson(bool Preview, bool HasChanges, bool HasFailures, IReadOnlyList<FogPublishItemJson> Items)
{
    internal static FogPublishJson From(FogPublishReport report) => new(
        report.IsPreview,
        report.HasChanges,
        report.HasFailures,
        report.Items.Select(i => new FogPublishItemJson(
            i.Kind,
            i.Name,
            i.Outcome,
            i.Id,
            NullIfEmpty(i.Changes.Select(c => c.ToString())),
            NullIfEmpty(i.Notes),
            NullIfEmpty(i.Warnings),
            i.Error)).ToList());

    private static List<string>? NullIfEmpty(IEnumerable<string> lines) => lines.ToList() is { Count: > 0 } list ? list : null;
}

/// <summary>Publie l'image, les snapins, les groupes, le WinPE, l'inscription et le menu d'un preset sur le serveur FOG.</summary>
internal sealed class FogPublishCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector, IHostEnvironment host, IFogShells shells)
    : FogCommand<FogPublishCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogServerSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier produit par une construction. Par défaut : Output de l'espace de travail.")]
        public string? Output { get; set; }

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike pour une image Linux construite sous Linux.")]
        public string? Workspace { get; set; }

        [CommandOption("--what-if")]
        [Description("Compare le preset et le serveur, sans rien écrire.")]
        public bool WhatIf { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        internal override string? PresetFile => PresetPath;

        public override ValidationResult Validate() =>
            Output is not null && !Directory.Exists(Output) ? ValidationResult.Error($"Dossier introuvable : {Output}") : base.Validate();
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
        await CheckSignInAsync(connection.Client, cancellationToken).ConfigureAwait(false);
        using var publisher = new FogPublisher(
            connection.Client,
            connection.Preset,
            FogPublishInputs.FromOutput(OutputDirectory(settings, connection.Preset), PresetFilesDirectory(settings), host.ToLocalPath(HostPaths.Workspace(settings.Workspace, connection.Preset, host.IsWindows))),
            connection.Secrets.Resolver,
            token => Connector.SignInAsync(connection, token),
            token => Core.Deployment.Fog.Publishing.FogConnector.OpenShellAsync(connection.Preset.Deployment.Fog, connection.Secrets.Resolver, shells, token));
        if (settings.WhatIf)
        {
            return Finish(settings, await publisher.PreviewAsync(settings.Json ? null : new Lines(this, preview: true), cancellationToken).ConfigureAwait(false));
        }

        if (!settings.Yes)
        {
            var preview = await publisher.PreviewAsync(new Lines(this, preview: true, Prompts), cancellationToken).ConfigureAwait(false);
            if (preview.HasFailures || !preview.HasChanges)
            {
                return settings.Json ? Finish(settings, preview) : preview.HasFailures ? ExitCodes.CompletedWithErrors : ExitCodes.Success;
            }

            if (!await Confirmation.AskAsync(Prompts, $"Publier sur {connection.Server} ?", cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }
        }

        return Finish(settings, await publisher.PublishAsync(settings.Json ? null : new Lines(this, preview: false), cancellationToken).ConfigureAwait(false));

        int Finish(Settings options, FogPublishReport report)
        {
            if (options.Json)
            {
                Console.WriteRawLine(connection.CreateMasker().Apply(NtlikeJson.Serialize(FogPublishJson.From(report))));
            }
            else if (report.Items.Count == 0)
            {
                Console.WriteRawLine("Rien à publier dans ce preset.");
            }

            return report.HasFailures ? ExitCodes.CompletedWithErrors : ExitCodes.Success;
        }
    }

    /// <summary>Jeton absent ou refusé : la commande s'arrête avant le premier élément.</summary>
    private static async Task CheckSignInAsync(FogApiClient client, CancellationToken cancellationToken)
    {
        try
        {
            await client.WhoAmIAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (FogApiException ex) when (ex.IsNotFound)
        {
            // Route absente de ce serveur : les éléments diront si le jeton est accepté.
        }
    }

    private static string? PresetFilesDirectory(Settings settings) => Planning.PresetFiles.DirectoryOf(settings.PresetPath);

    /// <summary>Dossier demandé, sinon celui de l'espace de travail s'il existe.</summary>
    private string? OutputDirectory(Settings settings, Preset preset)
    {
        if (settings.Output is not null)
        {
            return Path.GetFullPath(settings.Output);
        }

        var local = host.ToLocalPath(new WorkspaceLayout(HostPaths.Workspace(settings.Workspace, preset, host.IsWindows)).OutputDirectory);
        return local is not null && Directory.Exists(local) ? local : null;
    }

    /// <summary>Une ligne par élément terminé.</summary>
    private sealed class Lines(FogPublishCommand command, bool preview, IAnsiConsole? output = null) : IProgress<FogPublishProgress>
    {
        public void Report(FogPublishProgress value)
        {
            if (value.Finished is not { } item)
            {
                return;
            }

            var console = output ?? command.Console;
            var color = item.Outcome switch
            {
                FogPublishOutcome.Failed => "red",
                FogPublishOutcome.Skipped => "yellow",
                FogPublishOutcome.Unchanged => "grey",
                _ => preview ? "blue" : "green",
            };
            console.WriteMarkupLine($"[{color}]{item.ToString()}[/]");
            foreach (var warning in item.Outcome == FogPublishOutcome.Skipped ? item.Warnings.Skip(1) : item.Warnings)
            {
                console.WriteMarkupLine($"  [yellow]{warning}[/]");
            }
        }
    }
}
