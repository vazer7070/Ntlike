using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Accès SSH au serveur FOG, remplaçable dans les tests.</summary>
internal interface IFogShells : IFogServerShellFactory
{
    /// <summary>Empreinte présentée par le serveur, lue sans s'authentifier.</summary>
    Task<string> ReadHostKeyAsync(string host, int port, CancellationToken cancellationToken);
}

/// <summary>Accès réel.</summary>
internal sealed class FogShells : IFogShells
{
    public async Task<IFogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken) =>
        await FogServerShell.ConnectAsync(settings, secrets, cancellationToken).ConfigureAwait(false);

    public Task<string> ReadHostKeyAsync(string host, int port, CancellationToken cancellationToken) => FogServerShell.ReadHostKeyAsync(host, port, cancellationToken);
}

/// <summary>Premier contact en SSH : la clé du serveur est montrée, et rien n'est envoyé tant qu'elle n'est pas acceptée.</summary>
internal sealed class FogSsh(IFogShells shells)
{
    /// <summary>Erreur d'une option <c>--host-key</c> ; null si elle convient ou manque.</summary>
    public static ValidationResult? ValidateHostKey(string? hostKey) =>
        hostKey is not null && FogServerShell.NormalizeFingerprint(hostKey) is null ? ValidationResult.Error("--host-key attend une empreinte SHA256:… (43 caractères).") : null;

    /// <summary>Paramètres avec une clé de serveur connue : option de la commande, preset, sinon question.</summary>
    /// <param name="settings">Paramètres du preset.</param>
    /// <param name="hostKey">Option <c>--host-key</c>.</param>
    /// <param name="prompts">Console des questions.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CliException">Clé inconnue et console non interactive, ou clé refusée.</exception>
    public async Task<FogSshSettings> TrustAsync(FogSshSettings settings, string? hostKey, IAnsiConsole prompts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(prompts);
        if ((FogServerShell.NormalizeFingerprint(hostKey) ?? FogServerShell.NormalizeFingerprint(settings.HostKeyFingerprint)) is { } known)
        {
            return settings with { HostKeyFingerprint = known };
        }

        var presented = await shells.ReadHostKeyAsync(settings.Host, settings.Port, cancellationToken).ConfigureAwait(false);
        if (!prompts.Profile.Capabilities.Interactive)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Clé SSH de {settings.Host} inconnue : {presented}", $"Après contrôle : --host-key {presented}");
        }

        prompts.WriteMarkupLine($"Clé SSH de {settings.Host} : {presented}");
        return await Confirmation.AskAsync(prompts, "Accepter cette clé ?", cancellationToken).ConfigureAwait(false)
            ? settings with { HostKeyFingerprint = presented }
            : throw new CliException(ExitCodes.Cancelled, "Clé SSH refusée : rien n'a été envoyé.");
    }
}

/// <summary>Affiche l'empreinte de la clé SSH du serveur FOG.</summary>
internal sealed class FogSshKeyCommand(IAnsiConsole console, IFogShells shells) : AsyncCommand<FogSshKeyCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset|serveur>")]
        [Description("Preset, ou nom du serveur (hôte ou hôte:port).")]
        public string Target { get; set; } = string.Empty;

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Target) ? ValidationResult.Error("Indiquez un preset ou un serveur.") : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var (host, port) = Resolve(settings.Target.Trim());
        console.WriteRawLine(await shells.ReadHostKeyAsync(host, port, cancellationToken).ConfigureAwait(false));
        return ExitCodes.Success;
    }

    private static (string Host, int Port) Resolve(string target)
    {
        if (File.Exists(target) || target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var fog = PresetFiles.Load(target).Preset.Deployment.Fog;
            var host = !string.IsNullOrWhiteSpace(fog.Ssh.Host) ? fog.Ssh.Host.Trim()
                : FogServerAddress.TryParse(fog.ServerUrl, out var server) ? server.Host
                : throw new CliException(ExitCodes.InvalidArguments, "Ce preset n'indique pas de serveur FOG.");
            return (host, fog.Ssh.Port);
        }

        if (target.Contains("://", StringComparison.Ordinal) && FogServerAddress.TryParse(target, out var address))
        {
            return (address.Host, 22);
        }

        var separator = target.LastIndexOf(':');
        return separator > 0 && target.IndexOf(':', StringComparison.Ordinal) == separator
               && int.TryParse(target[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536
            ? (target[..separator], port)
            : (target, 22);
    }
}
