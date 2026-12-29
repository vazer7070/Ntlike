<#
.SYNOPSIS
  Essaie le relevé du matériel, la couverture des pilotes, leur signature et leur export sur un vrai Windows : une ligne par contrôle.
.DESCRIPTION
  1. Relève le matériel de cet ordinateur avec ntlike.exe et avec le script exporté (Windows PowerShell 5.1), et le compare à Windows ; importe
     les listes de pnputil, de Get-PnpDevice et de msinfo32.
  2. Copie les ruches de ce Windows et demande à NTLike quel pilote chaque périphérique recevrait : ce doit être celui que Windows a choisi.
  3. Exporte les pilotes tiers de cet ordinateur et compare leurs signatures à celles que Windows lit.
  4. Avec -Image : couverture contre l'image d'origine, WinPE et WinRE, puis avec les pilotes exportés ; les ajoute pour de bon à une copie de
     l'image et vérifie que l'image finie les annonce. Rien n'est enregistré.
  Console administrateur. Durée : 5 minutes, 20 à 30 avec -Image. Code de sortie : 0, ou 1 après un échec.
.EXAMPLE
  .\Test-Drivers.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -WorkDirectory D:\pilotes
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    # ISO de Windows : chemin ou adresse https. Absente : les contrôles qui en dépendent sont marqués « ignoré ».
    [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\pilotes',
    [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$scratch = Join-Path $WorkDirectory 'temporaire'
$lists = Join-Path $WorkDirectory 'listes'
$mount = Join-Path $WorkDirectory 'montage'
$exported = Join-Path $WorkDirectory 'exportes'
$list = Join-Path $lists 'poste.materiel.json'
New-Item -ItemType Directory -Force -Path $scratch, $lists, $mount, $ReportDirectory | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding $false

# Lance ntlike et rend son code, sa sortie et ses messages, séparés.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $scratch 'erreurs.txt'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    [pscustomobject]@{ Code = $code; Text = $lines -join [Environment]::NewLine; Errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim() }
}

function Read-Json([string] $Path) { Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json }

# Périphériques d'une image, tels que la couverture les rend. Le code 10 dit seulement qu'il en manque.
function Get-Coverage([string[]] $Options, [string] $Name) {
    $answer = Invoke-Program (@('drivers', 'coverage', '--hardware', $list, '--json') + $Options)
    if (0, 10 -notcontains $answer.Code) { throw "code $($answer.Code) : $($answer.Errors)" }
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "couverture-$Name.json"), $answer.Text, $utf8)
    $models = $answer.Text | ConvertFrom-Json
    @(@($models)[0].images)[0].devices
}

function Format-List([string[]] $Items) {
    $text = (@($Items) | Select-Object -First 15) -join ', '
    if (@($Items).Count -gt 15) { $text += ", et $(@($Items).Count - 15) autres" }
    $text
}

try {
    Write-Section 'Matériel de cet ordinateur'
    $answer = Invoke-Program @('drivers', 'hardware', 'export', '--output', $list)
    Confirm-Equal 'Relevé par ntlike' 0 $answer.Code
    $computer = @((Read-Json $list).computers)[0]
    $system = Get-CimInstance Win32_ComputerSystem
    Confirm-Equal 'Fabricant et modèle' "$($system.Manufacturer) / $($system.Model)" "$($computer.manufacturer) / $($computer.model)"

    $windows = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.HardwareID })
    $devices = @($computer.devices)
    Write-Host "Périphériques : $($devices.Count) relevés, $($windows.Count) branchés selon Windows"
    Confirm-That 'Aucun périphérique branché oublié' {
        $known = @($devices | ForEach-Object { $_.instanceId })
        $missing = @($windows | Where-Object { $known -notcontains $_.PNPDeviceID } | ForEach-Object { $_.PNPDeviceID })
        if ($missing.Count) { "manque : $(Format-List $missing)" } else { $true }
    } "$($windows.Count) périphériques"
    Confirm-That 'Identifiants dans l''ordre de Windows' {
        $wrong = @(foreach ($device in $windows) {
                $mine = $devices | Where-Object { $_.instanceId -eq $device.PNPDeviceID } | Select-Object -First 1
                if ($mine -and (($mine.hardwareIds -join '|') -ne (@($device.HardwareID) -join '|'))) { $device.PNPDeviceID }
            })
        if ($wrong.Count) { "différents : $(Format-List $wrong)" } else { $true }
    }
    $disks = @(Get-Disk | Sort-Object Number)
    Confirm-Equal 'Disques' (($disks | ForEach-Object { "$($_.Number):$($_.Size)" }) -join ' ') ((@($computer.disks) | ForEach-Object { "$($_.number):$($_.sizeBytes)" }) -join ' ')
    Confirm-Equal 'Disques non amovibles' (@($disks | Where-Object { 'USB', '1394', 'SD', 'File Backed Virtual' -notcontains $_.BusType }).Count) (@($computer.disks | Where-Object { -not $_.isRemovable }).Count)

    Write-Section 'Script et listes d''autres outils'
    $script = Join-Path $scratch 'Export-NtlikeHardware.ps1'
    $other = Join-Path $lists 'script.materiel.json'
    $answer = Invoke-Program @('drivers', 'hardware', 'script', '--output', $script, '--force')
    Confirm-Equal 'Script écrit' 0 $answer.Code
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Path $other | Out-Host
    Confirm-That 'Le script donne la même liste sous Windows PowerShell 5.1' {
        $second = @((Read-Json $other).computers)[0]
        $difference = @(Compare-Object @($devices | ForEach-Object { $_.instanceId }) @($second.devices | ForEach-Object { $_.instanceId }))
        if ($difference.Count) { "différence : $(Format-List @($difference | ForEach-Object { $_.InputObject }))" } else { $true }
    }

    # Les noms des colonnes et des balises de pnputil ne sont pas documentés : le fichier reste dans le rapport quand l'import échoue.
    $build = [Environment]::OSVersion.Version.Build
    $sources = @(
        @{ Name = 'pnputil, texte'; File = 'pnputil.txt'; Minimum = 19041; Arguments = @('/enum-devices', '/connected', '/ids', '/drivers') }
        @{ Name = 'pnputil, XML'; File = 'pnputil.xml'; Minimum = 22000; Arguments = @('/enum-devices', '/connected', '/ids', '/drivers', '/format', 'xml') }
        @{ Name = 'pnputil, CSV'; File = 'pnputil.csv'; Minimum = 22000; Arguments = @('/enum-devices', '/connected', '/ids', '/drivers', '/format', 'csv') }
        @{ Name = 'Get-PnpDevice, CSV'; File = 'pnpdevice.csv'; Minimum = 0 }
        @{ Name = 'msinfo32'; File = 'systeme.nfo'; Minimum = 0 }
    )
    foreach ($source in $sources) {
        $file = Join-Path $lists $source.File
        if ($build -lt $source.Minimum) { Add-Check "Import : $($source.Name)" 'IGNORE' "Windows $build"; continue }
        if ($source.File -eq 'systeme.nfo') { Start-Process msinfo32.exe -ArgumentList '/nfo', "`"$file`"" -Wait }
        elseif ($source.Arguments) { [IO.File]::WriteAllLines($file, [string[]]@(& pnputil.exe $source.Arguments), $utf8) }
        else { Get-PnpDevice -PresentOnly | Export-Csv -LiteralPath $file -NoTypeInformation -Encoding utf8 }
        if (-not (Test-Path -LiteralPath $file)) { Add-Check "Import : $($source.Name)" 'IGNORE' 'aucun fichier produit'; continue }
        $result = Join-Path $scratch ($source.File + '.materiel.json')
        $answer = Invoke-Program @('drivers', 'hardware', 'import', $file, '--output', $result, '--force')
        Copy-Item -LiteralPath $file -Destination $ReportDirectory -Force
        Confirm-That "Import : $($source.Name)" {
            if ($answer.Code -ne 0) { return "code $($answer.Code) : $($answer.Errors)" }
            $found = @(@((Read-Json $result).computers)[0].devices | ForEach-Object { $_.instanceId })
            # msinfo32 ne nomme pas les périphériques logiciels : seuls les bus matériels comptent.
            $expected = @($windows | Where-Object { $_.PNPDeviceID -match '^(PCI|USB|ACPI|VMBUS|HDAUDIO|HID)\\' } | ForEach-Object { $_.PNPDeviceID })
            $missing = @($expected | Where-Object { $found -notcontains $_ })
            if ($missing.Count * 20 -gt $expected.Count) { "$($missing.Count) absents sur $($expected.Count) : $(Format-List $missing)" } else { $true }
        }
    }

    Write-Section 'Choix de NTLike et choix de Windows'
    # Les ruches ouvertes ne se copient pas : reg save les enregistre dans un dossier qui a la forme d'une image.
    $live = Join-Path $WorkDirectory 'ce-windows'
    $config = Join-Path $live 'Windows\System32\config'
    Remove-Item -LiteralPath $live -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $config | Out-Null
    foreach ($hive in 'SYSTEM', 'SOFTWARE', 'DRIVERS') {
        & reg.exe save "HKLM\$hive" (Join-Path $config $hive) /y 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { Copy-Item -LiteralPath "$env:SystemRoot\System32\config\$hive" -Destination $config -Force -ErrorAction SilentlyContinue }
        Confirm-That "Ruche $hive copiée" { Test-Path -LiteralPath (Join-Path $config $hive) }
    }
    $thirdParty = @(Get-WindowsDriver -Online)
    $published = @{}
    foreach ($driver in $thirdParty) { $published[[string]$driver.Driver] = Split-Path -Leaf $driver.OriginalFileName }
    $coverage = @(Get-Coverage @('--mounted', $live, '--built') 'ce-windows')
    $compared = 0
    $different = @(foreach ($device in $devices) {
            if (-not $device.isPresent -or -not $device.driverInf) { continue }
            $first = @(@($device.hardwareIds) + @($device.compatibleIds))[0]
            $mine = $coverage | Where-Object { @($_.ids)[0] -eq $first } | Select-Object -First 1
            if (-not $mine) { continue }
            $compared++
            $names = @([string]$device.driverInf, [string]$published[[string]$device.driverInf]) | Where-Object { $_ }
            if (-not $mine.driver -or $names -notcontains $mine.driver.infName) {
                "$($device.name) [$first] : Windows $($names -join ' = '), NTLike $(if ($mine.driver) { "$($mine.driver.infName) $($mine.driver.rank)" } else { 'aucun' })"
            }
        })
    $different | ForEach-Object { Write-Host "  - $_" }
    Confirm-That 'Assez de périphériques comparés' { $compared -ge 10 } "$compared périphériques"
    Confirm-That 'Même pilote que Windows' { if ($different.Count) { "$($different.Count) sur $compared : $(Format-List $different)" } else { $true } } "$compared périphériques"
    Confirm-That 'Aucun périphérique sans pilote, sauf ceux de Windows (code 28)' {
        $open = @($windows | Where-Object { $_.ConfigManagerErrorCode -eq 28 } | ForEach-Object { @($_.HardwareID)[0] })
        $extra = @($coverage | Where-Object { $_.isPresent -and $_.state -eq 'missing' -and $open -notcontains @($_.ids)[0] } | ForEach-Object { "$($_.name) [$(@($_.ids)[0])]" })
        # Un périphérique peut fonctionner sans pilote (pilote nul, périphérique brut) : Windows ne lui donne alors aucun .inf.
        $extra = @($extra | Where-Object { $line = $_; -not ($devices | Where-Object { -not $_.driverInf -and $line -like "*$(@($_.hardwareIds)[0])*" }) })
        if ($extra.Count) { Format-List $extra } else { $true }
    }

    Write-Section 'Export et signature des pilotes tiers'
    Remove-Item -LiteralPath $exported -Recurse -Force -ErrorAction SilentlyContinue
    if ($thirdParty.Count -eq 0) { Add-Check 'Export des pilotes de cet ordinateur' 'IGNORE' 'aucun pilote tiers' }
    else {
        $answer = Invoke-Program @('drivers', 'export', '--output', $exported, '--json')
        [IO.File]::WriteAllText((Join-Path $ReportDirectory 'export.json'), $answer.Text, $utf8)
        Confirm-Equal 'Export des pilotes de cet ordinateur' 0 $answer.Code
        $answer = $answer.Text | ConvertFrom-Json
        Confirm-Equal 'Un pilote exporté par pilote tiers' $thirdParty.Count @($answer.drivers).Count
        Confirm-That 'Rangés par classe' { @(Get-ChildItem -LiteralPath $exported -File).Count -eq 0 -and @(Get-ChildItem -LiteralPath $exported -Directory).Count -gt 0 } (@(Get-ChildItem -LiteralPath $exported -Directory).Name -join ', ')
        $answer = Invoke-Program @('drivers', 'signature', $exported, '--json')
        [IO.File]::WriteAllText((Join-Path $ReportDirectory 'signatures.json'), $answer.Text, $utf8)
        $signatures = $answer.Text | ConvertFrom-Json
        Confirm-That 'Mêmes signatures que Windows' {
            $wrong = @(foreach ($driver in $signatures) {
                    $state = (Get-AuthenticodeSignature -LiteralPath $driver.path).Status
                    $mine = 'microsoft', 'attestation', 'vendor' -contains $driver.signature
                    if ($mine -ne ($state -eq 'Valid')) { "$(Split-Path -Leaf $driver.path) : Windows $state, NTLike $($driver.signature) $($driver.reason)" }
                })
            if ($wrong.Count) { Format-List $wrong } else { $true }
        } "$(@($signatures).Count) pilotes : $(($signatures | Group-Object signature | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', ')"
    }

    Write-Section 'Image de Windows'
    if (-not $Image) { Add-Check 'Couverture contre une image' 'IGNORE' 'sans -Image' }
    else {
        if ($Image -match '^https://') { $local = Join-Path $WorkDirectory 'source.iso'; Save-Download $Image $local; $Image = $local }
        $drive = (Mount-DiskImage -ImagePath $Image -PassThru | Get-Volume).DriveLetter
        $boot = "${drive}:\sources\boot.wim"
        $source = @("${drive}:\sources\install.wim", "${drive}:\sources\install.esd") | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        $copy = Join-Path $scratch 'install.wim'
        # Une seule édition, dans un fichier modifiable.
        Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue
        Export-WindowsImage -SourceImagePath $source -SourceIndex $Index -DestinationImagePath $copy -CompressionType fast | Out-Null
        $added = @($thirdParty | ForEach-Object { Split-Path -Leaf $_.OriginalFileName })
        $served = @($devices | Where-Object { $_.isPresent -and $published[[string]$_.driverInf] } | ForEach-Object { @($_.hardwareIds)[0] })

        foreach ($part in @(@{ Name = 'bootWinPE'; File = $boot; Index = 1 }, @{ Name = 'bootSetup'; File = $boot; Index = 2 }, @{ Name = 'install'; File = $copy; Index = 1 })) {
            Mount-WindowsImage -ImagePath $part.File -Index $part.Index -Path $mount -ReadOnly:($part.File -eq $boot) | Out-Null
            try {
                $inbox = @(Get-WindowsDriver -Path $mount -All | Where-Object Inbox | ForEach-Object { Split-Path -Leaf $_.OriginalFileName }) | Sort-Object -Unique
                $coverage = @(Get-Coverage @('--mounted', $mount, '--image', $part.Name) $part.Name)
                Write-Host ("$($part.Name) : " + (($coverage | Group-Object state | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', '))
                Confirm-That "$($part.Name) : rien à vérifier" { @($coverage | Where-Object state -eq 'unknown').Count -eq 0 } "$($coverage.Count) périphériques"
                Confirm-That "$($part.Name) : les pilotes annoncés sont dans l'image" {
                    $wrong = @($coverage | Where-Object { $_.driver -and $inbox -notcontains $_.driver.infName } | ForEach-Object { "$($_.name) : $($_.driver.infName)" })
                    if ($wrong.Count) { Format-List $wrong } else { $true }
                }
                if ($part.Name -ne 'install' -or $thirdParty.Count -eq 0) { continue }

                # Avec les pilotes de cet ordinateur : tout périphérique qu'ils servent ici doit être couvert.
                $with = @(Get-Coverage @('--mounted', $mount, '--drivers', $exported) 'install-avec-pilotes')
                $open = @($with | Where-Object { $served -contains @($_.ids)[0] -and $_.state -eq 'missing' } | ForEach-Object { $_.name })
                Confirm-That 'Les pilotes exportés couvrent leurs périphériques' { if ($open.Count) { Format-List $open } else { $true } } "$($served.Count) périphériques"
                $promised = @($with | Where-Object { $_.driver -and $added -contains $_.driver.infName })

                Add-WindowsDriver -Path $mount -Driver $exported -Recurse | Out-Null
                Copy-Item -LiteralPath (Join-Path $mount 'Windows\System32\config\DRIVERS') -Destination (Join-Path $scratch 'DRIVERS.hiv') -Force
                & reg.exe load 'HKLM\ESSAI_PILOTES' (Join-Path $scratch 'DRIVERS.hiv') 2>&1 | Out-Null
                $indexed = @(& reg.exe query 'HKLM\ESSAI_PILOTES\DriverDatabase\DeviceIds' /s /f 'oem*.inf' /v 2>$null | Select-String 'oem\d+\.inf').Count
                & reg.exe unload 'HKLM\ESSAI_PILOTES' 2>&1 | Out-Null
                Write-Host "Identifiants écrits par DISM pour les pilotes ajoutés : $indexed (0 : NTLike lit les .inf du magasin)"

                $built = @(Get-Coverage @('--mounted', $mount, '--image', 'install', '--built') 'install-finie')
                Confirm-That 'L''image finie tient ce que la couverture avait promis' {
                    $wrong = @(foreach ($device in $promised) {
                            $now = $built | Where-Object { @($_.ids)[0] -eq @($device.ids)[0] } | Select-Object -First 1
                            $name = if ($now.driver) { [string]$now.driver.infName } else { 'aucun' }
                            if ($name -match '^oem\d+\.inf$') { $name = Split-Path -Leaf (Get-WindowsDriver -Path $mount -Driver $name | Select-Object -First 1).OriginalFileName }
                            if ($name -ne $device.driver.infName) { "$($device.name) : $($device.driver.infName) promis, $name" }
                        })
                    if ($wrong.Count) { Format-List $wrong } else { $true }
                } "$($promised.Count) périphériques"
            }
            finally {
                [GC]::Collect(); [GC]::WaitForPendingFinalizers()
                Dismount-WindowsImage -Path $mount -Discard | Out-Null
            }
        }
    }
}
catch { Add-Check 'Déroulement' 'ECHEC' "$($_.Exception.Message) ($($_.InvocationInfo.ScriptLineNumber))" }
finally {
    if ($Image -and (Test-Path -LiteralPath $Image)) { Dismount-DiskImage -ImagePath $Image -ErrorAction SilentlyContinue | Out-Null }
    Copy-Item -Path (Join-Path $lists '*.json') -Destination $ReportDirectory -Force -ErrorAction SilentlyContinue
}
exit $(if ((Save-Checks $ReportDirectory 'pilotes') -gt 0) { 1 } else { 0 })
