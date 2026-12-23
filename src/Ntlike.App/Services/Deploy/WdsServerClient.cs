using System.Text;
using System.Text.Json;
using Ntlike.App.Services.Source;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Deploy;

/// <summary>Lecture et commandes d'un serveur WDS, sur cet ordinateur ou par PowerShell à distance (WinRM).</summary>
public interface IWdsServerClient
{
    /// <param name="server">Nom du serveur ; null = cet ordinateur.</param>
    /// <exception cref="SourceOperationException">Serveur injoignable ou réponse illisible.</exception>
    Task<WdsServerStatus> ReadStatusAsync(string? server, CancellationToken cancellationToken = default);

    /// <summary>Lance wdsutil.exe une fois par ligne d'arguments ; s'arrête au premier échec.</summary>
    /// <returns>Sortie de wdsutil.</returns>
    /// <exception cref="SourceOperationException">Échec de wdsutil ; sa sortie est dans <see cref="SourceOperationException.Explanation"/>.</exception>
    Task<string> RunAsync(string? server, IReadOnlyList<string> commands, CancellationToken cancellationToken = default);

    /// <summary>Installe le rôle WDS et ses outils (Windows Server).</summary>
    /// <returns>Vrai si un redémarrage est nécessaire.</returns>
    Task<bool> InstallRoleAsync(string? server, CancellationToken cancellationToken = default);

    /// <summary>Bloque la remise des fichiers de réponses aux clients non authentifiés (valeur 0) et redémarre WDSServer.</summary>
    Task BlockHandsFreeAsync(string? server, CancellationToken cancellationToken = default);

    /// <summary>Rend le port 67 au serveur DHCP du même ordinateur et redémarre les deux services.</summary>
    Task ShareDhcpPortAsync(string? server, CancellationToken cancellationToken = default);
}

/// <summary>
/// Implémentation par Windows PowerShell 5.1. Le résultat tient sur une ligne ASCII (JSON en base64) : il ne dépend ni de la langue
/// du serveur, ni de la page de codes de la console.
/// </summary>
public sealed class WdsServerClient(IProcessRunner runner, IToolLocator tools, IHostEnvironment host) : IWdsServerClient
{
    internal const string Marker = "NTLIKE-WDS=";

    private const string StatusWork = """
        param($Unused)
        $ErrorActionPreference = 'Stop'
        function Read-Value($Item, [string[]]$Names) {
            foreach ($name in $Names) {
                $property = $Item.PSObject.Properties[$name]
                if ($property -and $null -ne $property.Value -and [string]$property.Value -ne '') { return [string]$property.Value }
            }
            return $null
        }
        $status = @{ computer = [string]$env:COMPUTERNAME; module = $false; groups = @(); installImages = @(); bootImages = @() }
        $windows = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        $status.system = [string]$windows.ProductName
        $status.build = [string]$windows.CurrentBuildNumber + '.' + [string]$windows.UBR
        $service = Get-Service -Name 'WDSServer' -ErrorAction SilentlyContinue
        $status.installed = $null -ne $service
        if ($service) {
            $status.service = [string]$service.Status
            $status.startType = Read-Value $service @('StartType')
        }
        $tftp = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP' -ErrorAction SilentlyContinue
        if ($tftp) { $status.rootFolder = Read-Value $tftp @('RootFolder') }
        $unattend = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend' -ErrorAction SilentlyContinue
        if ($unattend) { $status.handsFree = Read-Value $unattend @('AllowHandsFreeFunctionality') }
        $status.dhcpServer = $null -ne (Get-Service -Name 'DHCPServer' -ErrorAction SilentlyContinue)
        $pxe = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSPXE' -ErrorAction SilentlyContinue
        if ($pxe) { $status.useDhcpPorts = Read-Value $pxe @('UseDHCPPorts') }
        if (Get-Command -Name 'Get-WdsInstallImage' -ErrorAction SilentlyContinue) {
            $status.module = $true
            try {
                $status.groups = @(Get-WdsInstallImageGroup | ForEach-Object { Read-Value $_ @('Name', 'ImageGroupName', 'ImageGroup') } | Where-Object { $_ })
                $status.installImages = @(foreach ($group in $status.groups) {
                    foreach ($image in @(Get-WdsInstallImage -ImageGroup $group)) {
                        @{
                            group = $group
                            name = Read-Value $image @('Name', 'ImageName')
                            fileName = Read-Value $image @('FileName')
                            version = Read-Value $image @('Version')
                            enabled = Read-Value $image @('Enabled')
                        }
                    }
                })
                $status.bootImages = @(foreach ($image in @(Get-WdsBootImage)) {
                    @{
                        name = Read-Value $image @('Name', 'ImageName')
                        fileName = Read-Value $image @('FileName')
                        architecture = Read-Value $image @('Architecture')
                        version = Read-Value $image @('Version')
                        enabled = Read-Value $image @('Enabled')
                    }
                })
            }
            catch { $status.error = [string]$_.Exception.Message }
        }
        $status | ConvertTo-Json -Depth 4 -Compress
        """;

    /// <summary>La ligne d'arguments est transmise telle quelle : PowerShell 5.1 abîmerait les guillemets qu'elle contient.</summary>
    private const string CommandWork = """
        param([string[]]$Commands)
        $ErrorActionPreference = 'Stop'
        $path = Join-Path $env:SystemRoot 'System32\wdsutil.exe'
        if (-not (Test-Path -LiteralPath $path)) { return (@{ code = -1; output = 'wdsutil.exe introuvable.' } | ConvertTo-Json -Compress) }
        $output = New-Object System.Text.StringBuilder
        $code = 0
        foreach ($command in $Commands) {
            $start = New-Object System.Diagnostics.ProcessStartInfo $path, $command
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $process = [System.Diagnostics.Process]::Start($start)
            $errors = $process.StandardError.ReadToEndAsync()
            $null = $output.Append($process.StandardOutput.ReadToEnd())
            $process.WaitForExit()
            $null = $output.Append($errors.Result)
            $code = $process.ExitCode
            if ($code -ne 0) { break }
        }
        @{ code = $code; output = $output.ToString() } | ConvertTo-Json -Compress
        """;

    private const string RoleWork = """
        param($Unused)
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        if (-not (Get-Command -Name 'Install-WindowsFeature' -ErrorAction SilentlyContinue)) { throw 'Le rôle WDS n''existe que sur Windows Server.' }
        $result = Install-WindowsFeature -Name 'WDS-Deployment' -IncludeManagementTools
        @{ code = [int](-not $result.Success); output = [string]$result.ExitCode; restart = ([string]$result.RestartNeeded -ne 'No') } | ConvertTo-Json -Compress
        """;

    private const string BlockWork = """
        param($Unused)
        $ErrorActionPreference = 'Stop'
        $key = 'HKLM:\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend'
        if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }
        Set-ItemProperty -LiteralPath $key -Name 'AllowHandsFreeFunctionality' -Value 0 -Type DWord
        Restart-Service -Name 'WDSServer' -Force
        @{ code = 0; output = '' } | ConvertTo-Json -Compress
        """;

    private const string RestartWork = """
        param([string[]]$Names)
        $ErrorActionPreference = 'Stop'
        foreach ($name in $Names) {
            if ([string](Get-Service -Name $name).Status -eq 'Running') { Restart-Service -Name $name -Force }
        }
        @{ code = 0; output = '' } | ConvertTo-Json -Compress
        """;

    public async Task<WdsServerStatus> ReadStatusAsync(string? server, CancellationToken cancellationToken = default)
    {
        var json = await InvokeAsync(server, StatusWork, [], cancellationToken).ConfigureAwait(false);
        try
        {
            return WdsServerStatus.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new SourceOperationException("Réponse du serveur WDS illisible.", ex.Message, ex);
        }
    }

    public async Task<string> RunAsync(string? server, IReadOnlyList<string> commands, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var reply = await InvokeReplyAsync(server, CommandWork, commands, cancellationToken).ConfigureAwait(false);
        var output = (reply.Output ?? string.Empty).Trim();
        return reply.Code == 0
            ? output
            : throw new SourceOperationException($"wdsutil a échoué (code {reply.Code}).", output);
    }

    public async Task<bool> InstallRoleAsync(string? server, CancellationToken cancellationToken = default)
    {
        var reply = await InvokeReplyAsync(server, RoleWork, [], cancellationToken).ConfigureAwait(false);
        return reply.Code == 0 ? reply.Restart : throw new SourceOperationException("Installation du rôle WDS impossible.", reply.Output);
    }

    public Task BlockHandsFreeAsync(string? server, CancellationToken cancellationToken = default) =>
        InvokeReplyAsync(server, BlockWork, [], cancellationToken);

    public async Task ShareDhcpPortAsync(string? server, CancellationToken cancellationToken = default)
    {
        await RunAsync(server, [WdsCommands.ShareWithDhcpServer], cancellationToken).ConfigureAwait(false);
        await InvokeReplyAsync(server, RestartWork, SharedServices, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Script complet : le bloc est exécuté ici, ou envoyé au serveur par <c>Invoke-Command</c>.</summary>
    internal static string BuildScript(string? server, string work, IReadOnlyList<string> arguments)
    {
        var list = "@(" + string.Join(", ", arguments.Select(IsoScripts.Literal)) + ")";
        var call = server is null
            ? "& $work $arguments"
            : $"Invoke-Command -ComputerName {IsoScripts.Literal(server)} -ScriptBlock $work -ArgumentList (,$arguments)";
        return string.Join(
            '\n',
            "$ErrorActionPreference = 'Stop'",
            "$ProgressPreference = 'SilentlyContinue'",
            "$WarningPreference = 'SilentlyContinue'",
            "$work = {",
            work,
            "}",
            "$arguments = [string[]]" + list,
            "try { $json = [string](" + call + ") }",
            "catch { $json = @{ failure = [string]$_.Exception.Message } | ConvertTo-Json -Compress }",
            "[Console]::Out.WriteLine('" + Marker + "' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json)))");
    }

    internal static string StatusScript(string? server) => BuildScript(server, StatusWork, []);

    internal static string CommandScript(string? server, IReadOnlyList<string> commands) => BuildScript(server, CommandWork, commands);

    internal static string RoleScript(string? server) => BuildScript(server, RoleWork, []);

    internal static string BlockScript(string? server) => BuildScript(server, BlockWork, []);

    internal static string RestartScript(string? server) => BuildScript(server, RestartWork, SharedServices);

    /// <summary>WDS lâche le port avant que le serveur DHCP le reprenne.</summary>
    private static readonly string[] SharedServices = ["WDSServer", "DHCPServer"];

    private async Task<Reply> InvokeReplyAsync(string? server, string work, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var json = await InvokeAsync(server, work, arguments, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<Reply>(json, ReplyOptions) ?? new Reply { Code = -1 };
        }
        catch (JsonException ex)
        {
            throw new SourceOperationException("Réponse du serveur WDS illisible.", ex.Message, ex);
        }
    }

    private async Task<string> InvokeAsync(string? server, string work, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (!host.IsWindows)
        {
            throw new SourceOperationException("Windows est nécessaire pour joindre un serveur WDS.");
        }

        var name = string.IsNullOrWhiteSpace(server) ? null : server.Trim();
        var where = name ?? "cet ordinateur";
        ProcessResult result;
        try
        {
            result = await runner
                .RunAsync(new ProcessRequest(tools.PowerShellPath, IsoScripts.BuildArguments(BuildScript(name, work, arguments))), cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new SourceOperationException("Lancement de Windows PowerShell impossible.", ex.Message, ex);
        }

        var line = result.StandardOutput.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith(Marker, StringComparison.Ordinal));
        string json;
        try
        {
            json = line is null ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(line[Marker.Length..]));
        }
        catch (FormatException)
        {
            json = string.Empty;
        }

        if (json.Length == 0)
        {
            throw new SourceOperationException($"Aucune réponse de WDS sur {where}.", FirstText(result.StandardError, result.StandardOutput));
        }

        if (FailureOf(json) is { } failure)
        {
            throw new SourceOperationException(name is null ? "Commande WDS impossible sur cet ordinateur." : $"Commande WDS impossible sur {name}.", failure);
        }

        return json;
    }

    private static string? FailureOf(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("failure", out var failure)
                ? failure.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FirstText(params string[] texts) => texts.Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0);

    private static readonly JsonSerializerOptions ReplyOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class Reply
    {
        public int Code { get; set; }

        public string? Output { get; set; }

        public bool Restart { get; set; }
    }
}
