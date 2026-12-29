<#
.SYNOPSIS
  Essaie « ntlike trial » sur un vrai Hyper-V, avec une image que NTLike vient de construire.
.DESCRIPTION
  1. « trial host » dit que Hyper-V est prêt.
  2. Construit une ISO qui s'installe sans personne : nom, compte, un retrait, un service, un réglage, une commande.
  3. Deux machines qui ne sont pas à NTLike, dont une au nom trompeur, ne doivent changer à aucun moment.
  4. « trial run » : installation normale, puis coupure de courant. Tout doit être conforme (code 0).
  5. « trial run » : deux disques, avec un preset qui demande autre chose que l'image. Code 10, et seulement ces contrôles en échec.
  6. Un essai tué en route laisse sa machine ; « trial clean » l'efface.
  7. « trial compare » voit que le second essai est moins bon (code 10).
  À lancer en administrateur sur une machine d'essai avec Hyper-V et 60 Go libres. Durée : une heure et demie à deux heures ; 60 minutes
  avec -Quick (étapes 1 à 4, sans coupure, et 6).
.EXAMPLE
  .\Test-Trial.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -WorkDirectory D:\essai
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [string] $WorkDirectory = 'D:\essai',
    [int] $Index = 1,
    [int] $MemoryMegabytes = 4096,
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$report = Join-Path $WorkDirectory 'rapport'
$workspace = Join-Path $WorkDirectory 'travail'
$iso = Join-Path $WorkDirectory 'poste.iso'
$prefix = 'NTLike-Essai-'
$others = @('autre-machine', ($prefix + 'leurre'))
New-Item -ItemType Directory -Force -Path $WorkDirectory, $report | Out-Null
if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
if ($env:GITHUB_ACTIONS) { Write-Host "::add-mask::$env:NTLIKE_ESSAI_MOTDEPASSE" }
if ($Image -match '^https://') {
    $local = Join-Path $WorkDirectory 'source.iso'
    if (-not (Test-Path -LiteralPath $local)) { Save-Download $Image $local }
    $Image = $local
}

function New-TrialPreset([Parameter(Mandatory)] [string] $File, [string] $Computer = 'ESSAI-VM', [object[]] $Services = @(@{ name = 'SysMain'; startMode = 'disabled' })) {
    $password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE' }
    $preset = @{
        schemaVersion = 1
        name = 'Essai en machine virtuelle'
        components = @{ removeAppx = @('Microsoft.MicrosoftSolitaireCollection*') }
        services = @{ changes = $Services }
        postSetup = @{ software = @(@{ name = 'Commande'; kind = 'command'; arguments = 'echo fait> C:\fait.txt'; phase = 'setupComplete' }) }
        unattend = @{
            enabled = $true; writeToMedia = $true; uiLanguage = 'fr-FR'; inputLocale = '040c:0000040c'; systemLocale = 'fr-FR'; userLocale = 'fr-FR'; timeZone = 'Romance Standard Time'
            editionIndex = $Index; diskLayout = 'uefiGptWithRecovery'; wipeDisk = $true
            computerNameMode = 'fixed'; computerName = $Computer
            localAccounts = @(@{ name = 'Testeur'; password = $password; isAdministrator = $true })
        }
        trial = @{ memoryMb = $MemoryMegabytes; timeoutMinutes = 75 }
    }
    $path = Join-Path $WorkDirectory $File
    [IO.File]::WriteAllText($path, ($preset | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding $false))
    $path
}

# Machines de NTLike : son nom et sa marque. Le leurre n'a que le nom.
function Get-TrialMachine { @(Get-VM | Where-Object { $_.Name.StartsWith($prefix) -and $others -notcontains $_.Name }) }

# Ce qu'un nettoyage trop large changerait.
function Get-OthersState {
    @(foreach ($name in $others) {
        $machine = Get-VM -Name $name -ErrorAction SilentlyContinue
        if ($machine) { '{0} {1} {2} {3}' -f $name, $machine.Id, $machine.State, (@(Get-VMHardDiskDrive -VMName $name | ForEach-Object { (Get-Item -LiteralPath $_.Path).LastWriteTimeUtc.Ticks }) -join ' ') }
        else { "$name absente" }
    }) + @(Get-VMSwitch | Sort-Object Name | ForEach-Object { "commutateur $($_.Name)" }) -join "`n"
}

function Read-Trial([Parameter(Mandatory)] [string] $File) {
    if (-not (Test-Path -LiteralPath $File)) { throw "Rapport absent : $File" }
    [IO.File]::ReadAllText($File) | ConvertFrom-Json
}

function Get-FailedCheck($Trial) { @($Trial.results | ForEach-Object { $_.checks } | Where-Object { $_.state -eq 'failed' } | ForEach-Object { "$($_.section) / $($_.name) : $($_.actual)" }) }

# Essai jusqu'au bout ; rend son rapport.
function Invoke-Trial([Parameter(Mandatory)] [string] $Label, [Parameter(Mandatory)] [string] $Preset, [Parameter(Mandatory)] [string[]] $Scenarios, [Parameter(Mandatory)] [int] $Expected) {
    $file = Join-Path $report "$Label.json"
    $arguments = @('trial', 'run', $Preset, $iso, '--workspace', $workspace, '-o', $file)
    foreach ($scenario in $Scenarios) { $arguments += @('--scenario', $scenario) }
    $log = Join-Path $report "$Label.txt"
    $code = Invoke-Logged $Program $arguments -LogFile $log
    Confirm-Equal "Code de l'essai, $Label" $Expected $code
    Confirm-That "Mot de passe absent du rapport et de la sortie, $Label" { -not ([IO.File]::ReadAllText($file) + [IO.File]::ReadAllText($log)).Contains($env:NTLIKE_ESSAI_MOTDEPASSE) }
    Confirm-Equal "Machines restantes, $Label" 0 (Get-TrialMachine).Count
    $trial = Read-Trial $file
    $null = Invoke-Logged $Program @('trial', 'show', $trial.id, '--workspace', $workspace, '-o', (Join-Path $report "$Label.html")) -Quiet
    $trial
}

$before = $null
try {
    Write-Section 'Hyper-V'
    Confirm-Equal 'ntlike trial host' 0 (Invoke-Logged $Program @('trial', 'host', '--workspace', $workspace))
    foreach ($name in $others) {
        $disk = Join-Path $WorkDirectory "$name.vhdx"
        New-VHD -Path $disk -SizeBytes 1GB -Dynamic | Out-Null
        New-VM -Name $name -Generation 2 -MemoryStartupBytes 512MB -VHDPath $disk | Out-Null
        Set-VM -Name $name -Notes 'Pas à NTLike' -CheckpointType Disabled
    }
    $before = Get-OthersState
    $before | Write-Host

    Write-Section 'Construction'
    $preset = New-TrialPreset 'poste.ntlike.json'
    $code = Invoke-Logged $Program @('build', $preset, '--source', $Image, '--index', "$Index", '--iso', $iso, '--workspace', $workspace, '--yes') -LogFile (Join-Path $report 'construction.txt')
    Confirm-Equal 'ntlike build' 0 $code
    if (-not (Test-Path -LiteralPath $iso)) { throw 'Aucune ISO à essayer.' }

    Write-Section 'Essai conforme'
    $scenarios = if ($Quick) { @('normal') } else { @('normal', 'powerCut') }
    $good = Invoke-Trial 'conforme' $preset $scenarios 0
    Confirm-That 'Aucun contrôle en échec' { $failed = Get-FailedCheck $good; if ($failed.Count) { $failed -join "`n" } else { $true } }
    Confirm-Equal 'Scénarios joués' ($scenarios -join ', ') (@($good.results | ForEach-Object { $_.scenario }) -join ', ')
    foreach ($result in $good.results) {
        Confirm-That "Contrôlé dans la machine, $($result.scenario)" { "$($result.reading)" -eq 'dans la machine' } "$($result.reading), $($result.system), $(@($result.checks).Count) contrôles"
        Confirm-That "Nom contrôlé, $($result.scenario)" { @($result.checks | Where-Object { $_.actual -eq 'ESSAI-VM' -and $_.state -eq 'right' }).Count -ge 1 }
        Confirm-That "Captures gardées, $($result.scenario)" { @($result.moments | Where-Object { $_.screen }).Count -ge 2 }
    }
    Confirm-Equal 'Autres machines et commutateurs intacts' $before (Get-OthersState)

    if (-not $Quick) {
        Write-Section 'Essai en échec : l''image n''a pas ce que ce preset demande'
        $other = New-TrialPreset 'autre.ntlike.json' 'ESSAI-AUTRE' @(@{ name = 'SysMain'; startMode = 'disabled' }, @{ name = 'Spooler'; startMode = 'disabled' })
        $bad = Invoke-Trial 'echec' $other @('twoDisks') 10
        $failed = Get-FailedCheck $bad
        $failed | Write-Host
        Confirm-That 'Le nom et le service sont vus' { [bool]($failed -match 'ESSAI-VM') -and [bool]($failed -match 'Spooler|spouleur') }
        Confirm-Equal 'Rien d''autre en échec' 2 $failed.Count
        Confirm-That 'Second disque intact' { @($bad.results[0].checks | Where-Object { $_.name -match 'disque' -and $_.state -eq 'right' }).Count -ge 1 }
        Confirm-Equal 'ntlike trial compare' 10 (Invoke-Logged $Program @('trial', 'compare', $good.id, $bad.id, '--workspace', $workspace, '-o', (Join-Path $report 'comparaison.html')))
    }

    Write-Section 'Essai tué en route'
    $process = Start-Process -FilePath $Program -ArgumentList "trial run `"$preset`" `"$iso`" --workspace `"$workspace`"" -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $report 'coupe.txt') -RedirectStandardError (Join-Path $report 'coupe-erreurs.txt')
    $limit = (Get-Date).AddMinutes(10)
    while ((Get-Date) -lt $limit -and -not $process.HasExited -and -not (Get-TrialMachine | Where-Object State -eq 'Running')) { Start-Sleep -Seconds 5 }
    Confirm-Equal 'Un second programme laisse l''essai en cours' 0 (Invoke-Logged $Program @('trial', 'clean', '--workspace', $workspace))
    Confirm-Equal 'Machine de l''essai en cours' 1 (Get-TrialMachine).Count
    Start-Sleep -Seconds 60
    Stop-Process -Id $process.Id -Force
    $process.WaitForExit()
    Confirm-Equal 'Machine laissée par la coupure' 1 (Get-TrialMachine).Count
    Confirm-Equal 'ntlike trial clean' 0 (Invoke-Logged $Program @('trial', 'clean', '--workspace', $workspace))
    Confirm-Equal 'Machines restantes' 0 (Get-TrialMachine).Count
    Confirm-That 'Disques effacés' { $left = @(Get-ChildItem -LiteralPath $workspace -Recurse -Include '*.vhdx', '*.avhdx', 'essai.json' -File); if ($left.Count) { $left.FullName -join "`n" } else { $true } }
    Confirm-Equal 'Autres machines et commutateurs intacts' $before (Get-OthersState)
    Confirm-That 'ISO intacte' { -not (Get-DiskImage -ImagePath $iso).Attached }
}
catch { Add-Check 'Essai de « ntlike trial »' 'ECHEC' "$($_.Exception.Message) ($($_.InvocationInfo.ScriptLineNumber))" }
finally {
    foreach ($name in $others) { Get-VM -Name $name -ErrorAction SilentlyContinue | Remove-VM -Force }
}
$failures = Save-Checks $report 'essai'
exit [Math]::Min(1, $failures)
