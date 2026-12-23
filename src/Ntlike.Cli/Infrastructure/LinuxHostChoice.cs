using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

/// <summary>Options qui choisissent le système Linux d'une commande ; à porter par toute commande qui s'en sert.</summary>
internal interface ILinuxHostOptions
{
    /// <summary><c>--linux-host</c>.</summary>
    string? LinuxHost { get; }

    /// <summary><c>--linux-key</c>.</summary>
    string? LinuxKey { get; }

    /// <summary><c>--linux-host-key</c>.</summary>
    string? LinuxHostKey { get; }
}

/// <summary>Descriptions communes de ces options.</summary>
internal static class LinuxHostTexts
{
    public const string Host = "Système Linux : auto, wsl, local, ssh ou [[compte@]]machine[[:port]].";
    public const string Key = "Clé privée SSH.";
    public const string HostKey = "Empreinte attendue de la machine SSH (SHA256:…).";
}

/// <summary>Système Linux de la commande en cours : réglages gardés, changés par ses options.</summary>
internal sealed class LinuxHostChoice(LinuxHostSettingsFile file)
{
    private LinuxHostSettings? _settings;

    public LinuxHostSettings Settings => _settings ??= file.Load();

    /// <summary>Applique les options de la commande, sans rien garder.</summary>
    /// <exception cref="CliException">Valeur incorrecte.</exception>
    public void Apply(ILinuxHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = Settings;
        if (options.LinuxHost?.Trim() is { Length: > 0 } host)
        {
            if (Enum.GetNames<LinuxHostKind>().Any(n => n.Equals(host, StringComparison.OrdinalIgnoreCase)))
            {
                settings.Host = Enum.Parse<LinuxHostKind>(host, ignoreCase: true);
            }
            else
            {
                settings.Ssh = settings.Ssh.WithAddress(host) ?? throw new CliException(ExitCodes.InvalidArguments, $"Système Linux incorrect : {host}", "Valeurs : auto, wsl, local, ssh ou [compte@]machine[:port].");
                settings.Host = LinuxHostKind.Ssh;
            }
        }

        if (!string.IsNullOrWhiteSpace(options.LinuxKey))
        {
            settings.Ssh.KeyFile = Path.GetFullPath(options.LinuxKey);
        }

        if (!string.IsNullOrWhiteSpace(options.LinuxHostKey))
        {
            settings.Ssh.HostKeyFingerprint = LinuxSshSettings.NormalizeFingerprint(options.LinuxHostKey)
                ?? throw new CliException(ExitCodes.InvalidArguments, $"Empreinte incorrecte : {options.LinuxHostKey}");
        }
    }

    /// <summary>Garde les réglages de la commande.</summary>
    public void Save() => file.Save(Settings);

    /// <summary>Garde l'empreinte acceptée si la machine est celle des réglages.</summary>
    public void SaveFingerprint()
    {
        var kept = file.Load();
        if (kept.Ssh.IsConfigured && string.Equals(kept.Ssh.Host, Settings.Ssh.Host, StringComparison.OrdinalIgnoreCase) && kept.Ssh.Port == Settings.Ssh.Port)
        {
            kept.Ssh.HostKeyFingerprint = Settings.Ssh.HostKeyFingerprint;
            file.Save(kept);
        }
    }
}

/// <summary>Donne au choix du système Linux les options de la commande, avant son exécution.</summary>
internal sealed class LinuxHostInterceptor(LinuxHostChoice choice) : ICommandInterceptor
{
    public void Intercept(CommandContext context, CommandSettings settings)
    {
        if (settings is ILinuxHostOptions options)
        {
            choice.Apply(options);
        }
    }
}

/// <summary>Lecture de la clé d'une machine SSH, remplaçable dans les tests.</summary>
internal interface ILinuxHostKeys
{
    Task<string> ReadAsync(LinuxSshSettings settings, CancellationToken cancellationToken);
}

internal sealed class LinuxHostKeys : ILinuxHostKeys
{
    public Task<string> ReadAsync(LinuxSshSettings settings, CancellationToken cancellationToken) => SshLinuxHost.ReadHostKeyAsync(settings, cancellationToken);
}

/// <summary>Premier contact avec une machine SSH : sa clé est montrée, et rien n'est envoyé tant qu'elle n'est pas acceptée.</summary>
internal sealed class LinuxHostTrust(LinuxHostChoice choice, LinuxHostSelector hosts, ILinuxHostKeys keys)
{
    /// <summary>Demande d'accepter la clé si elle est inconnue.</summary>
    /// <exception cref="CliException">Console non interactive, ou clé refusée.</exception>
    public async Task EnsureAsync(IAnsiConsole prompts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        var ssh = choice.Settings.Ssh;
        if (hosts.Kind != LinuxHostKind.Ssh || !ssh.IsConfigured || !string.IsNullOrWhiteSpace(ssh.HostKeyFingerprint))
        {
            return;
        }

        var presented = await keys.ReadAsync(ssh, cancellationToken).ConfigureAwait(false);
        if (!prompts.Profile.Capabilities.Interactive)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Clé SSH de {ssh.Host} inconnue : {presented}", $"Après contrôle : --linux-host-key {presented}");
        }

        prompts.WriteMarkupLine($"Clé SSH de {ssh.Host} : {presented}");
        if (!await Confirmation.AskAsync(prompts, "Accepter cette clé ?", cancellationToken).ConfigureAwait(false))
        {
            throw new CliException(ExitCodes.Cancelled, "Clé SSH refusée : rien n'a été envoyé.");
        }

        ssh.HostKeyFingerprint = presented;
        choice.SaveFingerprint();
    }

    /// <summary>Mots de passe de la machine SSH : réglages, sinon saisie masquée.</summary>
    internal static ISecretResolver CreateSecrets(IAnsiConsole prompts, IEnumerable<ISecretProtector> protectors, Func<string, string?> environment) =>
        new SecretResolver(
            protectors.Where(p => p.IsAvailable),
            label => prompts.Profile.Capabilities.Interactive
                ? MaskedInput.Ask(prompts, $"{label} :", CancellationToken.None)
                : throw new SecretResolutionException($"{label} : saisie impossible. Indiquez-le : ntlike linux set --linux-password-env VARIABLE"),
            environment);

    /// <summary>Commande qui règle cet échec, ou null.</summary>
    internal static string? Advice(LinuxHostException failure) => failure switch
    {
        { HostKey: { } key } => $"Après contrôle : --linux-host-key {key}",
        { State: LinuxHostState.SshNotConfigured } => "--linux-host [compte@]machine",
        _ => LinuxHostStates.Action(failure.State) switch
        {
            LinuxHostAction.Install => "ntlike linux install",
            LinuxHostAction.Repair => "ntlike linux repair",
            _ => null,
        },
    };
}
