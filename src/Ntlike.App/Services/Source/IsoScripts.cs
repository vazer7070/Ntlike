using System.Text;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Source;

/// <summary>
/// Scripts Windows PowerShell 5.1 qui attachent et éjectent un ISO (<c>Mount-DiskImage</c>, <c>Get-Volume</c>,
/// <c>Dismount-DiskImage</c>). Le résultat est écrit sur une seule ligne ASCII, <see cref="ResultPrefix"/> suivi du JSON
/// (UTF-8) en base64 : il ne dépend ni de la langue de Windows, ni de la page de codes de la console, ni des autres lignes
/// écrites par PowerShell.
/// </summary>
/// <remarks>
/// La logique suit <c>Templates/Media/ExtractIso.ps1</c> du module H (ISO déjà attaché réutilisé, lettre attendue puis
/// attribuée avec <c>mountvol</c> si le montage automatique est désactivé). Les scripts ne contiennent pas de guillemets
/// doubles : ils sont passés en clair à <c>-Command</c>.
/// </remarks>
internal static class IsoScripts
{
    /// <summary>Début de la ligne de résultat.</summary>
    public const string ResultPrefix = "NTLIKE-RESULT:";

    /// <summary>Le fichier ISO n'existe pas (ou n'est pas visible du compte).</summary>
    public const string NotFound = "ntlike:not-found";

    /// <summary>Le volume de l'ISO attaché n'apparaît pas.</summary>
    public const string NoVolume = "ntlike:no-volume";

    /// <summary>Aucune lettre de lecteur n'a pu être attribuée au volume.</summary>
    public const string NoLetter = "ntlike:no-letter";

    private const string Header = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $WarningPreference = 'SilentlyContinue'
        function Write-NtlikeResult($Data) {
            $json = ConvertTo-Json -InputObject $Data -Compress
            [Console]::Out.WriteLine('NTLIKE-RESULT:' + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json)))
        }
        function Get-NtlikeError($Record) {
            @{ status = 'error'; message = [string]$Record.Exception.Message; code = ('0x{0:X8}' -f $Record.Exception.HResult); errorId = [string]$Record.FullyQualifiedErrorId }
        }
        """;

    private const string MountBody = """
        $attachedHere = $false
        $assigned = ''
        try {
            if (-not (Test-Path -LiteralPath $iso -PathType Leaf)) { throw 'ntlike:not-found' }
            $attached = $false
            try { $attached = [bool](Get-DiskImage -ImagePath $iso).Attached } catch { $attached = $false }
            if (-not $attached) {
                Mount-DiskImage -ImagePath $iso -PassThru | Out-Null
                $attachedHere = $true
            }
            $volume = $null
            $letter = ''
            for ($i = 0; $i -lt 40; $i++) {
                $volume = Get-DiskImage -ImagePath $iso | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($volume) {
                    $letter = [string]$volume.DriveLetter
                    if ($letter -match '^[A-Za-z]$') { break }
                    if ($i -ge 10) { break }
                }
                Start-Sleep -Milliseconds 500
            }
            if (-not $volume) { throw 'ntlike:no-volume' }
            if ($letter -notmatch '^[A-Za-z]$') {
                $used = @([System.IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() })
                $letter = 'Z', 'Y', 'X', 'W', 'V', 'U', 'T', 'S', 'R', 'Q', 'P', 'O', 'N', 'M', 'L', 'K', 'J', 'I', 'H', 'G', 'F', 'E', 'D' |
                    Where-Object { $used -notcontains $_ } | Select-Object -First 1
                if (-not $letter -or -not $volume.Path) { throw 'ntlike:no-letter' }
                & (Join-Path $env:SystemRoot 'System32\mountvol.exe') ($letter + ':') $volume.Path | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'ntlike:no-letter' }
                $assigned = $letter
            }
            Write-NtlikeResult @{ status = 'ok'; root = ($letter + ':\'); label = [string]$volume.FileSystemLabel; alreadyAttached = $attached; assignedLetter = $assigned }
        }
        catch {
            $failure = Get-NtlikeError $_
            if ($assigned) { try { & (Join-Path $env:SystemRoot 'System32\mountvol.exe') ($assigned + ':') '/D' | Out-Null } catch { } }
            if ($attachedHere) { try { Dismount-DiskImage -ImagePath $iso | Out-Null } catch { } }
            Write-NtlikeResult $failure
        }
        """;

    private const string DismountBody = """
        try {
            if ($assigned) { try { & (Join-Path $env:SystemRoot 'System32\mountvol.exe') ($assigned + ':') '/D' | Out-Null } catch { } }
            if ($eject -and [bool](Get-DiskImage -ImagePath $iso).Attached) { Dismount-DiskImage -ImagePath $iso | Out-Null }
            Write-NtlikeResult @{ status = 'ok' }
        }
        catch {
            Write-NtlikeResult (Get-NtlikeError $_)
        }
        """;

    /// <summary>Script qui attache l'ISO (s'il ne l'est pas déjà) et renvoie la racine de son volume.</summary>
    public static string Mount(string isoPath) => string.Join('\n', Header, $"$iso = {Literal(isoPath)}", MountBody);

    /// <summary>Script qui retire la lettre attribuée par <see cref="Mount"/> et, si demandé, éjecte l'ISO.</summary>
    public static string Dismount(string isoPath, string? assignedLetter, bool eject) => string.Join(
        '\n',
        Header,
        $"$iso = {Literal(isoPath)}",
        $"$assigned = {Literal(assignedLetter ?? string.Empty)}",
        $"$eject = {(eject ? "$true" : "$false")}",
        DismountBody);

    /// <summary>
    /// Arguments de powershell.exe. Le script est passé en clair : contrairement à <c>-EncodedCommand</c>, il reste lisible
    /// dans les journaux de sécurité et n'éveille pas les soupçons des antivirus ; il fonctionne aussi quand une stratégie
    /// interdit l'exécution de fichiers .ps1.
    /// </summary>
    public static string BuildArguments(string script) =>
        "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -Command " + CommandLine.Quote(script);

    /// <summary>Chaîne littérale PowerShell : apostrophes doublées, y compris les apostrophes typographiques que PowerShell accepte comme délimiteurs.</summary>
    public static string Literal(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var c in value)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                builder.Append(c);
            }

            builder.Append(c);
        }

        return builder.Append('\'').ToString();
    }
}
