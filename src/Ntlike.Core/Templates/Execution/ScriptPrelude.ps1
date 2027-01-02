# ===========================================================================
# Fonctions communes NTLike (Windows PowerShell 5.1)
# Elles reproduisent le comportement de l'exécuteur natif : étapes, blocs
# « finally », portées avec retour arrière, nouvelles tentatives, délais.
# ===========================================================================

$script:NtlUtf8 = New-Object System.Text.UTF8Encoding($false)
$script:NtlUtf8Bom = New-Object System.Text.UTF8Encoding($true)
$script:NtlOutputEncoding = $script:NtlUtf8
$script:NtlLogPath = $null
$script:NtlTempDirectory = $null
$script:NtlSensitiveDirectory = $null
$script:NtlTranscriptStarted = $false
$script:NtlScopes = New-Object System.Collections.ArrayList
$script:NtlLock = $null
$script:NtlResults = New-Object System.Collections.ArrayList
$script:NtlRollbackErrors = New-Object System.Collections.ArrayList
$script:NtlFailedSteps = New-Object System.Collections.ArrayList
$script:NtlSensitiveValues = @{}
$script:NtlStartNumber = 1
$script:NtlAbandonedUntil = 0
$script:NtlRefused = $false
$script:NtlStopped = $false
$script:NtlCompleted = $false
$script:NtlExitCode = 0
$script:NtlStopMessage = $null
$script:NtlResumeStep = $null
$script:NtlWarnings = 0
$script:NtlStepWarnings = 0
$script:NtlRebootRequired = $false
$script:NtlCancelRequested = $false
$script:NtlConsoleCancel = $false
$script:NtlCleanupDepth = 0
$script:NtlCurrentActivity = 'NTLike'
$script:NtlLastProcessOk = $false
$script:NtlLastExitCode = 0
$script:NtlLastOutput = New-Object System.Collections.Generic.List[string]
$script:NtlYesAnswer = $null
$script:NtlFileCounter = 0
$script:NtlRestricted = @{}
$script:NtlRightsNote = $null
$script:NtlLineEnds = [char[]]@([char]13, [char]10)
$script:NtlBlanks = [char[]]@([char]32, [char]9)
$script:NtlRunWatch = [System.Diagnostics.Stopwatch]::StartNew()

# ----- Journal et messages -------------------------------------------------

function Write-NtlLog {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Message,
        [ValidateSet('Info', 'Warning', 'Error', 'Output')][string]$Level = 'Info',
        [switch]$NoConsole
    )
    if (-not $NoConsole) {
        try {
            switch ($Level) {
                'Warning' { Write-Host ('AVERTISSEMENT : ' + $Message) -ForegroundColor Yellow }
                'Error' { Write-Host ('ERREUR : ' + $Message) -ForegroundColor Red }
                'Output' { Write-Host $Message -ForegroundColor DarkGray }
                default { Write-Host $Message }
            }
        }
        catch {
        }
    }
    if ($null -eq $script:NtlLogPath) {
        return
    }
    switch ($Level) {
        'Warning' { $tag = 'AVERT ' }
        'Error' { $tag = 'ERREUR' }
        'Output' { $tag = 'SORTIE' }
        default { $tag = 'INFO  ' }
    }
    try {
        $stamp = [DateTime]::Now.ToString('yyyy-MM-dd HH:mm:ss.fff', [System.Globalization.CultureInfo]::InvariantCulture)
        $builder = New-Object System.Text.StringBuilder
        foreach ($line in ($Message -split "`r`n|`n|`r")) {
            [void]$builder.Append($stamp).Append(' [').Append($tag).Append('] ').Append($line).Append("`r`n")
        }
        [System.IO.File]::AppendAllText($script:NtlLogPath, $builder.ToString(), $script:NtlUtf8Bom)
    }
    catch {
        $script:NtlLogPath = $null
        try {
            Write-Host ('AVERTISSEMENT : journal désactivé (' + $_.Exception.Message + ').') -ForegroundColor Yellow
        }
        catch {
        }
    }
}

function Add-NtlWarning {
    param([Parameter(Mandatory = $true)][string]$Message)
    $script:NtlWarnings++
    $script:NtlStepWarnings++
    Write-NtlLog -Message $Message -Level Warning
}

function Get-NtlErrorText {
    param($ErrorRecord)
    $exception = $ErrorRecord
    if ($ErrorRecord -is [System.Management.Automation.ErrorRecord]) {
        $exception = $ErrorRecord.Exception
    }
    while ($exception -is [System.Management.Automation.MethodInvocationException] -and $null -ne $exception.InnerException) {
        $exception = $exception.InnerException
    }
    if ($exception -is [System.Exception]) {
        return $exception.Message
    }
    return [string]$ErrorRecord
}

function Format-NtlDuration {
    param([TimeSpan]$Duration)
    if ($Duration.TotalSeconds -lt 60) {
        return ($Duration.TotalSeconds.ToString('0.0', [System.Globalization.CultureInfo]::InvariantCulture).Replace('.', ',') + ' s')
    }
    if ($Duration.TotalHours -ge 1) {
        return ([string][int][Math]::Floor($Duration.TotalHours) + ' h ' + $Duration.Minutes.ToString('00') + ' min')
    }
    return ([string][int][Math]::Floor($Duration.TotalMinutes) + ' min ' + $Duration.Seconds.ToString('00') + ' s')
}

function Format-NtlExitCode {
    param([int]$Code)
    if ($Code -lt 0 -or $Code -gt 65535) {
        return ('0x' + $Code.ToString('X8') + ' (' + $Code + ')')
    }
    return [string]$Code
}

function Format-NtlCount {
    param([int]$Count, [string]$Singular, [string]$Plural)
    if ($Count -le 1) {
        return ([string]$Count + ' ' + $Singular)
    }
    return ([string]$Count + ' ' + $Plural)
}

# ----- Annulation (Ctrl+C) -------------------------------------------------
# Dans une console, Ctrl+C est lu comme une touche : l'action en cours est
# arrêtée, le bloc « finally » de l'étape et les retours arrière s'exécutent.

function Enable-NtlConsoleCancel {
    try {
        if (-not [Console]::IsInputRedirected) {
            [Console]::TreatControlCAsInput = $true
            $script:NtlConsoleCancel = $true
        }
    }
    catch {
        $script:NtlConsoleCancel = $false
    }
}

function Disable-NtlConsoleCancel {
    if ($script:NtlConsoleCancel) {
        try {
            [Console]::TreatControlCAsInput = $false
        }
        catch {
        }
        $script:NtlConsoleCancel = $false
    }
}

function Test-NtlCancel {
    param([switch]$NoThrow)
    if ($script:NtlConsoleCancel -and -not $script:NtlCancelRequested) {
        try {
            while ([Console]::KeyAvailable) {
                $key = [Console]::ReadKey($true)
                if ($key.Key -eq [ConsoleKey]::C -and ($key.Modifiers -band [ConsoleModifiers]::Control)) {
                    $script:NtlCancelRequested = $true
                    Write-NtlLog -Message 'Annulation demandée (Ctrl+C) : arrêt de l''action en cours, puis retour arrière.' -Level Warning
                }
            }
        }
        catch {
            $script:NtlConsoleCancel = $false
        }
    }
    if ($script:NtlCancelRequested -and $script:NtlCleanupDepth -eq 0 -and -not $NoThrow) {
        throw (New-Object System.OperationCanceledException('Annulation demandée (Ctrl+C).'))
    }
}

function Wait-NtlDelay {
    param([int]$Seconds)
    $deadline = [DateTime]::UtcNow.AddSeconds([Math]::Max(0, $Seconds))
    while ([DateTime]::UtcNow -lt $deadline) {
        Test-NtlCancel
        Start-Sleep -Milliseconds 200
    }
}

# ----- Processus -----------------------------------------------------------

function Get-NtlOutputEncoding {
    $onWindows = [System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT
    if (-not $onWindows) {
        return $script:NtlUtf8
    }
    $codePage = 0
    try {
        $value = Get-ItemProperty -LiteralPath 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Nls\CodePage' -Name 'OEMCP' -ErrorAction Stop
        $codePage = [int]$value.OEMCP
    }
    catch {
        $codePage = 0
    }
    if ($codePage -le 0) {
        try {
            $codePage = [System.Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage
        }
        catch {
            $codePage = 0
        }
    }
    if ($codePage -le 0 -or $codePage -eq 65001) {
        return $script:NtlUtf8
    }
    try {
        return [System.Text.Encoding]::GetEncoding($codePage)
    }
    catch {
        return $script:NtlUtf8
    }
}

# Argument entre guillemets selon les règles de CommandLineToArgvW (MSVCRT).
function ConvertTo-NtlArgument {
    param([AllowEmptyString()][string]$Value)
    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append([char]34)
    $backslashes = 0
    foreach ($c in $Value.ToCharArray()) {
        if ($c -eq [char]92) {
            $backslashes++
            continue
        }
        if ($c -eq [char]34) {
            [void]$builder.Append([char]92, $backslashes * 2 + 1)
            [void]$builder.Append([char]34)
        }
        else {
            [void]$builder.Append([char]92, $backslashes)
            [void]$builder.Append($c)
        }
        $backslashes = 0
    }
    [void]$builder.Append([char]92, $backslashes * 2)
    [void]$builder.Append([char]34)
    return $builder.ToString()
}

function Format-NtlCommandLine {
    param([string]$FileName, [AllowEmptyString()][string]$Arguments)
    $program = $FileName
    if ($program.Length -eq 0 -or $program.IndexOfAny([char[]]@(' ', "`t", '"')) -ge 0) {
        $program = ConvertTo-NtlArgument -Value $FileName
    }
    if ([string]::IsNullOrEmpty($Arguments)) {
        return $program
    }
    return ($program + ' ' + $Arguments)
}

function Stop-NtlProcessTree {
    param([System.Diagnostics.Process]$Process)
    try {
        if ($Process.HasExited) {
            return
        }
    }
    catch {
        return
    }
    if ([System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT) {
        try {
            $kill = New-Object System.Diagnostics.ProcessStartInfo
            $kill.FileName = 'taskkill.exe'
            $kill.Arguments = '/PID ' + $Process.Id + ' /T /F'
            $kill.UseShellExecute = $false
            $kill.CreateNoWindow = $true
            $kill.RedirectStandardOutput = $true
            $kill.RedirectStandardError = $true
            $killer = [System.Diagnostics.Process]::Start($kill)
            [void]$killer.WaitForExit(15000)
            $killer.Dispose()
        }
        catch {
        }
    }
    try {
        if (-not $Process.HasExited) {
            try {
                $Process.Kill($true)
            }
            catch {
                $Process.Kill()
            }
        }
    }
    catch {
    }
}

function Receive-NtlProcessLine {
    param([AllowEmptyString()][string]$Line, [hashtable]$Run, [string]$OutputKind, [switch]$PowerShell, [switch]$Quiet)
    $Run['Lines'].Add($Line)
    if ($OutputKind -eq 'Dism') {
        $progress = [regex]::Match($Line, '^\s*\[[=\s]*(\d{1,3}(?:[.,]\d+)?)\s*%[=\s]*\]\s*$')
        if ($progress.Success) {
            $percent = [Math]::Min(100.0, [double]::Parse($progress.Groups[1].Value.Replace(',', '.'), [System.Globalization.CultureInfo]::InvariantCulture))
            try {
                Write-Progress -Activity $script:NtlCurrentActivity -Status ($percent.ToString('0.0', [System.Globalization.CultureInfo]::InvariantCulture) + ' %') -PercentComplete ([int]$percent)
            }
            catch {
            }
            return
        }
        $dismError = [regex]::Match($Line, '^\s*(?:Error|Erreur)\s*:\s*(0x[0-9a-fA-F]{1,8}|-?\d+)\b')
        if ($dismError.Success) {
            $Run['DismError'] = $dismError.Groups[1].Value
        }
    }
    if ([string]::IsNullOrWhiteSpace($Line)) {
        return
    }
    $text = $Line.TrimEnd()
    if ($text.StartsWith('AVERTISSEMENT : ', [System.StringComparison]::Ordinal)) {
        Add-NtlWarning -Message $text.Substring(16)
        return
    }
    if ($PowerShell -and $text.StartsWith('WARNING: ', [System.StringComparison]::Ordinal)) {
        Add-NtlWarning -Message $text.Substring(9)
        return
    }
    $Run['Tail'].Add($text)
    if ($Run['Tail'].Count -gt 3) {
        $Run['Tail'].RemoveAt(0)
    }
    if (-not $Quiet) {
        Write-NtlLog -Message ('    ' + $text) -Level Output
    }
}

# Flux de sortie d'un processus, lu par blocs ; une lecture est lancée d'avance.
function New-NtlOutputStream {
    param($Reader, [string]$OutputKind)
    $buffer = New-Object char[] 4096
    return @{
        Reader = $Reader
        Buffer = $buffer
        Task = $Reader.ReadAsync($buffer, 0, $buffer.Length)
        ProgressBars = ($OutputKind -eq 'Dism')
        Line = ''
        CarriageReturn = $false
        CarriageReturnOnEmptyLine = $false
        AlreadyEmitted = $false
        AfterProgressBar = $false
    }
}

# Lignes complètes d'un bloc de sortie, comme l'exécuteur natif : fin de ligne LF,
# CRLF ou CR seul ; pas de ligne vide pour CR CR LF ni pour un CR en début de ligne ;
# une barre de progression de dism.exe est rendue dès qu'elle est complète, et le
# message qui la suit sur la même ligne forme la ligne suivante.
function Split-NtlOutput {
    param([hashtable]$Stream, [AllowEmptyString()][string]$Text)
    $lines = New-Object System.Collections.Generic.List[string]
    $position = 0
    while ($position -lt $Text.Length) {
        $end = $Text.IndexOfAny($script:NtlLineEnds, $position)
        if ($end -ne $position) {
            if ($end -lt 0) {
                $end = $Text.Length
            }
            $part = $Text.Substring($position, $end - $position)
            $position = $end
            $Stream['CarriageReturn'] = $false
            if ($Stream['AfterProgressBar']) {
                $part = $part.TrimStart($script:NtlBlanks)
                if ($part.Length -eq 0) {
                    continue
                }
            }
            $Stream['Line'] += $part
            $Stream['AlreadyEmitted'] = $false
            $Stream['AfterProgressBar'] = $false
            if ($Stream['ProgressBars'] -and $part.Contains(']')) {
                # Plusieurs barres complètes peuvent se suivre sans fin de ligne dans un même bloc.
                while (($bar = [regex]::Match($Stream['Line'], '^\s*\[[=\s]*\d{1,3}(?:[.,]\d+)?\s*%[=\s]*\]')).Success) {
                    $lines.Add($bar.Value)
                    $Stream['Line'] = $Stream['Line'].Substring($bar.Length).TrimStart($script:NtlBlanks)
                    $Stream['AlreadyEmitted'] = $Stream['Line'].Length -eq 0
                    $Stream['AfterProgressBar'] = $Stream['AlreadyEmitted']
                }
            }
            continue
        }
        $position++
        if ($Text[$end] -eq [char]13) {
            if ($Stream['Line'].Length -gt 0) {
                $lines.Add($Stream['Line'])
                $Stream['Line'] = ''
                $Stream['AlreadyEmitted'] = $true
                $Stream['CarriageReturnOnEmptyLine'] = $false
            }
            else {
                $Stream['CarriageReturnOnEmptyLine'] = -not $Stream['AlreadyEmitted']
            }
            $Stream['CarriageReturn'] = $true
        }
        else {
            if ($Stream['CarriageReturn']) {
                if ($Stream['CarriageReturnOnEmptyLine']) {
                    $lines.Add('')
                }
            }
            elseif ($Stream['Line'].Length -gt 0 -or -not $Stream['AlreadyEmitted']) {
                $lines.Add($Stream['Line'])
                $Stream['Line'] = ''
            }
            $Stream['CarriageReturn'] = $false
            $Stream['AlreadyEmitted'] = $false
        }
        $Stream['AfterProgressBar'] = $false
    }
    return ,$lines
}

# Lance un processus sans interpréteur de commandes : arguments transmis tels
# quels, sorties lues au fil de l'eau, arrêt de l'arborescence au délai maximal.
function Start-NtlProcessCore {
    param(
        [string]$FileName,
        [AllowEmptyString()][string]$Arguments,
        [string]$WorkingDirectory,
        [int]$TimeoutSeconds,
        [string]$OutputKind,
        [switch]$Quiet
    )
    $run = @{
        ExitCode = -1
        TimedOut = $false
        Cancelled = $false
        StartError = $null
        DismError = $null
        Lines = (New-Object System.Collections.Generic.List[string])
        Tail = (New-Object System.Collections.Generic.List[string])
        Duration = [TimeSpan]::Zero
    }
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $FileName
    $info.Arguments = $Arguments
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $script:NtlOutputEncoding
    $info.StandardErrorEncoding = $script:NtlOutputEncoding
    if ($WorkingDirectory) {
        $info.WorkingDirectory = $WorkingDirectory
    }
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $started = $false
    try {
        try {
            [void]$process.Start()
            $started = $true
        }
        catch {
            $run['StartError'] = Get-NtlErrorText $_
            return $run
        }
        try {
            $process.StandardInput.Close()
        }
        catch {
        }
        $streams = @(
            (New-NtlOutputStream -Reader $process.StandardOutput -OutputKind $OutputKind),
            (New-NtlOutputStream -Reader $process.StandardError -OutputKind $OutputKind)
        )
        $deadline = $null
        if ($TimeoutSeconds -gt 0) {
            $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        }
        $exitedAt = $null
        $nextCheck = [DateTime]::UtcNow.AddMilliseconds(200)
        while ($true) {
            $pending = @($streams | Where-Object { $null -ne $_['Task'] })
            if ($pending.Count -eq 0) {
                break
            }
            $tasks = [System.Threading.Tasks.Task[]]@($pending | ForEach-Object { $_['Task'] })
            $index = [System.Threading.Tasks.Task]::WaitAny($tasks, 200)
            if ($index -ge 0) {
                $stream = $pending[$index]
                $count = $stream['Task'].Result
                if ($count -gt 0) {
                    $lines = Split-NtlOutput -Stream $stream -Text (New-Object string($stream['Buffer'], 0, $count))
                    $stream['Task'] = $stream['Reader'].ReadAsync($stream['Buffer'], 0, $stream['Buffer'].Length)
                }
                else {
                    # Fin du flux : dernière ligne sans fin de ligne.
                    $lines = @($stream['Line'] | Where-Object { $_.Length -gt 0 })
                    $stream['Task'] = $null
                }
                foreach ($line in $lines) {
                    Receive-NtlProcessLine -Line $line -Run $run -OutputKind $OutputKind -PowerShell:($FileName -eq $script:NtlPowerShell) -Quiet:$Quiet
                }
                # Un programme bavard ne doit empêcher ni l'annulation ni le délai maximal.
                if ([DateTime]::UtcNow -lt $nextCheck) {
                    continue
                }
            }
            $nextCheck = [DateTime]::UtcNow.AddMilliseconds(200)
            Test-NtlCancel -NoThrow
            if ($script:NtlCancelRequested -and $script:NtlCleanupDepth -eq 0) {
                $run['Cancelled'] = $true
                Stop-NtlProcessTree -Process $process
                break
            }
            if ($null -ne $deadline -and [DateTime]::UtcNow -gt $deadline) {
                $run['TimedOut'] = $true
                Stop-NtlProcessTree -Process $process
                break
            }
            if ($process.HasExited) {
                # Un processus descendant peut garder les sorties ouvertes.
                if ($null -eq $exitedAt) {
                    $exitedAt = [DateTime]::UtcNow
                }
                elseif (([DateTime]::UtcNow - $exitedAt).TotalSeconds -gt 10) {
                    break
                }
            }
        }
        if (-not $process.WaitForExit(30000)) {
            Stop-NtlProcessTree -Process $process
            [void]$process.WaitForExit(5000)
        }
        if ($process.HasExited -and -not $run['TimedOut'] -and -not $run['Cancelled']) {
            $run['ExitCode'] = $process.ExitCode
        }
    }
    finally {
        $watch.Stop()
        $run['Duration'] = $watch.Elapsed
        if ($started) {
            try {
                if (-not $process.HasExited) {
                    Stop-NtlProcessTree -Process $process
                }
            }
            catch {
            }
        }
        $process.Dispose()
    }
    return $run
}

# Pilotes que DISM refuse : un avertissement chacun, et vrai s'il a traité tous
# les autres. Une réponse interrompue reste un échec.
function Test-NtlRefusedDrivers {
    param([hashtable]$Run)
    $drivers = @($Run['Lines'] | ForEach-Object { [regex]::Match($_.Trim(), '^Installing (\d{1,6}) of (\d{1,6}) - (.+?\.inf)\s*:\s*(.+)$', 'IgnoreCase') } | Where-Object { $_.Success })
    $refused = @($drivers | Where-Object { $_.Groups[4].Value -notmatch 'successfully installed' })
    if ($refused.Count -eq 0 -or $drivers.Count -ne [int]$drivers[0].Groups[2].Value) {
        return $false
    }
    $code = ''
    if ($refused.Count -eq 1 -and $null -ne $Run['DismError']) {
        $code = ' (' + $Run['DismError'] + ')'
    }
    foreach ($driver in $refused) {
        Add-NtlWarning -Message ('Pilote refusé par DISM : ' + $driver.Groups[3].Value + $code)
    }
    return $true
}

# Exécute un programme ; résultat dans $script:NtlLastProcessOk (faux si
# l'échec est toléré), sortie dans $script:NtlLastOutput. Lève une exception
# en cas d'échec non toléré.
function Invoke-NtlProcess {
    param(
        [Parameter(Mandatory = $true)][string]$FileName,
        [AllowEmptyString()][string]$Arguments = '',
        [string]$Display,
        [string]$Description,
        [int[]]$SuccessExitCodes = @(0),
        [int]$Retries = 0,
        [int]$RetryDelaySeconds = 2,
        [int]$TimeoutSeconds = 0,
        [ValidateSet('Plain', 'Dism')][string]$OutputKind = 'Plain',
        [string]$WorkingDirectory,
        [switch]$AllowFailure,
        [switch]$Quiet
    )
    if (-not $Display) {
        $Display = Format-NtlCommandLine -FileName $FileName -Arguments $Arguments
    }
    if (-not $Description) {
        $Description = 'Exécuter ' + $FileName
    }
    if (@($SuccessExitCodes).Count -eq 0) {
        $SuccessExitCodes = @(0)
    }
    $attempts = 1 + [Math]::Max(0, $Retries)
    $failure = ''
    $script:NtlLastProcessOk = $false
    for ($attempt = 1; $attempt -le $attempts; $attempt++) {
        Test-NtlCancel
        Write-NtlLog -Message ('> ' + $Display) -NoConsole:$Quiet
        $script:NtlCurrentActivity = $Description
        $run = Start-NtlProcessCore -FileName $FileName -Arguments $Arguments -WorkingDirectory $WorkingDirectory -TimeoutSeconds $TimeoutSeconds -OutputKind $OutputKind -Quiet:$Quiet
        if ($OutputKind -eq 'Dism') {
            try {
                Write-Progress -Activity $Description -Completed
            }
            catch {
            }
        }
        $script:NtlLastExitCode = $run['ExitCode']
        $script:NtlLastDismError = $run['DismError']
        $script:NtlLastOutput = $run['Lines']
        if ($run['Cancelled']) {
            throw (New-Object System.OperationCanceledException('Annulation demandée (Ctrl+C) : processus arrêté.'))
        }
        if ($null -ne $run['StartError']) {
            $failure = $run['StartError']
        }
        elseif ($run['TimedOut']) {
            $failure = 'délai maximal dépassé (' + $TimeoutSeconds + ' s) : processus arrêté'
        }
        elseif ($SuccessExitCodes -contains $run['ExitCode']) {
            if (@(3010, 1641) -contains $run['ExitCode']) {
                $script:NtlRebootRequired = $true
                Write-NtlLog -Message ('Code ' + $run['ExitCode'] + ' : un redémarrage est requis pour finaliser l''opération.')
            }
            Write-NtlLog -Message ('Terminé : code ' + $run['ExitCode'] + ' en ' + (Format-NtlDuration -Duration $run['Duration']) + '.') -NoConsole
            $script:NtlLastProcessOk = $true
            return
        }
        elseif ($OutputKind -eq 'Dism' -and (Test-NtlRefusedDrivers -Run $run)) {
            $script:NtlLastProcessOk = $true
            return
        }
        else {
            $failure = 'code de sortie ' + (Format-NtlExitCode -Code $run['ExitCode'])
            $dismError = $run['DismError']
            if ($null -ne $dismError) {
                $hex = '0x' + $run['ExitCode'].ToString('x8')
                $short = '0x' + $run['ExitCode'].ToString('x')
                if ($dismError -ne $hex -and $dismError -ne $short) {
                    $failure += ' (erreur DISM ' + $dismError + ')'
                }
            }
            if ($run['Tail'].Count -gt 0) {
                $failure += ' ; dernières lignes : ' + (($run['Tail'] | ForEach-Object { $_.Trim() }) -join ' | ')
            }
        }
        if ($attempt -lt $attempts) {
            Write-NtlLog -Message ('Échec (' + $failure + ') : nouvelle tentative ' + ($attempt + 1) + '/' + $attempts + ' dans ' + $RetryDelaySeconds + ' s.')
            Wait-NtlDelay -Seconds $RetryDelaySeconds
        }
    }
    $message = $Description + ' : ' + $failure
    if ($attempts -gt 1) {
        $message += ' (après ' + $attempts + ' tentatives)'
    }
    if ($AllowFailure) {
        Add-NtlWarning -Message ($message + ' — échec toléré.')
        return
    }
    throw $message
}

# Opération que NTLike réalise lui-même (API de FOG, SSH…) : ntlike.exe, avec le preset du plan.
function Invoke-NtlHosted {
    param(
        [Parameter(Mandatory = $true)][string]$Command,
        [string]$Description,
        [switch]$NoConfirmation,
        [switch]$AllowFailure
    )
    $program = $script:NtlNtlike
    if (-not $program) {
        $program = [System.IO.Path]::Combine($PSScriptRoot, 'ntlike.exe')
        if (-not [System.IO.File]::Exists($program)) {
            $found = @(Get-Command -Name 'ntlike.exe' -CommandType Application -ErrorAction SilentlyContinue)
            if ($found.Count -eq 0) {
                if ($AllowFailure) {
                    Add-NtlWarning -Message ($Description + ' : ntlike.exe introuvable (paramètre -NtlikePath).')
                    return
                }

                throw ($Description + ' : ntlike.exe introuvable (paramètre -NtlikePath).')
            }
            $program = $found[0].Path
        }
    }
    if (-not $script:NtlPreset) {
        if ($AllowFailure) {
            Add-NtlWarning -Message ($Description + ' : fichier de preset manquant (paramètre -PresetPath).')
            return
        }

        throw ($Description + ' : fichier de preset manquant (paramètre -PresetPath).')
    }
    $arguments = $Command + ' ' + (ConvertTo-NtlArgument -Value $script:NtlPreset) + ' --workspace ' + (ConvertTo-NtlArgument -Value $script:NtlWorkspace)
    if (-not $NoConfirmation) {
        $arguments += ' --yes'
    }
    Invoke-NtlProcess -FileName $program -Arguments $arguments -Description $Description -AllowFailure:$AllowFailure
}

# Crée un dossier ; celui de l'espace de travail qui le contient est d'abord réservé aux administrateurs, une fois par
# exécution. Le dossier des montages l'est sans son contenu : les droits d'une image montée font partie de l'image.
function New-NtlRestrictedDirectory {
    param([string]$Path)
    if ([System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT) {
        try {
            $folder = $script:NtlWorkFolders | Where-Object { Test-NtlSameOrUnder -Path $Path -Root $_ } | Select-Object -First 1
            if ($folder -and -not $script:NtlRestricted.ContainsKey($folder)) {
                $script:NtlRestricted[$folder] = $true
                if ($null -eq ('Ntlike.Core.Execution.FolderRights' -as [type])) {
                    Add-Type -TypeDefinition $script:NtlFolderRightsSource -IgnoreWarnings
                }
                $note = [Ntlike.Core.Execution.FolderRights]::Restrict($folder, ($folder -ne $script:NtlMountDirectory))
                if ($note) {
                    throw $note
                }
            }
        }
        catch {
            # Une seule ligne : la même réserve vaut souvent pour tous les dossiers (disque sans droits).
            if (-not $script:NtlRightsNote) {
                $script:NtlRightsNote = Get-NtlErrorText $_
            }
        }
    }
    [void][System.IO.Directory]::CreateDirectory($Path)
}

# Dossiers de l'espace de travail laissés par une exécution précédente.
function Protect-NtlWorkspace {
    foreach ($folder in $script:NtlWorkFolders) {
        if ([System.IO.Directory]::Exists($folder)) {
            New-NtlRestrictedDirectory -Path $folder
        }
    }
    if ($script:NtlRightsNote) {
        Write-NtlLog -Message $script:NtlRightsNote -Level Warning -NoConsole
    }
}

function New-NtlTemporaryPath {
    param([string]$Prefix, [string]$Extension)
    New-NtlRestrictedDirectory -Path $script:NtlTempDirectory
    $script:NtlFileCounter++
    $name = ($Prefix -replace '[^A-Za-z0-9._-]', '_').Trim('.')
    if (-not $name) {
        $name = 'ntlike'
    }
    return [System.IO.Path]::Combine($script:NtlTempDirectory, $name + '-' + $script:NtlFileCounter + $Extension)
}

# Écrit un fichier neuf et le tient, lisible mais non modifiable ni remplaçable, jusqu'à Dispose : c'est lui que lira le
# programme lancé ensuite.
function Open-NtlHeldFile {
    param([string]$Path, [AllowEmptyString()][string]$Text)
    [byte[]]$bytes = $script:NtlUtf8Bom.GetPreamble() + $script:NtlUtf8Bom.GetBytes($Text)
    [System.IO.File]::Delete($Path)
    $writer = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try {
        $writer.Write($bytes, 0, $bytes.Length)
    }
    finally {
        $writer.Dispose()
    }
    $held = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    $copy = New-Object System.IO.MemoryStream
    $held.CopyTo($copy)
    if ([System.Convert]::ToBase64String($copy.ToArray()) -cne [System.Convert]::ToBase64String($bytes)) {
        $held.Dispose()
        throw ('Fichier modifié par un autre programme : ' + $Path)
    }
    return $held
}

# Script PowerShell d'une étape : écrit dans un fichier temporaire (UTF-8 avec
# BOM) puis exécuté dans un processus powershell.exe distinct, comme le fait
# l'exécuteur natif (exit, variables et préférences isolés). -NewLine rétablit
# les fins de ligne d'origine du texte transmis par ici-chaîne. -OutputKind Dism :
# progression et lignes « Error: 0x... » de dism.exe lues dans la sortie du script.
# NtlScriptOpen et NtlScriptClose : avertissements du script sur une ligne chacun.
function Invoke-NtlPowerShellScript {
    param(
        [Parameter(Mandatory = $true)][string]$StepId,
        [AllowEmptyString()][string]$Text = '',
        [string]$Base64,
        [ValidateSet('CRLF', 'LF')][string]$NewLine = 'CRLF',
        [string]$Description = 'Exécuter un script PowerShell',
        [int]$TimeoutSeconds = 0,
        [ValidateSet('Plain', 'Dism')][string]$OutputKind = 'Plain',
        [switch]$AllowFailure
    )
    if ($Base64) {
        $Text = $script:NtlUtf8.GetString([System.Convert]::FromBase64String(($Base64 -replace '\s', '')))
    }
    elseif ($NewLine -eq 'LF') {
        $Text = $Text -replace "`r`n", "`n"
    }
    else {
        $Text = $Text -replace "`r?`n", "`r`n"
    }
    $lineEnd = if ($Text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $path = New-NtlTemporaryPath -Prefix $StepId -Extension '.ps1'
    $held = Open-NtlHeldFile -Path $path -Text ($script:NtlScriptOpen + $Text + $lineEnd + $script:NtlScriptClose)
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ' + (ConvertTo-NtlArgument -Value $path)
    $script:NtlLastProcessOk = $false
    try {
        Invoke-NtlProcess -FileName $script:NtlPowerShell -Arguments $arguments -Description $Description -SuccessExitCodes @(0, 3010) -TimeoutSeconds $TimeoutSeconds -OutputKind $OutputKind -AllowFailure:$AllowFailure
    }
    finally {
        $held.Dispose()
        if ($script:NtlLastProcessOk) {
            try {
                [System.IO.File]::Delete($path)
            }
            catch {
            }
        }
        else {
            Write-NtlLog -Message ('Script conservé : ' + $path) -NoConsole
        }
    }
}

# ----- Fichiers ------------------------------------------------------------

function Get-NtlEncoding {
    param([string]$Name)
    switch ($Name) {
        'Utf8Bom' { return (New-Object System.Text.UTF8Encoding($true, $true)) }
        'Utf16LeBom' { return (New-Object System.Text.UnicodeEncoding($false, $true, $true)) }
        'Ascii' { return (New-Object System.Text.ASCIIEncoding) }
        default { return (New-Object System.Text.UTF8Encoding($false, $true)) }
    }
}

function ConvertTo-NtlBytes {
    param([AllowEmptyString()][string]$Text, [string]$Encoding, [string]$Path)
    if ($Encoding -eq 'Ascii' -and $Text -match '[^\x00-\x7F]') {
        throw ('Le contenu destiné à « ' + $Path + ' » contient des caractères non ASCII : l''encodage ASCII est impossible.')
    }
    $codec = Get-NtlEncoding -Name $Encoding
    $preamble = $codec.GetPreamble()
    $body = $codec.GetBytes($Text)
    $bytes = New-Object byte[] ($preamble.Length + $body.Length)
    [System.Array]::Copy($preamble, 0, $bytes, 0, $preamble.Length)
    [System.Array]::Copy($body, 0, $bytes, $preamble.Length, $body.Length)
    return ,$bytes
}

function Clear-NtlReadOnly {
    param([string]$Path)
    try {
        $attributes = [System.IO.File]::GetAttributes($Path)
        if (($attributes -band [System.IO.FileAttributes]::ReadOnly) -ne 0) {
            [System.IO.File]::SetAttributes($Path, ($attributes -bxor [System.IO.FileAttributes]::ReadOnly))
        }
    }
    catch {
    }
}

# Lien symbolique ou jonction. L'attribut « point d'analyse » ne suffit pas : dans une image montée
# par DISM, les éléments que personne n'a encore ouverts le portent aussi.
function Test-NtlLink {
    param([string]$Path)
    try {
        if (([System.IO.File]::GetAttributes($Path) -band [System.IO.FileAttributes]::ReparsePoint) -eq 0) {
            return $false
        }
        return (@('SymbolicLink', 'Junction') -contains (Get-Item -LiteralPath $Path -Force).LinkType)
    }
    catch {
        return $false
    }
}

function Write-NtlBytes {
    param([string]$Path, [byte[]]$Bytes, [switch]$NoOverwrite, [string]$Detail)
    if ($NoOverwrite -and [System.IO.File]::Exists($Path)) {
        Write-NtlLog -Message ('Fichier existant conservé : ' + $Path)
        return
    }
    $parent = [System.IO.Path]::GetDirectoryName($Path)
    if ($parent) {
        New-NtlRestrictedDirectory -Path $parent
    }
    if ([System.IO.File]::Exists($Path)) {
        Clear-NtlReadOnly -Path $Path
    }
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
    Write-NtlLog -Message ('Fichier écrit : ' + $Path + ' (' + $Detail + ').') -NoConsole
}

# Texte d'un fichier : les fins de ligne du script (ici-chaîne) sont ramenées
# à celles du fichier d'origine avant l'encodage.
function Write-NtlTextFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [AllowEmptyString()][string]$Text = '',
        [ValidateSet('Utf8', 'Utf8Bom', 'Utf16LeBom', 'Ascii')][string]$Encoding = 'Utf8',
        [ValidateSet('CRLF', 'LF', 'None')][string]$NewLine = 'None',
        [switch]$NoOverwrite
    )
    if ($NewLine -eq 'CRLF') {
        $Text = $Text -replace "`r?`n", "`r`n"
    }
    elseif ($NewLine -eq 'LF') {
        $Text = $Text -replace "`r`n", "`n"
    }
    $bytes = ConvertTo-NtlBytes -Text $Text -Encoding $Encoding -Path $Path
    Write-NtlBytes -Path $Path -Bytes $bytes -NoOverwrite:$NoOverwrite -Detail ($Encoding + ', ' + $Text.Length + ' caractères')
}

# Contenu exact (octets, BOM compris) encodé en Base64.
function Write-NtlBase64File {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [AllowEmptyString()][string]$Base64 = '',
        [switch]$NoOverwrite,
        [switch]$Sensitive
    )
    $bytes = [System.Convert]::FromBase64String(($Base64 -replace '\s', ''))
    $detail = [string]$bytes.Length + ' octets'
    if ($Sensitive) {
        $detail = 'contenu sensible non journalisé'
    }
    Write-NtlBytes -Path $Path -Bytes $bytes -NoOverwrite:$NoOverwrite -Detail $detail
}

function ConvertFrom-NtlSecureString {
    param([System.Security.SecureString]$Value)
    $pointer = [System.Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($Value)
    try {
        return [System.Runtime.InteropServices.Marshal]::PtrToStringUni($pointer)
    }
    finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($pointer)
    }
}

# Contenu sensible absent du script : paramètre SecureString, fichier du
# dossier -SensitiveContentDirectory, ou saisie masquée au démarrage.
function Resolve-NtlSensitiveContent {
    foreach ($item in $script:NtlSensitiveItems) {
        if ($item['Step'] -lt $script:NtlStartNumber -and -not $item['Always']) {
            continue
        }
        $name = $item['Name']
        if ($null -ne $item['Value']) {
            $script:NtlSensitiveValues[$name] = ConvertFrom-NtlSecureString -Value $item['Value']
            continue
        }
        if ($null -ne $script:NtlSensitiveDirectory) {
            $file = [System.IO.Path]::Combine($script:NtlSensitiveDirectory, $item['FileName'])
            if (-not [System.IO.File]::Exists($file)) {
                throw ('Contenu sensible introuvable : ' + $file + ' (destiné à ' + $item['Path'] + ', paramètre -' + $name + ').')
            }
            $script:NtlSensitiveValues[$name] = [System.IO.File]::ReadAllText($file)
            continue
        }
        try {
            $secure = Read-Host -AsSecureString -Prompt ('Contenu sensible de ' + $item['Path'] + ' (-' + $name + ')')
        }
        catch {
            throw ('Contenu sensible requis pour ' + $item['Path'] + ' : indiquer -' + $name + ' ou -SensitiveContentDirectory (saisie impossible : ' + (Get-NtlErrorText $_) + ').')
        }
        $script:NtlSensitiveValues[$name] = ConvertFrom-NtlSecureString -Value $secure
    }
}

function Write-NtlSensitiveFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Name,
        [ValidateSet('Utf8', 'Utf8Bom', 'Utf16LeBom', 'Ascii')][string]$Encoding = 'Utf8',
        [switch]$NoOverwrite
    )
    if (-not $script:NtlSensitiveValues.ContainsKey($Name)) {
        throw ('Contenu sensible non fourni pour ' + $Path + ' (-' + $Name + ').')
    }
    $bytes = ConvertTo-NtlBytes -Text $script:NtlSensitiveValues[$Name] -Encoding $Encoding -Path $Path
    Write-NtlBytes -Path $Path -Bytes $bytes -NoOverwrite:$NoOverwrite -Detail ($Encoding + ', contenu sensible non journalisé')
}

function New-NtlDirectory {
    param([Parameter(Mandatory = $true)][string]$Path)
    New-NtlRestrictedDirectory -Path $Path
    Write-NtlLog -Message ('Dossier créé : ' + $Path) -NoConsole
}

function Test-NtlSameOrUnder {
    param([string]$Path, [string]$Root)
    $comparison = [System.StringComparison]::Ordinal
    if ([System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT) {
        $comparison = [System.StringComparison]::OrdinalIgnoreCase
    }
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd([char[]]@([char]92, [char]47))
    $base = [System.IO.Path]::GetFullPath($Root).TrimEnd([char[]]@([char]92, [char]47))
    if ($full.Equals($base, $comparison)) {
        return $true
    }
    return ($full.StartsWith($base + [System.IO.Path]::DirectorySeparatorChar, $comparison) -or $full.StartsWith($base + [System.IO.Path]::AltDirectorySeparatorChar, $comparison))
}

function Copy-NtlDirectory {
    param([string]$Source, [string]$Destination, [bool]$Recurse, [bool]$Overwrite)
    [void][System.IO.Directory]::CreateDirectory($Destination)
    foreach ($file in [System.IO.Directory]::GetFiles($Source)) {
        $target = [System.IO.Path]::Combine($Destination, [System.IO.Path]::GetFileName($file))
        if ([System.IO.File]::Exists($target)) {
            if (-not $Overwrite) {
                continue
            }
            Clear-NtlReadOnly -Path $target
        }
        [System.IO.File]::Copy($file, $target, $true)
    }
    if ($Recurse) {
        foreach ($directory in [System.IO.Directory]::GetDirectories($Source)) {
            $name = [System.IO.Path]::GetFileName($directory)
            # Windows tient ces deux dossiers à la racine de chaque volume ; le premier est réservé au système.
            if ((Test-NtlLink -Path $directory) -or (@('System Volume Information', '$RECYCLE.BIN') -contains $name)) {
                continue
            }
            Copy-NtlDirectory -Source $directory -Destination ([System.IO.Path]::Combine($Destination, $name)) -Recurse $Recurse -Overwrite $Overwrite
        }
    }
}

function Copy-NtlItem {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination,
        [bool]$Recurse = $true,
        [bool]$Overwrite = $true,
        [switch]$IntoExistingFolder,
        [switch]$Sensitive
    )
    if ([System.IO.File]::Exists($Source)) {
        if ($IntoExistingFolder -and [System.IO.Directory]::Exists($Destination)) {
            $Destination = [System.IO.Path]::Combine($Destination, [System.IO.Path]::GetFileName($Source))
        }
        if ([System.IO.Directory]::Exists($Destination)) {
            throw ('La destination « ' + $Destination + ' » est un dossier : le chemin complet du fichier cible est attendu.')
        }
        if (-not $Overwrite -and [System.IO.File]::Exists($Destination)) {
            Write-NtlLog -Message ('Fichier existant conservé : ' + $Destination)
            return
        }
        $parent = [System.IO.Path]::GetDirectoryName($Destination)
        if ($parent) {
            [void][System.IO.Directory]::CreateDirectory($parent)
        }
        if ([System.IO.File]::Exists($Destination)) {
            Clear-NtlReadOnly -Path $Destination
        }
        [System.IO.File]::Copy($Source, $Destination, $true)
    }
    elseif ([System.IO.Directory]::Exists($Source)) {
        if (Test-NtlSameOrUnder -Path $Destination -Root $Source) {
            throw ('Copie impossible : la destination « ' + $Destination + ' » est dans le dossier source « ' + $Source + ' ».')
        }
        Copy-NtlDirectory -Source $Source -Destination $Destination -Recurse $Recurse -Overwrite $Overwrite
    }
    else {
        throw ('Source introuvable : ' + $Source)
    }
    $detail = ''
    if ($Sensitive) {
        $detail = ' (contenu sensible non journalisé)'
    }
    Write-NtlLog -Message ('Copié : ' + $Source + ' -> ' + $Destination + $detail) -NoConsole
}

# Réponse « oui » localisée attendue par takeown /D (« O » en français, « Y »
# en anglais), lue dans l'invite de choice.exe.
function Get-NtlYesAnswer {
    if ($null -ne $script:NtlYesAnswer) {
        return $script:NtlYesAnswer
    }
    $answer = 'Y'
    try {
        Invoke-NtlProcess -FileName $script:NtlCommandProcessor -Arguments '/d /c "choice <nul 2>nul"' -Description 'Lire la réponse affirmative localisée' -SuccessExitCodes @(0, 1, 2, 255) -AllowFailure -Quiet
        $prompt = [regex]::Match(($script:NtlLastOutput -join "`n"), '\[(\p{L}),\p{L}\]\?')
        if ($prompt.Success) {
            $answer = $prompt.Groups[1].Value.ToUpperInvariant()
        }
    }
    catch [System.OperationCanceledException] {
        throw
    }
    catch {
        $answer = 'Y'
    }
    $script:NtlYesAnswer = $answer
    return $answer
}

function Clear-NtlReadOnlyTree {
    param([string]$Path)
    foreach ($file in [System.IO.Directory]::GetFiles($Path)) {
        Clear-NtlReadOnly -Path $file
    }
    foreach ($directory in [System.IO.Directory]::GetDirectories($Path)) {
        Clear-NtlReadOnly -Path $directory
        if (-not (Test-NtlLink -Path $directory)) {
            Clear-NtlReadOnlyTree -Path $directory
        }
    }
}

# Suppression d'un dossier et de son contenu. La méthode récursive de .NET Framework ne descend pas dans
# un sous-dossier marqué « point d'analyse », même s'il n'est pas un lien, et échoue après avoir retiré une
# jonction : le reste est alors vidé dossier par dossier.
function Remove-NtlTree {
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        [System.IO.Directory]::Delete($Path, $true)
        return
    }
    catch [System.IO.IOException] {
        # 0x80070091 : dossier non vide ; 0x80070057 : jonction (retirée malgré l'erreur).
        if (@(-2147024751, -2147024809) -notcontains $_.Exception.GetBaseException().HResult) {
            throw
        }
    }
    foreach ($file in [System.IO.Directory]::GetFiles($Path)) {
        [System.IO.File]::Delete($file)
    }
    foreach ($directory in [System.IO.Directory]::GetDirectories($Path)) {
        if (Test-NtlLink -Path $directory) {
            [System.IO.Directory]::Delete($directory, $false)
        }
        else {
            Remove-NtlTree -Path $directory
        }
    }
    [System.IO.Directory]::Delete($Path, $false)
}

# Liens (jonctions, liens symboliques) d'un dossier à supprimer : retirés à tous les
# niveaux, sans les suivre ni toucher à leur cible. Retourne une chaîne vide s'il n'en
# reste aucun, sinon le premier dossier illisible ou dont un lien n'a pas pu être retiré.
function Remove-NtlLinks {
    param([Parameter(Mandatory = $true)][string]$Path)
    $children = New-Object System.Collections.Generic.List[string]
    try {
        foreach ($item in (New-Object System.IO.DirectoryInfo($Path)).GetFileSystemInfos()) {
            $isFolder = $item -is [System.IO.DirectoryInfo]
            if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -eq 0) {
                if ($isFolder) {
                    $children.Add($item.FullName)
                }
            }
            elseif ($isFolder) {
                try {
                    # Sans récursion : seul un lien (ou un dossier vide) peut être supprimé ainsi.
                    [System.IO.Directory]::Delete($item.FullName, $false)
                }
                catch [System.IO.IOException] {
                    # 0x80070091 (dossier non vide) : point d'analyse d'une autre nature (image montée), dossier ordinaire.
                    if ($_.Exception.GetBaseException().HResult -ne -2147024751) {
                        throw
                    }
                    $children.Add($item.FullName)
                }
            }
            elseif ($item.LinkType -eq 'SymbolicLink') {
                [System.IO.File]::Delete($item.FullName)
            }
        }
    }
    catch {
        return $Path
    }
    foreach ($child in $children) {
        $refused = Remove-NtlLinks -Path $child
        if ($refused) {
            return $refused
        }
    }
    return ''
}

# Groupe Administrateurs désigné par son SID : indépendant de la langue. Échecs
# tolérés : la suppression qui suit signale la vraie erreur.
function Grant-NtlOwnership {
    param([Parameter(Mandatory = $true)][string]$Path, [switch]$Recurse)
    $takeown = '/F ' + (ConvertTo-NtlArgument -Value $Path) + ' /A'
    $grant = (ConvertTo-NtlArgument -Value $Path) + ' /grant *S-1-5-32-544:F'
    if ($Recurse) {
        $takeown += ' /R /D ' + (Get-NtlYesAnswer)
        $grant += ' /T'
    }
    $grant += ' /C /Q'
    Invoke-NtlProcess -FileName $script:NtlTakeown -Arguments $takeown -Description ('Prendre possession de ' + $Path) -AllowFailure
    Invoke-NtlProcess -FileName $script:NtlIcacls -Arguments $grant -Description ('Accorder le contrôle total aux Administrateurs sur ' + $Path) -AllowFailure
}

# icacls /T change les droits du contenu de la cible d'une jonction, or la cible des
# jonctions d'une image Windows est un chemin absolu (« C:\Users\Public\Music »), donc
# un dossier de cet ordinateur. Les liens du dossier, qui va être supprimé, sont
# retirés d'abord ; s'il en reste un, aucune commande n'est récursive.
function Grant-NtlTreeOwnership {
    param([Parameter(Mandatory = $true)][string]$Path)
    $granted = @{}
    while ($true) {
        $refused = Remove-NtlLinks -Path $Path
        if (-not $refused) {
            Grant-NtlOwnership -Path $Path -Recurse
            return
        }
        if ($granted.ContainsKey($refused)) {
            Add-NtlWarning -Message ('Un lien (jonction) contenu dans ' + $refused + ' n''a pas pu être supprimé : les droits du contenu de ' + $Path + ' ne sont pas modifiés, car ces commandes pourraient suivre le lien hors de l''image.')
            Grant-NtlOwnership -Path $Path
            return
        }
        # Dossier protégé : droits sur ce seul dossier, puis nouvelle tentative.
        $granted[$refused] = $true
        Grant-NtlOwnership -Path $refused
    }
}

function Remove-NtlPath {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [bool]$Recurse = $true,
        [bool]$IgnoreMissing = $true,
        [switch]$TakeOwnership,
        [switch]$AllowFailure
    )
    if ($AllowFailure) {
        try {
            Remove-NtlPath -Path $Path -Recurse $Recurse -IgnoreMissing $IgnoreMissing -TakeOwnership:$TakeOwnership
        }
        catch {
            Add-NtlWarning -Message ($Path + ' n''a pas pu être supprimé : ' + $_.Exception.Message)
        }
        return
    }
    $isFile = [System.IO.File]::Exists($Path)
    $isDirectory = (-not $isFile) -and [System.IO.Directory]::Exists($Path)
    if (-not $isFile -and -not $isDirectory) {
        if ($IgnoreMissing) {
            Write-NtlLog -Message ('Déjà absent : ' + $Path) -NoConsole
            return
        }
        throw ('Chemin introuvable : ' + $Path)
    }
    # D'un lien, seul le lien est supprimé : takeown et icacls pourraient changer sa cible.
    $isLink = Test-NtlLink -Path $Path
    if ($TakeOwnership -and -not $isLink) {
        if ($isDirectory -and $Recurse) {
            Grant-NtlTreeOwnership -Path $Path
        }
        else {
            Grant-NtlOwnership -Path $Path
        }
    }
    if ($isFile) {
        if (-not $isLink) {
            Clear-NtlReadOnly -Path $Path
        }
        [System.IO.File]::Delete($Path)
    }
    elseif ($isLink) {
        # Jonction ou lien symbolique : seul le lien est supprimé, jamais sa cible.
        [System.IO.Directory]::Delete($Path, $false)
    }
    else {
        Clear-NtlReadOnly -Path $Path
        if ($Recurse) {
            Clear-NtlReadOnlyTree -Path $Path
            Remove-NtlTree -Path $Path
        }
        else {
            [System.IO.Directory]::Delete($Path, $false)
        }
    }
    Write-NtlLog -Message ('Supprimé : ' + $Path) -NoConsole
}

# ----- Registre ------------------------------------------------------------

# Clé ouverte en lecture par l'API .NET ($null si elle est absente). Le fournisseur
# « Registry:: » de PowerShell n'est pas utilisé : il remplace les « / » d'un nom de
# clé (« ...\Content Type\text/xml ») par des « \ ».
function Open-NtlRegistryKey {
    param([Parameter(Mandatory = $true)][string]$Key)
    $path = $Key.Trim().TrimEnd([char]92)
    $index = $path.IndexOf('\')
    if ($index -lt 0) {
        $root = $path
        $rest = ''
    }
    else {
        $root = $path.Substring(0, $index)
        $rest = $path.Substring($index + 1)
    }
    switch ($root.ToUpperInvariant()) {
        { $_ -eq 'HKLM' -or $_ -eq 'HKEY_LOCAL_MACHINE' } { $base = [Microsoft.Win32.Registry]::LocalMachine; break }
        { $_ -eq 'HKCU' -or $_ -eq 'HKEY_CURRENT_USER' } { $base = [Microsoft.Win32.Registry]::CurrentUser; break }
        { $_ -eq 'HKCR' -or $_ -eq 'HKEY_CLASSES_ROOT' } { $base = [Microsoft.Win32.Registry]::ClassesRoot; break }
        { $_ -eq 'HKU' -or $_ -eq 'HKEY_USERS' } { $base = [Microsoft.Win32.Registry]::Users; break }
        { $_ -eq 'HKCC' -or $_ -eq 'HKEY_CURRENT_CONFIG' } { $base = [Microsoft.Win32.Registry]::CurrentConfig; break }
        default { throw ('Racine de registre inconnue : ' + $Key) }
    }
    return $base.OpenSubKey($rest)
}

# Vrai si la clé existe (une clé dont la lecture est refusée existe).
function Test-NtlKeyExists {
    param([Parameter(Mandatory = $true)][string]$Key)
    try {
        $handle = Open-NtlRegistryKey -Key $Key
    }
    catch [System.Security.SecurityException] {
        return $true
    }
    catch [System.UnauthorizedAccessException] {
        return $true
    }
    if ($null -eq $handle) {
        return $false
    }
    $handle.Close()
    return $true
}

function Resolve-NtlControlSetToken {
    param([AllowEmptyString()][string]$Text, [hashtable]$ControlSets)
    if ($null -eq $ControlSets) {
        return $Text
    }
    foreach ($token in $ControlSets.Keys) {
        $Text = $Text.Replace([string]$token, [string]$ControlSets[$token])
    }
    return $Text
}

function Test-NtlRegistryKey {
    param([Parameter(Mandatory = $true)][string]$Key, [hashtable]$ControlSets)
    $resolved = Resolve-NtlControlSetToken -Text $Key -ControlSets $ControlSets
    $exists = Test-NtlKeyExists -Key $resolved
    if (-not $exists) {
        Write-NtlLog -Message ('Clé absente, opérations conditionnelles ignorées : ' + $resolved) -NoConsole
    }
    return $exists
}

# Jeu de contrôle d'une ruche SYSTEM hors ligne : ControlSet00N, N étant la
# valeur Current de la clé Select (1 si elle est absente).
function Get-NtlControlSet {
    param([Parameter(Mandatory = $true)][string]$SelectKey)
    $current = 0
    try {
        $handle = Open-NtlRegistryKey -Key $SelectKey
        if ($null -ne $handle) {
            try {
                $current = [int]$handle.GetValue('Current', 0)
            }
            finally {
                $handle.Close()
            }
        }
    }
    catch {
        $current = 0
    }
    if ($current -le 0) {
        $current = 1
    }
    $name = 'ControlSet' + $current.ToString('000', [System.Globalization.CultureInfo]::InvariantCulture)
    Write-NtlLog -Message ('Jeu de contrôle : ' + $SelectKey + '\Current -> ' + $name) -NoConsole
    return $name
}

# Donnée sensible fournie au lancement, au format d'un fichier .reg. Le texte suit
# les conventions de NTLike : nombre décimal ou hexadécimal (0x...), octets « 01,ff »
# ou « 01ff », une ligne par élément d'une liste ; la dernière fin de ligne est
# ignorée. Une erreur ne cite jamais la donnée.
function ConvertTo-NtlRegistryData {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][ValidateSet('String', 'ExpandString', 'MultiString', 'DWord', 'QWord', 'Binary', 'None')][string]$Type
    )
    if (-not $script:NtlSensitiveValues.ContainsKey($Name)) {
        throw ('Donnée sensible non fournie (-' + $Name + ').')
    }
    $text = [string]$script:NtlSensitiveValues[$Name] -replace '\r?\n\z', ''
    $number = $text.Trim()
    $invariant = [System.Globalization.CultureInfo]::InvariantCulture
    $decimal = [System.Globalization.NumberStyles]::Integer
    $hexadecimal = [System.Globalization.NumberStyles]::HexNumber
    try {
        if ($Type -eq 'DWord') {
            if ($number -match '^0x') {
                $value = [long][uint32]::Parse($number.Substring(2), $hexadecimal, $invariant)
            }
            else {
                $value = [long]::Parse($number, $decimal, $invariant)
            }
            if ($value -lt -2147483648 -or $value -gt 4294967295) {
                throw 'hors limites'
            }
            if ($value -lt 0) {
                $value += 4294967296
            }
            return 'dword:' + $value.ToString('x8', $invariant)
        }
        if ($Type -eq 'QWord') {
            $prefix = 'hex(b):'
            if ($number -match '^0x') {
                $bytes = [System.BitConverter]::GetBytes([uint64]::Parse($number.Substring(2), $hexadecimal, $invariant))
            }
            elseif ($number -match '^-') {
                $bytes = [System.BitConverter]::GetBytes([long]::Parse($number, $decimal, $invariant))
            }
            else {
                $bytes = [System.BitConverter]::GetBytes([uint64]::Parse($number, $decimal, $invariant))
            }
        }
        elseif ($Type -eq 'Binary' -or $Type -eq 'None') {
            $prefix = 'hex:'
            if ($Type -eq 'None') {
                $prefix = 'hex(0):'
            }
            $digits = $text -replace '[\s,]', ''
            if (($digits.Length % 2) -ne 0 -or $digits -match '[^0-9A-Fa-f]') {
                throw 'octets hexadécimaux attendus'
            }
            $bytes = [byte[]]@(for ($i = 0; $i -lt $digits.Length; $i += 2) { [System.Convert]::ToByte($digits.Substring($i, 2), 16) })
        }
        else {
            $end = [string][char]0
            $prefix = 'hex(1):'
            $characters = $text + $end
            if ($Type -eq 'ExpandString') {
                $prefix = 'hex(2):'
            }
            elseif ($Type -eq 'MultiString') {
                $prefix = 'hex(7):'
                $characters = $end
                if ($text.Length -gt 0) {
                    $characters = (($text -replace '\r\n', "`n").Split([char]10) -join $end) + $end + $end
                }
            }
            $bytes = [System.Text.Encoding]::Unicode.GetBytes($characters)
        }
    }
    catch {
        $expected = 'octets hexadécimaux attendus (01,ff ou 01ff).'
        if ($Type -eq 'DWord') {
            $expected = 'nombre entier de 32 bits attendu, décimal ou hexadécimal (0x...).'
        }
        elseif ($Type -eq 'QWord') {
            $expected = 'nombre entier de 64 bits attendu, décimal ou hexadécimal (0x...).'
        }
        throw ('Donnée sensible invalide (-' + $Name + ') : ' + $expected)
    }
    # Suites d'octets coupées toutes les 25 valeurs (« ,\ » en fin de ligne), comme regedit.
    $hex = [System.BitConverter]::ToString($bytes).Replace('-', ',').ToLowerInvariant()
    return $prefix + ($hex -replace '(.{75})(?=.)', "`$1\`r`n  ")
}

# Données sensibles d'un fichier .reg : la ligne « "Nom"={Sensitive1} » reçoit la
# donnée fournie au lancement. -Parameters : nom du paramètre -> type de la valeur.
function Resolve-NtlSensitiveData {
    param([string]$Text, [hashtable]$Parameters)
    $pattern = New-Object System.Text.RegularExpressions.Regex('^(?:@|"(?:[^"\\\r\n]|\\.)*")=(\{(Sensitive[0-9]+)\})(?=\r?$)', [System.Text.RegularExpressions.RegexOptions]::Multiline)
    $found = $pattern.Matches($Text)
    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($name in $Parameters.Keys) {
        $missing.Add([string]$name)
    }
    for ($i = $found.Count - 1; $i -ge 0; $i--) {
        $token = $found[$i].Groups[1]
        $name = $found[$i].Groups[2].Value
        if (-not $Parameters.ContainsKey($name)) {
            continue
        }
        [void]$missing.Remove($name)
        $data = ConvertTo-NtlRegistryData -Name $name -Type $Parameters[$name]
        $Text = $Text.Substring(0, $token.Index) + $data + $Text.Substring($token.Index + $token.Length)
    }
    if ($missing.Count -gt 0) {
        throw ('Emplacement introuvable pour la donnée sensible : -' + ($missing -join ', -') + '.')
    }
    return $Text
}

# Fichier .reg écrit en UTF-16 LE avec BOM puis importé par reg.exe.
function Import-NtlRegistry {
    param(
        [AllowEmptyString()][string]$Content = '',
        [string]$Base64,
        [hashtable]$ControlSets,
        [hashtable]$Sensitive,
        [string]$Description = 'Importer des réglages de registre'
    )
    if ($Base64) {
        $Content = $script:NtlUtf8.GetString([System.Convert]::FromBase64String(($Base64 -replace '\s', '')))
    }
    # Jeu de contrôle : remplacé dans les noms de clés seulement, jamais dans une donnée.
    $lines = ($Content -replace "`r`n", "`n").Split([char]10)
    for ($i = 0; $i -lt $lines.Length; $i++) {
        if ($lines[$i].StartsWith('[', [System.StringComparison]::Ordinal)) {
            $lines[$i] = Resolve-NtlControlSetToken -Text $lines[$i] -ControlSets $ControlSets
        }
    }
    $text = $lines -join "`r`n"
    if ($null -ne $Sensitive) {
        $text = Resolve-NtlSensitiveData -Text $text -Parameters $Sensitive
    }
    $path = New-NtlTemporaryPath -Prefix 'registre' -Extension '.reg'
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UnicodeEncoding($false, $true)))
    try {
        Invoke-NtlProcess -FileName $script:NtlReg -Arguments ('import ' + (ConvertTo-NtlArgument -Value $path)) -Description $Description
    }
    finally {
        try {
            [System.IO.File]::Delete($path)
        }
        catch {
            if ($null -ne $Sensitive) {
                Add-NtlWarning -Message ('Fichier temporaire non supprimé alors qu''il contient une donnée sensible : ' + $path)
            }
        }
    }
}

# Fichier d'une ruche chargée (chemin NT : \Device\HarddiskVolume3\...), d'après la
# liste des ruches tenue par Windows ; $null si aucune ruche n'est chargée sous ce nom.
function Get-NtlLoadedHiveFile {
    param([Parameter(Mandatory = $true)][string]$MountKey)
    $handle = Open-NtlRegistryKey -Key 'HKLM\SYSTEM\CurrentControlSet\Control\hivelist'
    if ($null -eq $handle) {
        return $null
    }
    try {
        return $handle.GetValue('\REGISTRY\MACHINE\' + $MountKey.Substring($MountKey.IndexOf('\') + 1))
    }
    finally {
        $handle.Close()
    }
}

# Noms de toutes les ruches chargées (\REGISTRY\MACHINE\...), d'après la même liste.
function Get-NtlLoadedHiveNames {
    $handle = Open-NtlRegistryKey -Key 'HKLM\SYSTEM\CurrentControlSet\Control\hivelist'
    if ($null -eq $handle) {
        return
    }
    try {
        $handle.GetValueNames()
    }
    finally {
        $handle.Close()
    }
}

# Vrai si le fichier de la ruche se trouve dans le dossier de montage du plan. Le volume
# n'est pas comparé : un chemin NT ne donne pas la lettre de lecteur.
function Test-NtlHiveOfPlan {
    param([AllowEmptyString()][string]$File)
    if (-not $File) {
        return $false
    }
    $path = $File -replace '^(\\Device\\[^\\]+|\\\?\?\\)', '' -replace '^[A-Za-z]:', ''
    $root = ($script:NtlMountDirectory -replace '^[A-Za-z]:', '').TrimEnd([char]92)
    return ($root.Length -gt 0 -and $path.StartsWith($root + '\', [System.StringComparison]::OrdinalIgnoreCase))
}

function Dismount-NtlStaleHive {
    param([Parameter(Mandatory = $true)][string]$MountKey)
    Invoke-NtlProcess -FileName $script:NtlReg -Arguments ('unload "' + $MountKey + '"') -Description ('Décharger la ruche résiduelle ' + $MountKey) -Retries 5 -RetryDelaySeconds 2 -AllowFailure
}

# Avant un « reg load » : décharge la ruche qui occupe déjà ce nom (exécution
# interrompue), faute de quoi le chargement échouerait. Un échec est toléré : le
# chargement qui suit signale la vraie erreur.
function Clear-NtlStaleHive {
    param([Parameter(Mandatory = $true)][string]$MountKey)
    try {
        if (-not (Test-NtlKeyExists -Key $MountKey)) {
            return
        }
        $file = Get-NtlLoadedHiveFile -MountKey $MountKey
    }
    catch {
        Write-NtlLog -Message ('État de ' + $MountKey + ' indéterminé (' + (Get-NtlErrorText $_) + ') : chargement tenté tel quel.') -NoConsole
        return
    }
    if (-not $file) {
        Write-NtlLog -Message ('Une ruche est déjà chargée sous ' + $MountKey + ', reste d''une exécution interrompue : déchargement préalable.')
    }
    elseif (Test-NtlHiveOfPlan -File $file) {
        Write-NtlLog -Message ('Une ruche est déjà chargée sous ' + $MountKey + ' (' + $file + '), reste d''une exécution interrompue : déchargement préalable.')
    }
    else {
        Add-NtlWarning -Message ('La ruche d''un autre dossier de montage est déjà chargée sous ' + $MountKey + ' (' + $file + ') : déchargement préalable. Deux exécutions simultanées sur le même ordinateur ne sont pas prises en charge.')
    }
    Dismount-NtlStaleHive -MountKey $MountKey
}

# Décharge les ruches qu'une exécution interrompue, ou un DISM tué, a laissées chargées
# depuis le dossier de montage. Leur fichier resterait sinon verrouillé, ce qui empêche
# de démonter l'image. $DismOnly : seulement celles que DISM charge sous « {GUID}D:/... ».
function Dismount-NtlInterruptedHives {
    param([switch]$DismOnly)
    $hives = New-Object System.Collections.ArrayList
    try {
        foreach ($name in @(Get-NtlLoadedHiveNames)) {
            if ($name -notmatch '^\\REGISTRY\\MACHINE\\.') {
                continue
            }
            $mountKey = 'HKLM\' + $name.Substring(18)
            if ($mountKey -match '^HKLM\\\{[0-9a-f-]{36}\}.' -or (-not $DismOnly -and $script:NtlHiveMounts -contains $mountKey)) {
                [void]$hives.Add(@{ Key = $mountKey; File = (Get-NtlLoadedHiveFile -MountKey $mountKey) })
            }
        }
    }
    catch {
        Write-NtlLog -Message ('Ruches restées chargées : recherche impossible (' + (Get-NtlErrorText $_) + ').') -NoConsole
        return
    }
    foreach ($hive in $hives) {
        if (Test-NtlHiveOfPlan -File $hive['File']) {
            Write-NtlLog -Message ('La ruche ' + $hive['Key'] + ' (' + $hive['File'] + ') est restée chargée après une exécution interrompue : déchargement.')
            try {
                Dismount-NtlStaleHive -MountKey $hive['Key']
            }
            catch [System.OperationCanceledException] {
                # L'annulation est traitée avant la première étape.
                return
            }
        }
    }
}

# Avant la première étape, reprise dans une image montée comprise : chaque étape charge et décharge ses propres ruches, aucune n'en attend une
# d'une étape précédente.
function Clear-NtlInterruptedHives {
    Dismount-NtlInterruptedHives
}

# ----- Actions DISM dynamiques ---------------------------------------------

# Blocs « Clé : Valeur » de dism.exe /English (séparés par des lignes vides).
function ConvertFrom-NtlDismList {
    param($Lines)
    $items = New-Object System.Collections.ArrayList
    $current = @{}
    foreach ($line in $Lines) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            if ($current.Count -gt 0) {
                [void]$items.Add($current)
                $current = @{}
            }
            continue
        }
        $pair = [regex]::Match($line, '^\s*(?<key>[^:]+?)\s+:\s?(?<value>.*)$')
        if ($pair.Success) {
            $current[$pair.Groups['key'].Value.Trim()] = $pair.Groups['value'].Value.Trim()
        }
    }
    if ($current.Count -gt 0) {
        [void]$items.Add($current)
    }
    return ,$items
}

function Get-NtlItemValue {
    param([hashtable]$Item, [string]$Key)
    $value = $Item[$Key]
    if ($null -eq $value) {
        return ''
    }
    return [string]$value
}

# ----- Motifs de retrait ---------------------------------------------------

function ConvertTo-NtlLikePattern {
    param([string]$Pattern)
    return $Pattern.Replace('`', '``').Replace('[', '`[').Replace(']', '`]')
}

# Motifs d'une liste (* et ?, insensibles à la casse). Précédé de !, un motif
# conserve ce qu'il désigne, quelle que soit sa place dans la liste. Protected :
# « fonction|motif », motifs des fonctions protégées, conservés de la même façon.
function New-NtlPatternSet {
    param([AllowEmptyCollection()][AllowEmptyString()][string[]]$Patterns = @(), [AllowEmptyCollection()][string[]]$Protected = @())
    $set = @{ Remove = @(); Keep = @(); Used = @{}; Protected = @(); Kept = @{} }
    foreach ($entry in $Protected) {
        $purpose, $pattern = $entry -split '\|', 2
        $set['Protected'] += @{ Purpose = $purpose; Pattern = $pattern }
    }
    foreach ($pattern in $Patterns) {
        if ([string]::IsNullOrWhiteSpace($pattern)) {
            continue
        }
        $text = $pattern.Trim()
        $list = 'Remove'
        if ($text[0] -eq '!') {
            $text = $text.Substring(1).Trim()
            $list = 'Keep'
        }
        if ($text -and $set[$list] -notcontains $text) {
            $set[$list] += $text
        }
    }
    return $set
}

# Motifs de la liste qui désignent l'un de ces noms.
function Select-NtlPattern {
    param([AllowEmptyCollection()][string[]]$Patterns, [AllowEmptyCollection()][AllowEmptyString()][AllowNull()][string[]]$Names)
    foreach ($pattern in $Patterns) {
        $like = ConvertTo-NtlLikePattern -Pattern $pattern
        foreach ($name in $Names) {
            if ($name -and $name -like $like) {
                $pattern
                break
            }
        }
    }
}

# Premier motif qui retire l'élément portant l'un de ces noms, ou $null s'il
# n'est désigné par aucun motif ou s'il est conservé. Tous les motifs qui le
# désignent sont notés dans Used.
function Find-NtlPattern {
    param([Parameter(Mandatory = $true)][hashtable]$Set, [AllowEmptyCollection()][AllowEmptyString()][AllowNull()][string[]]$Names)
    $found = @(Select-NtlPattern -Patterns $Set['Remove'] -Names $Names)
    foreach ($pattern in $found) {
        $Set['Used'][$pattern] = $true
    }
    if ($found.Count -eq 0) {
        return $null
    }
    $protected = $false
    foreach ($entry in $Set['Protected']) {
        if (@(Select-NtlPattern -Patterns @($entry['Pattern']) -Names $Names).Count -gt 0) {
            Add-NtlKept -Set $Set -Purpose $entry['Purpose'] -Name (@($Names | Where-Object { $_ })[0])
            $protected = $true
        }
    }
    if ($protected -or @(Select-NtlPattern -Patterns $Set['Keep'] -Names $Names).Count -gt 0) {
        return $null
    }
    return $found[0]
}

# Note un élément laissé en place pour une fonction protégée.
function Add-NtlKept {
    param([hashtable]$Set, [string]$Purpose, [string]$Name)
    if (@($Set['Kept'][$Purpose]) -notcontains $Name) {
        $Set['Kept'][$Purpose] = @($Set['Kept'][$Purpose] | Where-Object { $_ }) + $Name
    }
}

# Une phrase par fonction protégée dont un élément aurait été retiré.
function Get-NtlKept {
    param([hashtable]$Set)
    foreach ($purpose in @($Set['Kept'].Keys | Sort-Object)) {
        'Conservé pour ' + $purpose + ' : ' + (@($Set['Kept'][$purpose]) -join ', ') + '.'
    }
}

# ----- Fin des motifs ------------------------------------------------------

# Vrai si la commande qui vient d'échouer n'a pas trouvé son paquet
# (0x800F0805) et que l'image ne l'a plus.
function Test-NtlPackageGone {
    param([string]$Identity, [string]$ListArguments)
    if ($script:NtlLastExitCode -ne 0x800F0805 -and -not ($script:NtlLastOutput -match '\b0x800f0805\b')) {
        return $false
    }
    try {
        Invoke-NtlProcess -FileName $script:NtlDism -Arguments $ListArguments -Description 'Lister les paquets' -Quiet
    }
    catch [System.OperationCanceledException] {
        throw
    }
    catch {
        return $false
    }
    foreach ($item in (ConvertFrom-NtlDismList -Lines $script:NtlLastOutput)) {
        $state = (Get-NtlItemValue -Item $item -Key 'State').Replace(' ', '')
        if ((Get-NtlItemValue -Item $item -Key 'Package Identity') -eq $Identity -and @('NotPresent', 'Removed', 'UninstallPending') -notcontains $state) {
            return $false
        }
    }
    return $true
}

# Liste les éléments de l'image, retient ceux qui correspondent aux motifs
# (* et ?, insensibles à la casse) et lance une commande DISM par élément.
function Invoke-NtlDismPatternRemoval {
    param(
        [Parameter(Mandatory = $true)][ValidateSet('Appx', 'Capability', 'Feature', 'Package', 'Driver')][string]$Kind,
        [Parameter(Mandatory = $true)][string]$Label,
        [Parameter(Mandatory = $true)][string]$Image,
        [AllowEmptyCollection()][string[]]$Patterns = @(),
        [AllowEmptyCollection()][string[]]$Protected = @(),
        [Parameter(Mandatory = $true)][string]$ListArguments,
        [AllowEmptyCollection()][string[]]$Unlisted = @(),
        [Parameter(Mandatory = $true)][string]$RemoveTemplate,
        [string]$RemoveVerb = 'Traiter',
        [string]$Description = 'Action DISM dynamique',
        [switch]$IncludeDisabled,
        [switch]$Returned,
        [switch]$MayBeUnsupported,
        [switch]$ContinueOnItemError
    )
    $wanted = New-NtlPatternSet -Patterns $Patterns -Protected $Protected
    if ($wanted['Remove'].Count -eq 0) {
        Add-NtlWarning -Message ($Description + ' : aucun motif indiqué, action ignorée.')
        return
    }
    $patternText = (@($wanted['Remove']) + @($wanted['Keep'] | ForEach-Object { '!' + $_ })) -join ', '
    Write-NtlLog -Message ('Lecture des ' + $Label + ' de l''image ' + $Image + ' (motifs : ' + $patternText + ').')
    try {
        Invoke-NtlProcess -FileName $script:NtlDism -Arguments $ListArguments -Description ('Lister les ' + $Label) -Quiet
    }
    catch [System.OperationCanceledException] {
        throw
    }
    catch {
        $failure = 'Impossible de lister les ' + $Label + ' de l''image ' + $Image + ' : ' + (Get-NtlErrorText $_)
        if (-not $MayBeUnsupported) {
            throw $failure
        }
        Add-NtlWarning -Message $failure
        return
    }
    $items = ConvertFrom-NtlDismList -Lines $script:NtlLastOutput
    # Ce que DISM décrit par son nom sans le lister ; une erreur : inconnu de cette image.
    foreach ($arguments in $Unlisted) {
        try {
            Invoke-NtlProcess -FileName $script:NtlDism -Arguments $arguments -Description ('Lister les ' + $Label) -Quiet
        }
        catch [System.OperationCanceledException] {
            throw
        }
        catch {
            continue
        }
        foreach ($item in (ConvertFrom-NtlDismList -Lines $script:NtlLastOutput)) {
            [void]$items.Add($item)
        }
    }
    $selected = New-Object System.Collections.ArrayList
    $seen = @{}
    foreach ($item in $items) {
        $name = ''
        $display = ''
        $candidates = @()
        $state = (Get-NtlItemValue -Item $item -Key 'State').Replace(' ', '').ToLowerInvariant()
        switch ($Kind) {
            'Appx' {
                $name = Get-NtlItemValue -Item $item -Key 'PackageName'
                $display = Get-NtlItemValue -Item $item -Key 'DisplayName'
                $candidates = @($display, $name)
            }
            'Capability' {
                $name = Get-NtlItemValue -Item $item -Key 'Capability Identity'
                $candidates = @($name, ($name -split '~')[0])
                if ($state -eq 'notpresent' -or $state -eq 'removed' -or $state -eq 'uninstallpending') {
                    $name = ''
                }
            }
            'Feature' {
                $name = Get-NtlItemValue -Item $item -Key 'Feature Name'
                $candidates = @($name)
                $eligible = ($state -eq 'enabled' -or $state -eq 'enablepending' -or ($IncludeDisabled -and $state -eq 'disabled'))
                if (-not $eligible) {
                    $name = ''
                }
            }
            'Package' {
                $name = Get-NtlItemValue -Item $item -Key 'Package Identity'
                $candidates = @($name)
                if ($state -eq 'notpresent' -or $state -eq 'removed' -or $state -eq 'uninstallpending') {
                    $name = ''
                }
            }
            'Driver' {
                $name = Get-NtlItemValue -Item $item -Key 'Published Name'
                $original = Get-NtlItemValue -Item $item -Key 'Original File Name'
                $display = $original
                $candidates = @($name, $original, ($original -split '[\\/]')[-1])
                if ((Get-NtlItemValue -Item $item -Key 'Inbox') -eq 'Yes') {
                    $name = ''
                }
            }
        }
        if ([string]::IsNullOrWhiteSpace($name)) {
            continue
        }
        if ($seen.ContainsKey($name) -or $null -eq (Find-NtlPattern -Set $wanted -Names $candidates)) {
            continue
        }
        $seen[$name] = $true
        if (-not $display) {
            $display = $name
        }
        [void]$selected.Add(@{ Name = $name; Display = $display })
    }
    foreach ($line in @(Get-NtlKept -Set $wanted)) {
        Write-NtlLog -Message $line
    }
    if ($selected.Count -eq 0 -and $Returned) {
        Write-NtlLog -Message ('Rien n''est revenu parmi les ' + $Label + '.')
        return
    }
    if ($selected.Count -eq 0 -and $wanted['Kept'].Count -gt 0) {
        return
    }
    if ($selected.Count -eq 0) {
        Add-NtlWarning -Message ('Aucun élément ne correspond aux motifs « ' + $patternText + ' » parmi les ' + $Label + ' de l''image ' + $Image + '.')
        return
    }
    $unmatched = @($wanted['Remove'] | Where-Object { -not $wanted['Used'].ContainsKey($_) })
    if ($unmatched.Count -gt 0 -and -not $Returned) {
        Write-NtlLog -Message ('Motifs sans correspondance : ' + ($unmatched -join ', ') + '.')
    }
    if ($Returned) {
        Write-NtlLog -Message ('Revenus ou restés après les ajouts, retirés : ' + (($selected | ForEach-Object { $_['Display'] }) -join ', ') + '.')
    }
    Write-NtlLog -Message ((Format-NtlCount -Count $selected.Count -Singular 'élément retenu' -Plural 'éléments retenus') + ' : ' + (($selected | ForEach-Object { $_['Display'] }) -join ', ') + '.')
    $failures = 0
    $removed = 0
    foreach ($entry in $selected) {
        $arguments = $RemoveTemplate.Replace('"__NTLIKE_ITEM__"', (ConvertTo-NtlArgument -Value $entry['Name']))
        try {
            Invoke-NtlProcess -FileName $script:NtlDism -Arguments $arguments -Description ($RemoveVerb + ' ' + $entry['Name']) -SuccessExitCodes @(0, 3010) -OutputKind Dism
            $removed++
        }
        catch [System.OperationCanceledException] {
            throw
        }
        catch {
            if ($Kind -eq 'Package' -and $removed -gt 0 -and (Test-NtlPackageGone -Identity $entry['Name'] -ListArguments $ListArguments)) {
                $removed++
                Write-NtlLog -Message ('Déjà retiré avec un autre paquet : ' + $entry['Name'] + '.')
                continue
            }
            if (-not $ContinueOnItemError) {
                throw
            }
            $failures++
            Add-NtlWarning -Message (Get-NtlErrorText $_)
        }
    }
    $verb = $(if ($Kind -eq 'Feature') { 'désactivé' } else { 'retiré' })
    $result = Format-NtlCount -Count $removed -Singular ('élément ' + $verb) -Plural ('éléments ' + $verb + 's')
    if ($failures -gt 0) {
        $result += ', ' + $failures + ' en échec'
    }
    Write-NtlLog -Message ($result + '.')
}

# ----- Étapes, portées et retours arrière ----------------------------------

function Add-NtlResult {
    param([int]$Number, [string]$Id, [string]$Title, [string]$Outcome, [string]$Failure, [TimeSpan]$Duration = [TimeSpan]::Zero)
    [void]$script:NtlResults.Add(@{ Number = $Number; Id = $Id; Title = $Title; Outcome = $Outcome; Failure = $Failure; Duration = $Duration })
}

function Get-NtlOutcomeText {
    param([string]$Outcome)
    switch ($Outcome) {
        'Succeeded' { return 'réussie' }
        'SucceededWithWarnings' { return 'réussie avec avertissements' }
        'Failed' { return 'en échec' }
        'Skipped' { return 'ignorée (reprise)' }
        'Cancelled' { return 'annulée' }
        default { return 'non exécutée' }
    }
}

# Position de la dernière portée ouverte portant cet identifiant, ou -1.
function Get-NtlScopeIndex {
    param([string]$Id)
    for ($i = $script:NtlScopes.Count - 1; $i -ge 0; $i--) {
        if ($script:NtlScopes[$i]['Id'] -ceq $Id) {
            return $i
        }
    }
    return -1
}

function Remove-NtlScope {
    param([string]$Id)
    $index = Get-NtlScopeIndex -Id $Id
    if ($index -ge 0) {
        $script:NtlScopes.RemoveAt($index)
    }
}

# Numéro de l'étape qui ferme la portée ouverte par l'étape $Number, ou de la
# dernière étape du plan si la portée n'est jamais fermée.
function Get-NtlLastStepOfScope {
    param([int]$Number, [string]$Id)
    $depth = 0
    foreach ($step in $script:NtlSteps) {
        if ($step['Number'] -lt $Number) {
            continue
        }
        if ($step['Opens'] -ceq $Id) {
            $depth++
        }
        if ($step['Closes'] -ceq $Id) {
            $depth--
            if ($depth -eq 0) {
                return $step['Number']
            }
        }
    }
    return $script:NtlStepCount
}

# Portées englobant une étape (de la plus externe à la plus interne).
function Get-NtlEnclosingScopes {
    param([int]$Number)
    $open = New-Object System.Collections.ArrayList
    foreach ($step in $script:NtlSteps) {
        if ($step['Number'] -ge $Number) {
            break
        }
        if ($step['Opens']) {
            [void]$open.Add($step)
        }
        if ($step['Closes']) {
            for ($i = $open.Count - 1; $i -ge 0; $i--) {
                if ($open[$i]['Opens'] -ceq $step['Closes']) {
                    $open.RemoveAt($i)
                    break
                }
            }
        }
    }
    return ,$open
}

function Get-NtlSafeResumeStep {
    param([int]$Number, [string]$Id)
    $open = Get-NtlEnclosingScopes -Number $Number
    if ($open.Count -gt 0) {
        return $open[0]['Id']
    }
    return $Id
}

# Retour arrière des portées ouvertes, de la plus interne à celle de position
# $DownTo (la plus externe par défaut) ; les erreurs sont consignées sans interrompre
# les actions suivantes. Chaque action est décomptée avant d'être lancée : si le script
# est interrompu ici, Close-NtlRun exécute les actions restantes, jamais deux fois la même.
function Invoke-NtlRollback {
    param([int]$DownTo = 0)
    $script:NtlCleanupDepth++
    try {
        if ($script:NtlScopes.Count -gt $DownTo) {
            # Un DISM arrêté laisse ses ruches chargées : l'image ne se démonterait pas.
            Dismount-NtlInterruptedHives -DismOnly
        }
        while ($script:NtlScopes.Count -gt $DownTo) {
            $scope = $script:NtlScopes[$script:NtlScopes.Count - 1]
            Write-NtlLog -Message ('Retour arrière de la portée « ' + $scope['Id'] + ' » (ouverte par l''étape ' + $scope['Step'] + ').')
            $blocks = @($scope['Rollback'])
            while ($scope['Done'] -lt $blocks.Count) {
                $block = $blocks[$scope['Done']]
                $scope['Done']++
                try {
                    & $block
                }
                catch {
                    $text = 'Retour arrière de la portée « ' + $scope['Id'] + ' » : ' + (Get-NtlErrorText $_)
                    [void]$script:NtlRollbackErrors.Add($text)
                    Write-NtlLog -Message $text -Level Error
                }
            }
            $script:NtlScopes.RemoveAt($script:NtlScopes.Count - 1)
        }
    }
    finally {
        $script:NtlCleanupDepth--
    }
}

# Le plan continue après l'échec d'une étape qui devait ouvrir ou fermer une portée :
# celle-ci est abandonnée (retour arrière immédiat) et ses étapes restantes ne sont pas
# exécutées, car elles écriraient dans un dossier où aucune image n'est montée.
function Skip-NtlScope {
    param([int]$Number, [string]$OpensScope, [string]$ClosesScope)
    if ($OpensScope) {
        $last = Get-NtlLastStepOfScope -Number $Number -Id $OpensScope
        $index = Get-NtlScopeIndex -Id $OpensScope
        if ($index -ge 0) {
            Invoke-NtlRollback -DownTo $index
        }
        if ($last -gt $Number) {
            $skipped = @($script:NtlSteps | Where-Object { $_['Number'] -gt $Number -and $_['Number'] -le $last })
            Write-NtlLog -Message ('Portée « ' + $OpensScope + ' » non ouverte : ' + (Format-NtlCount -Count $skipped.Count -Singular 'étape non exécutée' -Plural 'étapes non exécutées') + ' (' + (($skipped | ForEach-Object { $_['Id'] }) -join ', ') + ').') -Level Warning
            $script:NtlAbandonedUntil = $last
        }
    }
    if ($ClosesScope) {
        $index = Get-NtlScopeIndex -Id $ClosesScope
        if ($index -ge 0) {
            Invoke-NtlRollback -DownTo $index
        }
    }
}

function Stop-NtlRun {
    param([string]$Reason, [string]$Id, [string]$Title, [string]$Failure)
    $script:NtlStopped = $true
    $script:NtlExitCode = 1
    $rolledBack = $script:NtlScopes.Count -gt 0
    if ($rolledBack) {
        $script:NtlResumeStep = $script:NtlScopes[0]['Step']
    }
    else {
        $script:NtlResumeStep = $Id
    }
    Invoke-NtlRollback
    if ($Reason -eq 'Cancelled') {
        $script:NtlStopMessage = 'Exécution annulée pendant l''étape « ' + $Title + ' » [' + $Id + '].'
    }
    elseif ($Reason -eq 'CancelledBefore') {
        $script:NtlStopMessage = 'Exécution annulée avant l''étape « ' + $Title + ' » [' + $Id + '].'
    }
    else {
        $script:NtlStopMessage = 'L''étape « ' + $Title + ' » [' + $Id + '] a échoué : ' + $Failure
    }
    if ($rolledBack) {
        $script:NtlStopMessage += ' Retour arrière des portées ouvertes effectué.'
    }
}

# Arrêt brutal d'un programme, ou manque de mémoire (DismErrors.IsCrash).
function Test-NtlCrash {
    $code = [long]$script:NtlLastExitCode
    if ($null -ne $script:NtlLastDismError) {
        try {
            $code = [Convert]::ToInt64($script:NtlLastDismError, $(if ($script:NtlLastDismError -match '^0x') { 16 } else { 10 }))
        }
        catch {
        }
    }
    $text = ($code -band 0xFFFFFFFFL).ToString('X8')
    return ($text -match '^C0' -and $text -ne 'C000013A') -or ($text -match '^(0000|8007)(0008|000E|05AA|05AF|06BE)$')
}

# Les programmes lancés gardent les processeurs de ce script.
function Invoke-NtlWithProcessors {
    param([int]$Count, [scriptblock]$Body)
    $self = [System.Diagnostics.Process]::GetCurrentProcess()
    $before = $null
    try {
        $before = $self.ProcessorAffinity
        $mask = 0L
        $left = $Count
        for ($bit = 0; $bit -lt 63 -and $left -gt 0; $bit++) {
            if (($before.ToInt64() -shr $bit) -band 1) {
                $mask = $mask -bor (1L -shl $bit)
                $left--
            }
        }
        $self.ProcessorAffinity = [IntPtr]$mask
    }
    catch {
        Write-NtlLog -Message ('Processeurs non limités : ' + $_.Exception.Message)
    }
    try {
        & $Body
    }
    finally {
        if ($null -ne $before) {
            try { $self.ProcessorAffinity = $before } catch { }
        }
    }
}

# Étape du plan : corps (arrêt à la première erreur), puis blocs « finally »
# toujours exécutés, puis fermeture de portée ou retour arrière.
function Invoke-NtlStep {
    param(
        [Parameter(Mandatory = $true)][int]$Number,
        [Parameter(Mandatory = $true)][string]$Id,
        [Parameter(Mandatory = $true)][string]$Title,
        [string]$Target,
        [ValidateSet('Abort', 'Continue')][string]$OnFailure = 'Abort',
        [int]$CleanSince = 0,
        [switch]$RestartOnCrash,
        [string]$OpensScope,
        [string]$RequiredFile,
        [scriptblock[]]$Rollback = @(),
        [string]$ClosesScope,
        [scriptblock]$Body = {},
        [scriptblock[]]$Finally = @()
    )
    if ($script:NtlStopped -or $Number -le $script:NtlAbandonedUntil) {
        Add-NtlResult -Number $Number -Id $Id -Title $Title -Outcome 'NotRun'
        return
    }
    if ($Number -lt $script:NtlStartNumber) {
        if ($OpensScope) {
            [void]$script:NtlScopes.Add(@{ Id = $OpensScope; Step = $Id; Rollback = $Rollback; Done = 0; Resumed = $true })
        }
        if ($ClosesScope) {
            Remove-NtlScope -Id $ClosesScope
        }
        Add-NtlResult -Number $Number -Id $Id -Title $Title -Outcome 'Skipped'
        return
    }
    Test-NtlCancel -NoThrow
    if ($script:NtlCancelRequested) {
        Add-NtlResult -Number $Number -Id $Id -Title $Title -Outcome 'NotRun'
        Stop-NtlRun -Reason 'CancelledBefore' -Id $Id -Title $Title
        return
    }
    $script:NtlStepWarnings = 0
    if ($RequiredFile -and -not [System.IO.File]::Exists($RequiredFile)) {
        $subject = $Title
        if ($Target) {
            $subject = $Target
        }
        Add-NtlWarning -Message ($subject + ' ignoré, fichier absent : ' + $RequiredFile)
        Add-NtlResult -Number $Number -Id $Id -Title $Title -Outcome 'NotRun'
        $script:NtlAbandonedUntil = Get-NtlLastStepOfScope -Number $Number -Id $OpensScope
        return
    }
    $cause = $null
    if ($CleanSince -gt 0) {
        $cause = $script:NtlFailedSteps | Where-Object { $_['Number'] -ge $CleanSince } | Select-Object -First 1
    }
    if ($cause) {
        $name = $cause['Title']
        if ($name.Length -gt 60) {
            $name = $name.Substring(0, 59).TrimEnd() + '…'
        }
        Add-NtlWarning -Message ($Title + ' : non faite, échec de « ' + $name + ' »')
        Add-NtlResult -Number $Number -Id $Id -Title $Title -Outcome 'NotRun'
        return
    }
    $header = 'Étape ' + $Number + '/' + $script:NtlStepCount + ' : ' + $Title + ' [' + $Id + ']'
    if ($Target) {
        $header += ' — ' + $Target
    }
    Write-NtlLog -Message ''
    Write-NtlLog -Message $header
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    if ($OpensScope) {
        [void]$script:NtlScopes.Add(@{ Id = $OpensScope; Step = $Id; Rollback = $Rollback; Done = 0; Resumed = $false })
        Write-NtlLog -Message ('Ouverture de la portée « ' + $OpensScope + ' ».') -NoConsole
    }
    $failure = $null
    $cancelled = $false
    try {
        try {
            $script:NtlLastExitCode = 0
            $script:NtlLastDismError = $null
            & $Body
        }
        catch [System.OperationCanceledException] {
            throw
        }
        catch {
            if (-not $RestartOnCrash -or -not (Test-NtlCrash)) {
                throw
            }
            $count = [Math]::Max(1, [Math]::Floor([Environment]::ProcessorCount / 2))
            Add-NtlWarning -Message ('Étape recommencée avec ' + $count + ' processeur(s) : ' + (Get-NtlErrorText $_))
            Invoke-NtlWithProcessors -Count $count -Body $Body
        }
    }
    catch [System.OperationCanceledException] {
        $cancelled = $true
        Write-NtlLog -Message 'Annulation demandée : action interrompue.' -Level Warning
    }
    catch {
        $failure = Get-NtlErrorText $_
        Write-NtlLog -Message $failure -Level Error
    }
    $finallyErrors = New-Object System.Collections.Generic.List[string]
    $script:NtlCleanupDepth++
    try {
        foreach ($block in $Finally) {
            try {
                & $block
            }
            catch {
                $text = Get-NtlErrorText $_
                $finallyErrors.Add($text)
                Write-NtlLog -Message ('Bloc « finally » : ' + $text) -Level Error
            }
        }
    }
    finally {
        $script:NtlCleanupDepth--
    }
    if ($finallyErrors.Count -gt 0) {
        $text = 'bloc « finally » : ' + ($finallyErrors -join ' ; ')
        if ($null -eq $failure) {
            $failure = 'B' + $text.Substring(1)
        }
        else {
            $failure = $failure + ' ; ' + $text
        }
    }
    $watch.Stop()
    if ($cancelled) {
        $outcome = 'Cancelled'
    }
    elseif ($null -ne $failure) {
        $outcome = 'Failed'
    }
    elseif ($script:NtlStepWarnings -gt 0) {
        $outcome = 'SucceededWithWarnings'
    }
    else {
        $outcome = 'Succeeded'
    }
    if (($outcome -eq 'Succeeded' -or $outcome -eq 'SucceededWithWarnings') -and $ClosesScope) {
        Remove-NtlScope -Id $ClosesScope
        Write-NtlLog -Message ('Fermeture de la portée « ' + $ClosesScope + ' ».') -NoConsole
    }
    Add-NtlResult -Number $Number -Id $Id -Title $Title -Outcome $outcome -Failure $failure -Duration $watch.Elapsed
    $summary = 'Étape ' + $Number + '/' + $script:NtlStepCount + ' ' + (Get-NtlOutcomeText -Outcome $outcome) + ' (' + (Format-NtlDuration -Duration $watch.Elapsed) + ').'
    if ($outcome -eq 'Failed' -or $outcome -eq 'Cancelled') {
        Write-NtlLog -Message $summary -Level Error
    }
    else {
        Write-NtlLog -Message $summary -NoConsole
    }
    if ($cancelled) {
        Stop-NtlRun -Reason 'Cancelled' -Id $Id -Title $Title
        return
    }
    if ($outcome -eq 'Failed') {
        [void]$script:NtlFailedSteps.Add(@{ Number = $Number; Id = $Id; Title = $Title })
        if ($OnFailure -eq 'Abort' -and -not $ContinueOnError) {
            Stop-NtlRun -Reason 'Failed' -Id $Id -Title $Title -Failure $failure
            return
        }
        $why = 'poursuite demandée malgré les erreurs'
        if ($OnFailure -eq 'Continue') {
            $why = 'étape facultative'
        }
        Write-NtlLog -Message ('L''étape « ' + $Title + ' » [' + $Id + '] a échoué : poursuite du plan (' + $why + ').') -Level Warning
        Skip-NtlScope -Number $Number -OpensScope $OpensScope -ClosesScope $ClosesScope
    }
}

# ----- Démarrage et fin ----------------------------------------------------

function Resolve-NtlPath {
    param([string]$Path)
    return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
}

function Set-NtlRefused {
    param([string]$Message)
    $script:NtlRefused = $true
    $script:NtlExitCode = 3
    $script:NtlStopMessage = $Message
    Write-NtlLog -Message $Message -Level Error
    foreach ($step in $script:NtlSteps) {
        Add-NtlResult -Number $step['Number'] -Id $step['Id'] -Title $step['Title'] -Outcome 'NotRun'
    }
}

# Verrou commun à NTLike et à ses scripts (ExecutionOptions.MachineLockFile), rendu par Close-NtlRun : deux
# constructions simultanées chargeraient les mêmes ruches.
function Enter-NtlLock {
    if (-not $env:ProgramData) {
        return $true
    }
    try {
        $folder = [System.IO.Path]::Combine($env:ProgramData, 'NTLike')
        [void][System.IO.Directory]::CreateDirectory($folder)
        $script:NtlLock = New-Object System.IO.FileStream([System.IO.Path]::Combine($folder, 'construction.lock'), [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None, 1, [System.IO.FileOptions]::DeleteOnClose)
    }
    catch {
        # 0x80070020 (fichier tenu par un autre programme) ; 11 : même refus hors Windows.
        if (@(-2147024864, 11) -contains $_.Exception.GetBaseException().HResult) {
            return $false
        }
        Write-NtlLog -Message ('Verrou indisponible : ' + (Get-NtlErrorText $_)) -Level Warning
    }
    return $true
}

function Initialize-NtlRun {
    param([switch]$AllowPlanErrors)
    if ($LogPath) {
        try {
            $full = Resolve-NtlPath -Path $LogPath
            $parent = [System.IO.Path]::GetDirectoryName($full)
            if ($parent) {
                New-NtlRestrictedDirectory -Path $parent
            }
            $script:NtlLogPath = $full
        }
        catch {
            Write-Host ('AVERTISSEMENT : journal indisponible (' + (Get-NtlErrorText $_) + ').') -ForegroundColor Yellow
        }
    }
    if ($Transcript -and $null -ne $script:NtlLogPath) {
        try {
            Start-Transcript -LiteralPath ($script:NtlLogPath + '.transcript.txt') -Append | Out-Null
            $script:NtlTranscriptStarted = $true
        }
        catch {
            Write-NtlLog -Message ('Transcription impossible : ' + (Get-NtlErrorText $_)) -Level Warning
        }
    }
    $script:NtlTempDirectory = Resolve-NtlPath -Path $TempDirectory
    if ($SensitiveContentDirectory) {
        $script:NtlSensitiveDirectory = Resolve-NtlPath -Path $SensitiveContentDirectory
    }
    $script:NtlOutputEncoding = Get-NtlOutputEncoding
    Write-NtlLog -Message ('Début de l''exécution : ' + $script:NtlPlanTitle + ' (' + (Format-NtlCount -Count $script:NtlStepCount -Singular 'étape' -Plural 'étapes') + ').')
    if (@($script:NtlPlanErrors).Count -gt 0) {
        $details = $script:NtlPlanErrors -join ' ; '
        if (-not $AllowPlanErrors) {
            Set-NtlRefused -Message ('Le plan contient des erreurs de validation : exécution refusée (' + $details + '). Corriger le preset ou relancer avec -AllowPlanErrors.')
            return
        }
        Write-NtlLog -Message ('Exécution forcée malgré les erreurs du plan : ' + $details) -Level Warning
    }
    if (-not (Enter-NtlLock)) {
        Set-NtlRefused -Message 'Une autre construction est en cours sur cet ordinateur.'
        return
    }
    if ($StartAtStep) {
        $wanted = $StartAtStep.Trim()
        $found = $null
        foreach ($step in $script:NtlSteps) {
            if ($step['Id'] -ceq $wanted) {
                $found = $step
                break
            }
        }
        if ($null -eq $found) {
            $candidates = @($script:NtlSteps | Where-Object { $_['Id'] -eq $wanted })
            if ($candidates.Count -eq 1) {
                $found = $candidates[0]
            }
        }
        if ($null -eq $found) {
            Set-NtlRefused -Message ('Étape de reprise introuvable dans le plan : « ' + $wanted + ' ».')
            return
        }
        $open = Get-NtlEnclosingScopes -Number $found['Number']
        if ($open.Count -gt 0 -and -not $ResumeInOpenScopes) {
            $outer = $open[0]
            Set-NtlRefused -Message ('Reprise refusée : l''étape « ' + $found['Id'] + ' » se trouve dans la portée « ' + $outer['Opens'] + ' » ouverte par l''étape « ' + $outer['Id'] + ' », qui serait ignorée. Reprendre à l''étape « ' + $outer['Id'] + ' » (le retour arrière a annulé les modifications de la portée), ou certifier que l''image est toujours montée avec -ResumeInOpenScopes.')
            return
        }
        foreach ($scope in $open) {
            Write-NtlLog -Message ('Portée « ' + $scope['Opens'] + ' » considérée comme ouverte (reprise, étape d''ouverture ' + $scope['Id'] + ').')
        }
        $script:NtlStartNumber = $found['Number']
        Write-NtlLog -Message ('Reprise à l''étape ' + $found['Number'] + '/' + $script:NtlStepCount + ' : ' + $found['Title'] + ' [' + $found['Id'] + '].')
    }
    Protect-NtlWorkspace
    try {
        Resolve-NtlSensitiveContent
    }
    catch {
        Set-NtlRefused -Message (Get-NtlErrorText $_)
        return
    }
    Enable-NtlConsoleCancel
}

function Complete-NtlRun {
    if ($script:NtlStopped -or $script:NtlRefused) {
        return
    }
    if ($script:NtlScopes.Count -gt 0) {
        $ids = ($script:NtlScopes | ForEach-Object { $_['Id'] }) -join ', '
        Write-NtlLog -Message ('Portées encore ouvertes à la fin du plan (' + $ids + ') : leur retour arrière est exécuté.') -Level Warning
        Invoke-NtlRollback
    }
    $script:NtlCompleted = $true
    if ($script:NtlFailedSteps.Count -gt 0) {
        $script:NtlExitCode = 2
        $ids = ($script:NtlFailedSteps | ForEach-Object { $_['Id'] }) -join ', '
        $script:NtlStopMessage = 'Plan terminé avec ' + (Format-NtlCount -Count $script:NtlFailedSteps.Count -Singular 'étape' -Plural 'étapes') + ' en échec : ' + $ids + '.'
        $first = $script:NtlFailedSteps[0]
        $script:NtlResumeStep = Get-NtlSafeResumeStep -Number $first['Number'] -Id $first['Id']
    }
    else {
        $script:NtlExitCode = 0
    }
}

function Close-NtlRun {
    Disable-NtlConsoleCancel
    if ($script:NtlScopes.Count -gt 0) {
        Write-NtlLog -Message 'Interruption : retour arrière des portées ouvertes.' -Level Warning
        Invoke-NtlRollback
        if ($script:NtlExitCode -eq 0) {
            $script:NtlExitCode = 1
        }
    }
    if (-not $script:NtlCompleted -and -not $script:NtlRefused -and $script:NtlExitCode -eq 0) {
        $script:NtlExitCode = 1
    }
    if ($null -ne $script:NtlLock) {
        $script:NtlLock.Dispose()
    }
    $script:NtlRunWatch.Stop()
    Write-NtlLog -Message ''
    Write-NtlLog -Message 'Résumé :'
    foreach ($result in $script:NtlResults) {
        $line = '  ' + $result['Number'] + '. [' + (Get-NtlOutcomeText -Outcome $result['Outcome']) + '] ' + $result['Title'] + ' [' + $result['Id'] + ']'
        if ($result['Outcome'] -ne 'Skipped' -and $result['Outcome'] -ne 'NotRun') {
            $line += ' (' + (Format-NtlDuration -Duration $result['Duration']) + ')'
        }
        Write-NtlLog -Message $line
    }
    foreach ($text in $script:NtlRollbackErrors) {
        Write-NtlLog -Message $text -Level Error
    }
    switch ($script:NtlExitCode) {
        0 {
            $status = 'succès'
            if ($script:NtlWarnings -gt 0) {
                $status = 'succès avec avertissements'
            }
        }
        2 { $status = 'terminé avec des étapes en échec' }
        3 { $status = 'exécution refusée' }
        default {
            $status = 'échec'
            if ($script:NtlCancelRequested) {
                $status = 'annulée'
            }
        }
    }
    $message = 'Fin de l''exécution : ' + $status + ' en ' + (Format-NtlDuration -Duration $script:NtlRunWatch.Elapsed)
    if ($script:NtlWarnings -gt 0) {
        $message += ', ' + (Format-NtlCount -Count $script:NtlWarnings -Singular 'avertissement' -Plural 'avertissements')
    }
    if ($script:NtlRebootRequired) {
        $message += ', redémarrage requis'
    }
    $message += '.'
    if ($script:NtlStopMessage) {
        $message += ' ' + $script:NtlStopMessage
    }
    if ($script:NtlExitCode -eq 0) {
        Write-NtlLog -Message $message
    }
    else {
        Write-NtlLog -Message $message -Level Error
    }
    if ($script:NtlResumeStep -and $script:NtlExitCode -ne 0) {
        Write-NtlLog -Message ('Point de reprise conseillé : -StartAtStep ''' + $script:NtlResumeStep + '''')
    }
    if ($script:NtlTranscriptStarted) {
        try {
            Stop-Transcript | Out-Null
        }
        catch {
        }
    }
}
