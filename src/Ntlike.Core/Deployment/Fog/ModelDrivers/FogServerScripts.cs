using System.Text;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Scripts envoyés au compte SSH du serveur FOG, puis lancés avec les droits root.</summary>
internal static class FogServerScripts
{
    public static async Task SendAsync(IFogServerShell shell, string path, string content, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await shell.UploadAsync(stream, path, null, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lance un script en root : directement, par sudo sans mot de passe, sinon avec celui du compte sur l'entrée standard.</summary>
    public static async Task<FogServerCommandResult> RunAsRootAsync(IFogServerShell shell, string path, string arguments, string? sudoPassword, CancellationToken cancellationToken)
    {
        var script = $"sh {FogDriverKit.ShellQuote(path)} {arguments}".TrimEnd();
        var probe = await shell.RunAsync("if [ \"$(id -u)\" = 0 ]; then echo root; elif sudo -n true 2>/dev/null; then echo sudo; else echo password; fi", null, cancellationToken).ConfigureAwait(false);
        return probe.Output switch
        {
            "root" => await shell.RunAsync(script, null, cancellationToken).ConfigureAwait(false),
            "sudo" => await shell.RunAsync("sudo -n " + script, null, cancellationToken).ConfigureAwait(false),
            _ when !string.IsNullOrEmpty(sudoPassword) => await shell.RunAsync("sudo -S -p '' " + script, sudoPassword, cancellationToken).ConfigureAwait(false),
            _ => new FogServerCommandResult(1, "sudo demande un mot de passe."),
        };
    }

    public static string LastLine(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
}
