using Ntlike.Core.Deployment.Fog.ModelDrivers;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Le serveur est cette machine : les commandes y sont lancées avec le dossier de FOG de l'essai.</summary>
internal sealed class RootedFogShell(string root) : IFogServerShell
{
    private readonly FogDirectImageTests.LocalShell _shell = new();
    private readonly string _home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;

    /// <summary>Serveur dont le dossier de FOG n'est pas celui par défaut ; rend sa racine.</summary>
    public static string Prepare(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "opt", "fog"));
        File.WriteAllText(Path.Combine(root, "opt", "fog", ".fogsettings"), "fogprogramdir='/base'\n");

        // Le vrai sudo refuserait un compte ordinaire, ou oublierait NTLIKE_ROOT et toucherait à la machine.
        var sudo = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "tools")).FullName, "sudo");
        File.WriteAllText(sudo, "#!/bin/sh\n[ \"$1\" = -n ] || exit 1\nshift\nexec \"$@\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(sudo, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return root;
    }

    public void Dispose() => _shell.Dispose();

    public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) => _shell.ListAsync(Home(directory), cancellationToken);

    public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => _shell.CreateDirectoryAsync(Home(directory), cancellationToken);

    public Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken) =>
        _shell.UploadAsync(content, Home(path), modifiedUtc, sent, cancellationToken);

    public Task DeleteAsync(string path, CancellationToken cancellationToken) => _shell.DeleteAsync(Home(path), cancellationToken);

    public Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken) =>
        _shell.RunAsync($"cd {FogDriverKit.ShellQuote(_home)}; export NTLIKE_ROOT={FogDriverKit.ShellQuote(root)} PATH={FogDriverKit.ShellQuote(Path.Combine(root, "tools"))}:$PATH; {command}", input, cancellationToken);

    private string Home(string path) => Path.IsPathRooted(path) ? path : Path.Combine(_home, path);
}
