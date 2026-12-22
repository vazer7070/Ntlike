using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Execution;

namespace Ntlike.App.Services.Deploy;

/// <summary>
/// Ce que les pages « FOG » lisent hors de l'API : autorité publiée par le serveur, clé SSH, commutateurs Hyper-V et modèle de cet
/// ordinateur. Les tests remplacent ces lectures.
/// </summary>
public class FogSystemAccess(IProcessRunner processes, IHostEnvironment host)
{
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Autorité de certification publiée par le serveur FOG.</summary>
    public virtual Task<FogPublishedAuthority> ReadAuthorityAsync(FogServerAddress server, CancellationToken cancellationToken) =>
        FogApiClient.ReadPublishedAuthorityAsync(server, null, cancellationToken);

    /// <summary>Empreinte de la clé d'hôte SSH, sans ouvrir de session.</summary>
    public virtual Task<string> ReadSshKeyAsync(string server, int port, CancellationToken cancellationToken) =>
        FogServerShell.ReadHostKeyAsync(server, port, cancellationToken);

    /// <summary>Commutateurs virtuels de cet ordinateur ; vide sans Hyper-V.</summary>
    public virtual async Task<IReadOnlyList<string>> ReadSwitchesAsync(CancellationToken cancellationToken) =>
        await RunAsync("Get-VMSwitch -ErrorAction Stop | Sort-Object Name | ForEach-Object { $_.Name }", cancellationToken).ConfigureAwait(false);

    /// <summary>Modèle de cet ordinateur, tel que FOG le lit (<c>system-product-name</c>) ; null s'il est inconnu.</summary>
    public virtual async Task<string?> ReadComputerModelAsync(CancellationToken cancellationToken) =>
        (await RunAsync("(Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).Model", cancellationToken).ConfigureAwait(false)).FirstOrDefault();

    private async Task<IReadOnlyList<string>> RunAsync(string script, CancellationToken cancellationToken)
    {
        if (!host.IsWindows)
        {
            return [];
        }

        try
        {
            var command = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; " + script;
            var result = await processes.RunAsync(
                new ProcessRequest("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command}\"") { Timeout = ScriptTimeout },
                null,
                cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0
                ? result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [];
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return [];
        }
    }
}
