<#
.SYNOPSIS
  Prépare un serveur WDS autonome (-Install), puis contrôle que NTLike y a bien importé ses images (-Check) et remplace celle de démarrage.
.PARAMETER Iso
  Image construite : son boot.wim remplace celui que WDS sert déjà.
.PARAMETER Scripts
  Dossier des scripts d'import écrits par NTLike (Output\WDS).
#>
[CmdletBinding()]
param(
    [switch] $Install,
    [switch] $Check,
    [string] $RemoteInstall = 'D:\RemoteInstall',
    [string] $Preset,
    [string] $Iso,
    [string] $Scripts,
    [string] $WorkDirectory,
    [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if ($Install) {
    Write-Section 'Installation de WDS'
    $result = Install-WindowsFeature WDS -IncludeManagementTools
    Write-Host ('Rôle installé : {0}, redémarrage nécessaire : {1}' -f $result.Success, $result.RestartNeeded)
    $code = Invoke-Logged "$env:SystemRoot\System32\wdsutil.exe" @('/Verbose', '/Initialize-Server', "/RemInst:$RemoteInstall", '/Standalone')
    Write-Host "wdsutil : code $code"
    & "$env:SystemRoot\System32\wdsutil.exe" /Start-Server | Write-Host
    Get-Service WDSServer | Format-Table Name, Status, StartType -AutoSize | Out-String | Write-Host
}
if ($Check) {
    Write-Section 'Images présentes dans WDS'
    $options = ([IO.File]::ReadAllText($Preset, (New-Object System.Text.UTF8Encoding $false)) | ConvertFrom-Json).deployment.wds
    $installImages = @(Get-WdsInstallImage -ErrorAction SilentlyContinue)
    $bootImages = @(Get-WdsBootImage -ErrorAction SilentlyContinue)
    $installImages | Format-List ImageName, Name, ImageGroup, FileName, Version, Architecture, Enabled | Out-String | Write-Host
    $bootImages | Format-List ImageName, Name, FileName, Version, Architecture, Enabled | Out-String | Write-Host
    Confirm-That "Image d'installation importée dans le groupe $($options.imageGroup)" { @($installImages | Where-Object { $_.ImageGroup -eq $options.imageGroup -and ($_.Name -eq $options.installImageName -or $_.ImageName -eq $options.installImageName) }).Count -eq 1 }
    Confirm-That "Image de démarrage importée" { @($bootImages | Where-Object { $_.Name -eq $options.bootImageName -or $_.ImageName -eq $options.bootImageName }).Count -eq 1 }

    if ($Iso -and $Scripts) {
        Write-Section 'Remplacement'
        # L'image d'installation n'est pas remplacée pour de vrai : ses deux imports prendraient une demi-heure.
        [void](New-Item -ItemType Directory -Path $WorkDirectory -Force)
        $wrong = Join-Path $WorkDirectory 'illisible.wim'
        [IO.File]::WriteAllText($wrong, "Ceci n'est pas une image.")
        $fresh = Join-Path $WorkDirectory 'boot.wim'
        $disk = Mount-DiskImage -ImagePath $Iso -PassThru
        try { Copy-Item -LiteralPath (Join-Path "$(($disk | Get-Volume).DriveLetter):\" 'sources\boot.wim') -Destination $fresh -Force }
        finally { [void](Dismount-DiskImage -ImagePath $Iso) }
        (Get-Item -LiteralPath $fresh).IsReadOnly = $false

        function Get-Served([string] $Kind) {
            $images = if ($Kind -eq 'démarrage') { Get-WdsBootImage -ErrorAction SilentlyContinue } else { Get-WdsInstallImage -ErrorAction SilentlyContinue }
            @($images | ForEach-Object { '{0} : {1} ({2})' -f $Kind, (@($_.ImageName, $_.Name) | Where-Object { $_ } | Select-Object -First 1), $_.FileName } | Sort-Object) -join ' ; '
        }
        function Import-Again([string] $Name, [string[]] $Arguments) {
            Invoke-Logged "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" (@('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $Scripts $Name)) + $Arguments)
        }

        $refused = @(
            @{ Label = "Sans -Replace, l'image de démarrage en place est gardée"; Kind = 'démarrage'; Script = 'Import-NtlikeBootImage.ps1'; Arguments = @('-ImagePath', $fresh) }
            @{ Label = "Nouvelle image de démarrage illisible : l'ancienne reste servie"; Kind = 'démarrage'; Script = 'Import-NtlikeBootImage.ps1'; Arguments = @('-ImagePath', $wrong, '-Replace') }
            @{ Label = "Nouvelle image d'installation illisible : l'ancienne reste servie"; Kind = 'installation'; Script = 'Import-NtlikeInstallImage.ps1'; Arguments = @('-ImagePath', $wrong, '-Replace') }
        )
        foreach ($case in $refused) {
            $before = Get-Served $case.Kind
            $code = Import-Again $case.Script $case.Arguments
            $after = Get-Served $case.Kind
            Confirm-That $case.Label { if ($code -eq 0) { 'import accepté' } elseif (-not $before -or $after -ne $before) { "avant : $before ; après : $after" } else { $true } } "code $code ; $after"
        }

        $before = Get-Served 'démarrage'
        $name = "$($options.bootImageName) bis"
        $code = Import-Again 'Import-NtlikeBootImage.ps1' @('-ImagePath', $fresh, '-ImageName', $name, '-Replace')
        $after = Get-Served 'démarrage'
        # Même fichier, nouveau nom : rien ne reste de l'ancienne image ni de l'import provisoire.
        Confirm-That 'Image de démarrage remplacée' { if ($code -ne 0) { "code $code" } elseif ($after -ne $before.Replace(" : $($options.bootImageName) (", " : $name (")) { "avant : $before ; après : $after" } else { $true } } $after
    }
    exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds'))
}
