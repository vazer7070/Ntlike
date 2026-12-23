using System.Globalization;
using System.Net.Sockets;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Security;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Machine Linux jointe par SSH, en root ou par <c>sudo</c>. Rien n'y est installé : le programme de session est envoyé à chaque ouverture.
/// La clé de la machine est comparée à l'empreinte enregistrée avant tout envoi d'identifiant.
/// </summary>
public sealed class SshLinuxHost : LinuxShellHost, IAsyncDisposable
{
    private readonly LinuxSshSettings _settings;
    private readonly ISecretResolver _secrets;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SshClient? _client;

    /// <summary>Annulé quand la liaison ne répond plus : SSH.NET ne le dit pas aux commandes en cours.</summary>
    private CancellationToken _lost;

    /// <summary>Mot de passe attendu par <c>sudo</c> ; vide s'il n'en demande pas ; null tant que rien n'est su.</summary>
    private string? _sudo;

    private bool _isRoot;

    /// <summary>Appelé quand la machine refuse un mot de passe : une réponse gardée en mémoire est à oublier.</summary>
    public Action? SecretRefused { get; init; }

    public SshLinuxHost(LinuxSshSettings settings, ISecretResolver secrets, string workDirectory = "/var/tmp/ntlike")
        : base(NameOf(settings), workDirectory)
    {
        _settings = settings;
        _secrets = secrets;
    }

    public override string? Problem => !_settings.IsConfigured ? "Machine SSH à indiquer"
        : FogServerShell.NormalizeFingerprint(_settings.HostKeyFingerprint) is null ? "Clé SSH de la machine à accepter"
        : null;

    /// <summary>Temps entre deux contrôles de la liaison.</summary>
    internal TimeSpan WatchInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Sans réponse pendant ce temps, la liaison est perdue ; un envoi en cours sur une liaison lente retarde la réponse.</summary>
    internal TimeSpan WatchTimeout { get; init; } = TimeSpan.FromSeconds(90);

    private string Host => _settings.Host!.Trim();

    private bool HasKey => !string.IsNullOrWhiteSpace(_settings.KeyFile);

    private string User => string.IsNullOrWhiteSpace(_settings.UserName) ? "root" : _settings.UserName.Trim();

    /// <summary>Empreinte que présente la machine, sans s'authentifier.</summary>
    /// <exception cref="LinuxHostException">Machine injoignable.</exception>
    public static async Task<string> ReadHostKeyAsync(LinuxSshSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            return await FogServerShell.ReadHostKeyAsync(settings.Host!.Trim(), settings.Port, cancellationToken).ConfigureAwait(false);
        }
        catch (FogServerShellException ex)
        {
            throw new LinuxHostException(ex.Message, ex) { State = LinuxHostState.SshUnreachable };
        }
    }

    public override string ScriptCommand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!_settings.IsConfigured)
        {
            return "sudo bash " + path.Split('/', '\\')[^1];
        }

        // Deux lignes, sans « && » : Windows PowerShell 5.1 ne le connaît pas. Seul scp attend une adresse IPv6 entre crochets.
        var host = Host.Trim('[', ']');
        var port = _settings.Port.ToString(CultureInfo.InvariantCulture);
        var remote = "/tmp/" + LinuxShell.Slug(path.Split('/', '\\')[^1], 100);
        return $"scp -P {port} \"{path}\" {User}@{(host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host)}:{remote}\n"
            + $"ssh -t -p {port} {User}@{host} {(User == "root" ? string.Empty : "sudo ")}bash {remote}";
    }

    public override async Task<ILinuxSession> OpenAsync(Action<string>? output, CancellationToken cancellationToken) =>
        new SshLinuxSession(this, await OpenShellAsync(output, cancellationToken).ConfigureAwait(false));

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _client?.Dispose();
            _client = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task<ILinuxTransport> ConnectAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = await ClientAsync(cancellationToken).ConfigureAwait(false);
            await PrepareRightsAsync(client, cancellationToken).ConfigureAwait(false);
            var sudo = _isRoot ? string.Empty : _sudo!.Length > 0 ? "sudo -k -S -p '' -- " : "sudo -n -- ";
            var transport = new SshTransport(client, sudo + "/bin/bash " + string.Join(' ', arguments.Select(LinuxShell.Quote)), _lost);
            if (!_isRoot && _sudo is { Length: > 0 } password)
            {
                // Lu par sudo sur l'entrée, avant tout le reste : jamais sur une ligne de commande.
                await transport.Input.WriteAsync(System.Text.Encoding.UTF8.GetBytes(password + "\n"), cancellationToken).ConfigureAwait(false);
                await transport.Input.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            return transport;
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            throw Unreachable(ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    protected internal override LinuxHostException Failure(string text, int? exitCode)
    {
        if (!_isRoot && exitCode == 1)
        {
            _sudo = null;
            SecretRefused?.Invoke();
            return new LinuxHostException($"sudo refuse le mot de passe ou les droits de {User}.") { State = LinuxHostState.RightsMissing };
        }

        return base.Failure(text, exitCode);
    }

    private static string NameOf(LinuxSshSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.IsConfigured ? $"SSH ({settings.Host!.Trim()})" : "SSH";
    }

    private static bool IsConnectionFailure(Exception ex) => ex is SshException or SocketException or IOException or ObjectDisposedException;

    private LinuxHostException Unreachable(Exception ex) =>
        new($"Machine SSH injoignable : {Host}:{_settings.Port.ToString(CultureInfo.InvariantCulture)} ({ex.Message})", ex) { State = LinuxHostState.SshUnreachable };

    private async Task<SshClient> ClientAsync(CancellationToken cancellationToken)
    {
        if (_client is { IsConnected: true } known)
        {
            return known;
        }

        _client?.Dispose();
        _client = null;
        if (!_settings.IsConfigured)
        {
            throw new LinuxHostException(LinuxHostStates.Message(LinuxHostState.SshNotConfigured)) { State = LinuxHostState.SshNotConfigured };
        }

        if (FogServerShell.NormalizeFingerprint(_settings.HostKeyFingerprint) is not { } expected)
        {
            var key = await ReadHostKeyAsync(_settings, cancellationToken).ConfigureAwait(false);
            throw new LinuxHostException($"Clé SSH de {Host} à accepter : {key}") { State = LinuxHostState.SshKeyUnknown, HostKey = key };
        }

        var password = (HasKey && _settings.Password is null ? null : ReadPassword()) ?? string.Empty;
        using var key1 = OpenKey();
        using var interactive = new KeyboardInteractiveAuthenticationMethod(User);
        interactive.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                prompt.Response = password;
            }
        };
        var methods = new List<AuthenticationMethod>();
        if (key1 is not null)
        {
            methods.Add(new PrivateKeyAuthenticationMethod(User, key1));
        }

        if (password.Length > 0 || key1 is null)
        {
            methods.Add(new PasswordAuthenticationMethod(User, password));
            methods.Add(interactive);
        }

        string? changed = null;
        var client = new SshClient(new ConnectionInfo(Host, _settings.Port, User, [.. methods]) { Timeout = TimeSpan.FromSeconds(30) });
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, expected, StringComparison.Ordinal);
            changed = e.CanTrust ? null : "SHA256:" + e.FingerPrintSHA256;
        };
        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            var lost = new CancellationTokenSource();
            _lost = lost.Token;
            _ = WatchAsync(client, lost);
            return _client = client;
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (ex is SshAuthenticationException && changed is null)
            {
                SecretRefused?.Invoke();
            }

            throw ex switch
            {
                _ when changed is not null => new LinuxHostException($"La clé SSH de {Host} a changé : {changed}. Connexion refusée.", ex)
                {
                    State = LinuxHostState.SshKeyChanged,
                    HostKey = changed,
                },
                SshAuthenticationException => new LinuxHostException($"{Host} refuse le compte {User}.", ex) { State = LinuxHostState.SshRefused },
                _ when IsConnectionFailure(ex) => Unreachable(ex),
                _ => ex,
            };
        }
    }

    /// <summary>
    /// Ferme une liaison qui ne répond plus (câble débranché, machine éteinte) : une étape muette l'attendrait sans fin. Une réponse est
    /// demandée, car un envoi seul ne dit rien de l'autre bout.
    /// </summary>
    private async Task WatchAsync(SshClient client, CancellationTokenSource lost)
    {
        try
        {
            while (client.IsConnected)
            {
                await Task.Delay(WatchInterval).ConfigureAwait(false);

                // L'ouverture d'un canal attend sa réponse sans rendre la main.
                await Task.Run(() => AnswersAsync(client)).WaitAsync(WatchTimeout).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsConnectionFailure(ex) || ex is TimeoutException or InvalidOperationException or OperationCanceledException)
        {
            await lost.CancelAsync().ConfigureAwait(false);
            client.Dispose();
        }
    }

    private static async Task AnswersAsync(SshClient client)
    {
        using var command = client.CreateCommand(":");
        try
        {
            await command.ExecuteAsync().ConfigureAwait(false);
        }
        catch (SshOperationTimeoutException)
        {
            throw;
        }
        catch (SshException) when (client.IsConnected)
        {
            // Canal refusé (MaxSessions) : la machine répond.
        }
    }

    /// <summary>Mot de passe du compte ; demandé s'il n'est pas dans les réglages.</summary>
    private string? ReadPassword() => Secret(_settings.Password is { IsEmpty: false } known ? known : SecretValue.PromptAtBuild(), $"Mot de passe de {User}@{Host}");

    private string? Secret(SecretValue? value, string purpose)
    {
        try
        {
            return _secrets.Resolve(value, purpose);
        }
        catch (SecretResolutionException ex)
        {
            throw new LinuxHostException(ex.Message, ex) { State = LinuxHostState.SshRefused };
        }
    }

    private PrivateKeyFile? OpenKey()
    {
        if (!HasKey)
        {
            return null;
        }

        var file = _settings.KeyFile!.Trim();
        try
        {
            var phrase = Secret(_settings.KeyPassphrase, "Phrase de la clé SSH");
            return string.IsNullOrEmpty(phrase) ? new PrivateKeyFile(file) : new PrivateKeyFile(file, phrase);
        }
        catch (Exception ex) when (ex is SshException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new LinuxHostException($"Clé privée illisible : {file} ({ex.Message})", ex) { State = LinuxHostState.SshRefused };
        }
    }

    /// <summary>
    /// Root, sudo sans mot de passe ou sudo avec : à savoir d'avance, un mot de passe envoyé pour rien serait pris pour la suite du programme.
    /// </summary>
    private async Task PrepareRightsAsync(SshClient client, CancellationToken cancellationToken)
    {
        if (_isRoot || _sudo is not null)
        {
            return;
        }

        using var command = client.CreateCommand("/bin/sh -c 'id -u; command -v sudo >/dev/null 2>&1 || exit 3; sudo -k -n true 2>/dev/null || exit 4'");
        await command.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        if (command.Result.Split('\n').Any(l => l.Trim() == "0"))
        {
            _isRoot = true;
            return;
        }

        _sudo = command.ExitStatus switch
        {
            0 => string.Empty,
            4 => ReadPassword() is { Length: > 0 } password
                ? password
                : throw new LinuxHostException($"sudo demande le mot de passe de {User} sur {Host}.") { State = LinuxHostState.RightsMissing },
            _ => throw new LinuxHostException($"{User} n'est pas root et sudo est absent de {Host}.") { State = LinuxHostState.RightsMissing },
        };
    }
}
