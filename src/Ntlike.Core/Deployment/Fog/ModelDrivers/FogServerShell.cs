using System.Net.Sockets;
using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Fichier d'un dossier du serveur.</summary>
/// <param name="RelativePath">Chemin relatif au dossier demandé, séparé par <c>/</c>.</param>
/// <param name="Length">Taille.</param>
/// <param name="ModifiedUtc">Date de modification.</param>
public sealed record FogServerFile(string RelativePath, long Length, DateTime ModifiedUtc);

/// <summary>Résultat d'une commande du serveur.</summary>
public sealed record FogServerCommandResult(int ExitCode, string Output);

/// <summary>Échec de la connexion SSH ou d'une opération sur le serveur, avec un message destiné à l'utilisateur.</summary>
public sealed class FogServerShellException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Accès au serveur FOG par SSH : fichiers (SFTP) et commandes.</summary>
public interface IFogServerShell : IDisposable
{
    /// <summary>Fichiers d'un dossier et de ses sous-dossiers ; vide s'il est absent.</summary>
    Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken);

    Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken);

    /// <summary>Écrit un fichier par un nom temporaire, puis lui donne sa date.</summary>
    Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken);

    Task DeleteAsync(string path, CancellationToken cancellationToken);

    /// <summary>Lance une commande. <paramref name="input"/> passe par l'entrée standard, jamais par la ligne de commande.</summary>
    Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken);
}

/// <summary>Paramètres de connexion. Le mot de passe reste un <see cref="SecretValue"/> jusqu'à la connexion.</summary>
public sealed record FogSshSettings(string Host, int Port, string UserName)
{
    public SecretValue? Password { get; init; }

    public string? KeyFile { get; init; }

    /// <summary>Empreinte attendue (<c>SHA256:…</c>) ; sans elle, aucune connexion.</summary>
    public string? HostKeyFingerprint { get; init; }

    /// <summary>Libellé du mot de passe, pour une saisie.</summary>
    public string Purpose { get; init; } = "Mot de passe SSH du serveur FOG";

    /// <summary>Chemin du mot de passe dans le preset.</summary>
    public string PasswordPath { get; init; } = "deployment.fog.ssh.password";

    /// <summary>Mot de passe dont une commande aura besoin ; aucun avec une clé.</summary>
    internal IReadOnlyList<HostedSecret> Secrets(ISecretResolver resolver) => KeyFile is null ? HostedSecret.Of(PasswordPath, Purpose, Password, resolver) : [];

    /// <summary>Paramètres du preset ; l'hôte vient de l'adresse de FOG s'il n'est pas donné. Null s'il manque un hôte ou un compte.</summary>
    public static FogSshSettings? FromPreset(FogOptions fog)
    {
        ArgumentNullException.ThrowIfNull(fog);
        return From(fog, fog.Ssh);
    }

    /// <summary>Accès qui reçoit les images : celui du nœud de stockage s'il est donné, sinon celui du serveur. Null si aucun n'est activé.</summary>
    public static FogSshSettings? ForImages(FogOptions fog)
    {
        ArgumentNullException.ThrowIfNull(fog);
        return fog.Capture.Ssh is { Enabled: true } own ? From(fog, own) is { } node ? node with { Purpose = "Mot de passe SSH du nœud de stockage FOG", PasswordPath = "deployment.fog.capture.ssh.password" } : null
            : fog.Ssh.Enabled ? FromPreset(fog) : null;
    }

    private static FogSshSettings? From(FogOptions fog, FogSshOptions ssh)
    {
        var host = !string.IsNullOrWhiteSpace(ssh.Host) ? ssh.Host.Trim() : FogServerAddress.TryParse(fog.ServerUrl, out var server) ? server.Host : null;
        return host is null || string.IsNullOrWhiteSpace(ssh.UserName)
            ? null
            : new FogSshSettings(host, ssh.Port, ssh.UserName.Trim())
            {
                Password = ssh.Password,
                KeyFile = string.IsNullOrWhiteSpace(ssh.KeyFile) ? null : ssh.KeyFile.Trim(),
                HostKeyFingerprint = string.IsNullOrWhiteSpace(ssh.HostKeyFingerprint) ? null : ssh.HostKeyFingerprint.Trim(),
            };
    }
}

/// <summary>Accès SSH réel (SSH.NET). La clé du serveur est comparée à l'empreinte enregistrée avant tout envoi d'identifiant.</summary>
public sealed class FogServerShell : IFogServerShell
{
    private readonly SshClient _ssh;
    private readonly SftpClient _sftp;

    private FogServerShell(SshClient ssh, SftpClient sftp)
    {
        _ssh = ssh;
        _sftp = sftp;
    }

    /// <summary>Empreinte normalisée (<c>SHA256:</c> et base64 sans remplissage), ou null si elle n'est pas valide.</summary>
    public static string? NormalizeFingerprint(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
        {
            text = text["SHA256:".Length..];
        }

        text = text.TrimEnd('=');
        Span<byte> hash = stackalloc byte[33];
        return text.Length == 43 && Convert.TryFromBase64String(text + "=", hash, out var length) && length == 32 ? "SHA256:" + text : null;
    }

    /// <summary>
    /// Empreinte que présente le serveur, sans s'authentifier : à montrer à l'utilisateur au premier contact, pour qu'il la
    /// compare à celle du serveur (<c>ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub</c>).
    /// </summary>
    public static async Task<string> ReadHostKeyAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        string? fingerprint = null;
        using var client = new SshClient(new ConnectionInfo(host, port, "ntlike", new NoneAuthenticationMethod("ntlike")) { Timeout = TimeSpan.FromSeconds(15) });
        client.HostKeyReceived += (_, e) =>
        {
            fingerprint = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = false;
        };
        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (fingerprint is null && IsConnectionFailure(ex))
        {
            throw Unreachable(host, port, ex);
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            // Refus attendu : la clé a été lue.
        }

        return fingerprint ?? throw new FogServerShellException($"{host} n'a pas présenté de clé SSH.");
    }

    /// <summary>Ouvre la connexion d'une action du plan, par le service de l'application s'il existe.</summary>
    internal static async Task<IFogServerShell> OpenAsync(IHostedActionContext context, FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetService<IFogServerShellFactory>() is { } factory
            ? await factory.ConnectAsync(settings, secrets, cancellationToken).ConfigureAwait(false)
            : await ConnectAsync(settings, secrets, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ouvre la connexion.</summary>
    /// <exception cref="FogServerShellException">Clé inconnue ou différente, identifiants refusés, serveur injoignable.</exception>
    public static async Task<FogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        var expected = NormalizeFingerprint(settings.HostKeyFingerprint);
        if (expected is null)
        {
            var presented = await ReadHostKeyAsync(settings.Host, settings.Port, cancellationToken).ConfigureAwait(false);
            throw new FogServerShellException($"Clé SSH de {settings.Host} à vérifier puis à enregistrer : {presented}");
        }

        var password = secrets.Resolve(settings.Password, settings.Purpose) ?? string.Empty;
        var methods = new List<AuthenticationMethod>();
        PrivateKeyFile? key = null;
        KeyboardInteractiveAuthenticationMethod? interactive = null;
        try
        {
            if (settings.KeyFile is { } file)
            {
                try
                {
                    key = password.Length == 0 ? new PrivateKeyFile(file) : new PrivateKeyFile(file, password);
                }
                catch (Exception ex) when (ex is SshException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    throw new FogServerShellException($"Clé privée illisible : {file} ({ex.Message})", ex);
                }

                methods.Add(new PrivateKeyAuthenticationMethod(settings.UserName, key));
            }
            else
            {
                methods.Add(new PasswordAuthenticationMethod(settings.UserName, password));
                interactive = new KeyboardInteractiveAuthenticationMethod(settings.UserName);
                interactive.AuthenticationPrompt += (_, e) =>
                {
                    foreach (var prompt in e.Prompts)
                    {
                        prompt.Response = password;
                    }
                };
                methods.Add(interactive);
            }

            string? mismatch = null;
            void Check(object? sender, HostKeyEventArgs e)
            {
                e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, expected, StringComparison.Ordinal);
                if (!e.CanTrust)
                {
                    mismatch = "SHA256:" + e.FingerPrintSHA256;
                }
            }

            var info = new ConnectionInfo(settings.Host, settings.Port, settings.UserName, [.. methods]) { Timeout = TimeSpan.FromSeconds(30) };
            // De gros fichiers peuvent passer par FOG ou par l'autre connexion entre deux demandes.
            var ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
            var sftp = new SftpClient(info) { BufferSize = 256 * 1024, KeepAliveInterval = TimeSpan.FromSeconds(30) };
            ssh.HostKeyReceived += Check;
            sftp.HostKeyReceived += Check;
            try
            {
                await ssh.ConnectAsync(cancellationToken).ConfigureAwait(false);
                await sftp.ConnectAsync(cancellationToken).ConfigureAwait(false);
                return new FogServerShell(ssh, sftp);
            }
            catch (Exception ex)
            {
                ssh.Dispose();
                sftp.Dispose();
                throw ex switch
                {
                    _ when mismatch is not null => new FogServerShellException($"La clé SSH de {settings.Host} a changé : {mismatch}. Connexion refusée.", ex),
                    SshAuthenticationException => new FogServerShellException($"{settings.Host} refuse le compte {settings.UserName}.", ex),
                    _ when IsConnectionFailure(ex) => Unreachable(settings.Host, settings.Port, ex),
                    _ => ex,
                };
            }
        }
        finally
        {
            key?.Dispose();
            interactive?.Dispose();
        }
    }

    public async Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken)
    {
        var files = new List<FogServerFile>();
        await ListAsync(directory.TrimEnd('/'), string.Empty, files, cancellationToken).ConfigureAwait(false);
        return files;
    }

    public async Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken)
    {
        if (directory.Length == 0 || directory == "/" || await _sftp.ExistsAsync(directory, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var parent = directory.LastIndexOf('/');
        if (parent > 0)
        {
            await CreateDirectoryAsync(directory[..parent], cancellationToken).ConfigureAwait(false);
        }

        await Guard(directory, () => _sftp.CreateDirectoryAsync(directory, cancellationToken)).ConfigureAwait(false);
    }

    public Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken) => Guard(path, async () =>
    {
        var temporary = path + ".ntlike-part";
        var progress = sent is null ? null : new SentBytes(sent);
        await _sftp.UploadFileAsync(content, temporary, true, progress, cancellationToken).ConfigureAwait(false);
        if (modifiedUtc is { } date)
        {
            _sftp.SetLastWriteTimeUtc(temporary, date);
        }

        if (await _sftp.ExistsAsync(path, cancellationToken).ConfigureAwait(false))
        {
            await _sftp.DeleteFileAsync(path, cancellationToken).ConfigureAwait(false);
        }

        await _sftp.RenameFileAsync(temporary, path, cancellationToken).ConfigureAwait(false);
    });

    public Task DeleteAsync(string path, CancellationToken cancellationToken) => Guard(path, () => _sftp.DeleteFileAsync(path, cancellationToken));

    public async Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken)
    {
        using var run = _ssh.CreateCommand(command, Encoding.UTF8);
        var execution = run.ExecuteAsync(cancellationToken);
        if (input is not null)
        {
            // Jamais fermé ici : la fin de saisie peut croiser la fin de la commande, et OpenSSH coupe alors la connexion.
            var stream = run.CreateInputStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(input + "\n"), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        await execution.ConfigureAwait(false);
        return new FogServerCommandResult(run.ExitStatus ?? -1, (run.Result + run.Error).Trim());
    }

    public void Dispose()
    {
        _sftp.Dispose();
        _ssh.Dispose();
    }

    private async Task ListAsync(string root, string relative, List<FogServerFile> files, CancellationToken cancellationToken)
    {
        var directory = relative.Length == 0 ? root : $"{root}/{relative}";
        try
        {
            await foreach (var item in _sftp.ListDirectoryAsync(directory, cancellationToken).ConfigureAwait(false))
            {
                if (item.Name is "." or "..")
                {
                    continue;
                }

                var path = relative.Length == 0 ? item.Name : $"{relative}/{item.Name}";
                if (item.IsDirectory)
                {
                    await ListAsync(root, path, files, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    files.Add(new FogServerFile(path, item.Length, item.LastWriteTimeUtc));
                }
            }
        }
        catch (SftpPathNotFoundException)
        {
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new FogServerShellException($"Accès refusé sur le serveur : {directory}", ex);
        }
    }

    private static async Task Guard(string path, Func<Task> operation)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new FogServerShellException($"Accès refusé sur le serveur : {path}", ex);
        }
        catch (Exception ex) when (ex is SshException or IOException)
        {
            throw new FogServerShellException($"Échec sur le serveur : {path} ({ex.Message})", ex);
        }
    }

    private static bool IsConnectionFailure(Exception ex) => ex is SshException or SocketException or IOException;

    private static FogServerShellException Unreachable(string host, int port, Exception ex) =>
        new($"Serveur SSH injoignable : {host}:{ScriptText.Int(port)} ({ex.Message})", ex);

    private sealed class SentBytes(Action<long> sent) : IProgress<UploadFileProgressReport>
    {
        public void Report(UploadFileProgressReport value) => sent((long)value.TotalBytesUploaded);
    }
}
