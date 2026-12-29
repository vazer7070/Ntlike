<#
.SYNOPSIS
  Essaie sur une vraie image les fonctions protégées, les liens entre composants et le nettoyage des applications : une ligne par contrôle.
.DESCRIPTION
  1. Monte l'image, compare les liens lus par NTLike avec le registre et les manifestes, puis supprime le spouleur à la main :
     « ntlike image verify » doit le dire. Rien n'est enregistré.
  2. Construit une image dont le preset retire l'impression tout en la protégeant, avec .NET 3.5, une mise à jour cumulative et une capacité
     s'il y en a sur cette machine, puis relit le résultat avec DISM, le registre et les fichiers.
  Une demi-heure sans mise à jour, une heure avec ; deux fois et demie la taille de l'ISO. Console administrateur. Code de sortie : 0, ou 1
  après un échec.
.PARAMETER Image
  ISO de Windows ; celle que l'essai complet a allégée convient.
.PARAMETER Updates
  Dossier de mises à jour (.msu, .cab). Absent ou vide : contrôle ignoré.
.PARAMETER Capabilities
  Dossier de capacités (support « Languages and Optional Features »). Absent ou vide : contrôle ignoré.
.PARAMETER Reference
  Dossier où garder le preset, le rapport et le contenu de l'image construite, pour Test-Resume.ps1.
.PARAMETER Quick
  Première partie seulement : sept minutes.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\protection',
    [string] $ReportDirectory,
    [string] $Updates = (Join-Path $WorkDirectory 'mises-a-jour'),
    [string] $Capabilities = (Join-Path $WorkDirectory 'capacites'),
    [string] $CapabilityName = 'RIP.Listener~~~~0.0.1.0',
    [string] $Reference,
    [switch] $ExportedScript,
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$mount = Join-Path $WorkDirectory 'montage'
$workspace = Join-Path $WorkDirectory 'espace'
$wim = Join-Path $WorkDirectory 'install.wim'
$check = Join-Path $WorkDirectory 'controle.ntlike.json'
$preset = Join-Path $WorkDirectory 'protection.ntlike.json'
$copies = Join-Path $WorkDirectory 'manifestes'
$temporary = $workspace, (Join-Path $WorkDirectory 'controle'), $mount, $wim, $check, $preset, $copies
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

function Save-Preset([string] $Path, $Content) { [IO.File]::WriteAllText($Path, ($Content | ConvertTo-Json -Depth 8), $script:Utf8) }

function Read-Xml([string] $File) {
    $document = New-Object System.Xml.XmlDocument
    $document.XmlResolver = $null
    $document.LoadXml([IO.File]::ReadAllText($File))
    $document
}

# Dossiers de WindowsApps au nom d'un paquet : identité_version_architecture_ressource_éditeur.
function Get-AppFolder { [IO.Directory]::GetDirectories((Join-Path $mount 'Program Files\WindowsApps')) | ForEach-Object { Split-Path -Leaf $_ } | Where-Object { $_ -match '^[^_]+_\d+(\.\d+){1,3}_' } }

# Nom, nature et dépendances de chaque dossier de WindowsApps qui a un manifeste ; les ensembles n'en ont pas.
function Get-AppManifest {
    $store = Join-Path $mount 'Program Files\WindowsApps'
    $copied = $false
    foreach ($folder in Get-AppFolder) {
        $file = Join-Path $store "$folder\AppxManifest.xml"
        try {
            $package = try { (Read-Xml $file).DocumentElement }
            catch [UnauthorizedAccessException] {
                # Lecture réservée au système : des copies faites avec le droit de sauvegarde s'en passent.
                if (-not $copied) {
                    $copied = $true
                    Write-Host $_.Exception.Message
                    & icacls.exe $file | Write-Host
                    if (Test-Path -LiteralPath $copies) { Remove-Item -LiteralPath $copies -Recurse -Force }
                    & robocopy.exe $store $copies AppxManifest.xml /S /LEV:2 /B /R:0 /W:0 /NDL /NFL /NP | Write-Host
                }
                (Read-Xml (Join-Path $copies "$folder\AppxManifest.xml")).DocumentElement
            }
        }
        catch [IO.FileNotFoundException] { continue }
        catch { Write-Host "$file : $($_.Exception.Message)"; continue }
        $identity = $package.ChildNodes | Where-Object LocalName -eq 'Identity' | Select-Object -First 1
        if (-not $identity) { Write-Host "$file : aucune identité"; continue }
        $flags = @($package.ChildNodes | Where-Object LocalName -eq 'Properties' | ForEach-Object ChildNodes | Where-Object InnerText -eq 'true' | ForEach-Object LocalName)
        [pscustomobject]@{
            Folder = $folder; Name = $identity.GetAttribute('Name')
            IsResource = $flags -contains 'ResourcePackage'; IsFramework = $flags -contains 'Framework'
            Needs = @($package.ChildNodes | Where-Object LocalName -eq 'Dependencies' | ForEach-Object ChildNodes | Where-Object LocalName -eq 'PackageDependency' | ForEach-Object { $_.GetAttribute('Name') })
        }
    }
}

# Fichiers d'une extension sous un dossier ; aucun s'il n'existe pas.
function Get-Package([string] $Folder, [string] $Extension) {
    if (Test-Path -LiteralPath $Folder) { Get-ChildItem -LiteralPath $Folder -Recurse -File | Where-Object Extension -match $Extension }
}

$script:before = $script:after = $null
$script:folders = $script:manifests = @()
$script:storeSize = 0
$script:built = $false
try {
    # Un essai arrêté avant la fin a pu laisser une image montée.
    Clear-Work $temporary
    Assert-Input
    Invoke-Part 'Image' {
        $mountIndex = Copy-InstallImage $Image $Index $wim
        # NTLike monte l'image et finit : elle doit rester lisible sans lui.
        $answer = Invoke-Program @('image', 'mount', $wim, '--index', "$mountIndex", '--dir', $mount)
        Write-Host $answer.Text
        $state = "$(Get-MountUnder $mount | ForEach-Object MountStatus)"
        if ($state) { $script:Mounts.Push($mount) }
        $kernel = try { [IO.File]::ReadAllBytes((Join-Path $mount 'Windows\System32\ntoskrnl.exe')).Length } catch { $_.Exception.Message }
        $usable = $answer.Code -eq 0 -and $kernel -is [int] -and $state -notmatch 'Remount|Invalid'
        Confirm-That 'Image montée par « ntlike image mount », lisible ensuite' { $usable } "code $($answer.Code), « $state », noyau : $kernel"
        if (-not $usable) {
            Show-DismError (Join-Path $env:SystemRoot 'Logs\DISM\dism.log')
            Dismount-Install
            Mount-Install $wim $mountIndex $mount
        }
        $content = Read-ImageContent $mount
        $script:folders = @(Get-AppFolder)
        $script:manifests = @(Get-AppManifest)
        $script:storeSize = [IO.Directory]::GetDirectories((Join-Path $mount 'Windows\WinSxS')).Count
        Write-Host ('{0} dossiers dans WindowsApps, dont {1} avec un manifeste ; {2} dans WinSxS' -f $script:folders.Count, $script:manifests.Count, $script:storeSize)
        $script:before = $content
    }

    Invoke-Part 'Liens entre composants' -Possible ($null -ne $script:before) {
        # Presque tous les noms ont cette lettre : une seule lecture de l'image rend tous les liens.
        $answer = Invoke-Program @('image', 'dependencies', $mount, 's', '--json')
        if ($answer.Code -ne 0) { throw "ntlike image dependencies : code $($answer.Code)" }
        Confirm-Equal "Tous les manifestes de l'image sont lus" '' $answer.Errors
        $links = @{}
        $needingRpc = @()
        foreach ($item in $answer.Text | ConvertFrom-Json) {
            $links["$($item.kind) $($item.name)"] = @($item.dependsOn | ForEach-Object name)
            if ($item.kind -eq 'service' -and $item.name -eq 'RpcSs') { $needingRpc = @($item.requiredBy | ForEach-Object name) }
        }
        $services = @($script:before.Services | Where-Object { $_.Name -match 's' -and $_.Needs })
        Confirm-None 'Dépendances des services' @(foreach ($service in $services) {
            $found = $links["service $($service.Name)"]
            foreach ($need in $service.Needs) { if (-not $need.StartsWith('+') -and $need -ne $service.Name -and $found -notcontains $need) { "$($service.Name) > $need" } }
        }) $services.Count 'services comparés au registre'
        $expected = @($script:before.Services | Where-Object { $_.Needs -contains 'RpcSs' } | ForEach-Object Name)
        Confirm-None 'Services qui dépendent de RpcSs' @($expected | Where-Object { $needingRpc -notcontains $_ }) $expected.Count 'services'

        $apps = @($script:manifests | Where-Object { -not $_.IsResource -and $_.Name -match 's' -and $_.Needs })
        Confirm-None 'Bibliothèques des applications' @(foreach ($app in $apps) {
            # Une bibliothèque du système porte le nom de son dossier.
            $found = @($links["app $($app.Name)"] | ForEach-Object { ($_ -split '_')[0] })
            foreach ($need in $app.Needs) { if ($found -notcontains $need) { "$($app.Name) > $need" } }
        }) $apps.Count 'manifestes'

        $files = [IO.Directory]::GetFiles((Join-Path $mount 'Windows\servicing\Packages'), '*.mum')
        $present = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $files) { $null = $present.Add(([IO.Path]::GetFileNameWithoutExtension($file) -replace '~[^~]*$')) }
        $compared = 0
        $wrong = foreach ($file in $files) {
            $identity = [IO.Path]::GetFileNameWithoutExtension($file)
            if ($identity -notmatch 's') { continue }
            try { $manifest = Read-Xml $file } catch { "$identity illisible : $($_.Exception.Message)"; continue }
            $parents = @(foreach ($parent in $manifest.DocumentElement.SelectNodes("*[local-name()='package']/*[local-name()='parent']/*[local-name()='assemblyIdentity']")) {
                $language = $parent.GetAttribute('language') -replace '^(neutral|\*)$'
                '{0}~{1}~{2}~{3}' -f $parent.GetAttribute('name'), $parent.GetAttribute('publicKeyToken'), $parent.GetAttribute('processorArchitecture'), $language
            }) | Where-Object { $present.Contains($_) -and "$identity".IndexOf("$_~", [StringComparison]::OrdinalIgnoreCase) -ne 0 } | Select-Object -Unique
            if (-not $parents) { continue }
            $compared++
            $found = @($links["package $identity"] | ForEach-Object { $_ -replace '~[^~]*$' })
            foreach ($parent in $parents) { if ($found -notcontains $parent) { "$identity > $parent" } }
        }
        Confirm-None 'Paquets parents' $wrong $compared 'paquets comparés à leur manifeste'
    }

    Invoke-Part 'Spouleur supprimé à la main' -Possible ($null -ne $script:before) {
        Save-Preset $check ([ordered]@{ schemaVersion = 1; name = 'Contrôle'; components = [ordered]@{ protect = @('printing', 'domain', 'network') } })
        $verify = @('image', 'verify', $check, '--mounted', $mount, '--workspace', (Join-Path $WorkDirectory 'controle'))
        Confirm-Equal "État de l'image gardé" 0 (Invoke-Program ($verify + '--before')).Code
        $deleted = @(Use-Hive $mount 'SYSTEM' -Write {
            param($Root)
            foreach ($set in @($Root.GetSubKeyNames() | Where-Object { $_ -match '^ControlSet\d+$' })) {
                $list = $Root.OpenSubKey("$set\Services", $true)
                if (@($list.GetSubKeyNames()) -contains 'Spooler') { $list.DeleteSubKeyTree('Spooler'); $set }
                $list.Close()
            }
        })
        if (-not $deleted) { Add-Check 'Spouleur supprimé : signalé' 'IGNORE' "cette image n'a pas de spouleur"; return }
        $answer = Invoke-Program ($verify + '--json')
        Confirm-Equal 'Code de « ntlike image verify »' 10 $answer.Code
        $result = $answer.Text | ConvertFrom-Json
        Confirm-Equal 'Fonctions contrôlées' 'domain=complete network=complete printing=incomplete' (@($result.functions | Sort-Object id | ForEach-Object { "$($_.id)=$($_.state)" }) -join ' ')
        Confirm-Equal 'Ce qui manque' 'printing Spooler' (@(foreach ($function in $result.functions) { foreach ($item in $function.missing) { "$($function.id) $($item.name)" } }) -join ', ')
        Confirm-Equal "Tout a pu être contrôlé" '' ($result.unread -join ', ')
    }
    Clear-Work $wim

    # --- Construction ---
    if (-not $Quick) {
        $enabled = @(if ($script:before) { $script:before.Features | Where-Object { "$($_.State)" -match '^Enable' } | ForEach-Object FeatureName })
        $printing = @($enabled -like 'Printing-*')
        $installed = @(if ($script:before) { $script:before.Capabilities | Where-Object { "$($_.State)" -match '^Install' } | ForEach-Object Name })
        $apps = @('Microsoft.WindowsCalculator', 'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.BingWeather', 'Microsoft.WindowsAlarms', 'Microsoft.GetHelp', 'Microsoft.Todos' |
            Where-Object { $script:before -and $script:before.Apps.DisplayName -contains $_ } | Select-Object -First 3)
        $capability = @($installed -match '^(Microsoft\.Windows\.PowerShell\.ISE|MathRecognizer|App\.StepsRecorder|OpenSSH\.Client)~' | Select-Object -First 1)
        $feature = @('SmbDirect', 'WorkFolders-Client', 'WindowsMediaPlayer' | Where-Object { $enabled -contains $_ } | Select-Object -First 1)
        $service = @('MapsBroker', 'PhoneSvc', 'lfsvc', 'SysMain' | Where-Object { $script:before -and $script:before.Services.Name -contains $_ } | Select-Object -First 1)
        # L'image d'origine n'a aucune application en deux versions : une bibliothèque y est copiée sous un numéro plus ancien.
        $library = "$($script:manifests | Where-Object IsFramework | Sort-Object Folder | Select-Object -First 1 | ForEach-Object Folder)"
        $old = $library -replace '_[0-9.]+_', '_1.0.0.0_'

        Invoke-Part 'Construction' -Possible ($null -ne $script:before) {
            $updateFiles = @(Get-Package $Updates '^\.(msu|cab)$')
            $capabilityFiles = @(Get-Package $Capabilities '^\.cab$')
            $content = [ordered]@{
                schemaVersion = 1
                name = 'Essai des protections'
                components = [ordered]@{
                    protect = @('printing', 'windows-update'); removeBundles = @('printing'); removeAppx = $apps; removeCapabilities = $capability
                    disableFeatures = @('Printing-*') + $feature; trimComponentStore = $true; cleanApps = $true
                }
                services = [ordered]@{ remove = @('Spooler') + $service }
                features = [ordered]@{ enableFeatures = @('NetFx3'); featureSource = '{media}\sources\sxs' }
                output = [ordered]@{ rebuildImage = $false; createIso = $false }
            }
            if ($library) {
                $target = '{mount}\Program Files\WindowsApps'
                $content.commands = @([ordered]@{
                    name = 'Ancienne version'; stage = 'imageMounted'; kind = 'cmd'
                    content = "robocopy `"$target\$library`" `"$target\$old`" /E /B /R:0 /W:0 /NP`r`nif exist `"$target\$old\AppxManifest.xml`" type nul > `"{workspace}\Logs\ancienne-version.txt`"`r`nexit /b 0`r`n"
                })
            }
            if ($updateFiles) { $content.updates = [ordered]@{ packages = @([ordered]@{ path = $Updates; recurse = $true }) } }
            if ($capabilityFiles) { $content.features.addCapabilities = @($CapabilityName); $content.features.capabilitySource = $Capabilities }
            Save-Preset $preset $content
            Copy-Item -LiteralPath $preset -Destination $ReportDirectory -Force
            $common = @($preset, '--source', $Image, '--index', "$Index", '--workspace', $workspace)
            Confirm-Equal 'ntlike validate' 0 (Invoke-Logged $Program (@('validate') + $common))
            $console = Join-Path $ReportDirectory 'protection-construction.txt'
            if (Test-Path -LiteralPath $console) { Remove-Item -LiteralPath $console -Force }
            if ($ExportedScript) {
                $exported = Join-Path $ReportDirectory 'protection.ps1'
                Confirm-Equal 'ntlike export-script' 0 (Invoke-Logged $Program (@('export-script') + $common + @('--output', $exported)))
                $code = Invoke-Logged "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $exported, '-NtlikePath', [IO.Path]::GetFullPath($Program)) -LogFile $console
            }
            else { $code = Invoke-Logged $Program (@('build') + $common + @('--yes', '--verbose')) -LogFile $console }
            $script:built = $code -in 0, 7
            Show-Build $workspace ($code -ne 0)
            Confirm-Equal 'Construction' 0 $code
            # Un retrait ou une fusion que DISM refuse n'arrête pas la construction : l'étape finit avec un avertissement.
            $journal = Get-Journal $workspace
            if ($journal) {
                $warned = @($journal.steps | Where-Object state -eq 'warnings' | ForEach-Object { "$($_.title) > $(@($_.warnings) -join ' | ')" })
                if ($warned -and $code -eq 0) { Show-DismError (Join-Path $workspace 'Logs\dism.log') }
                Confirm-None 'Étapes sans avertissement' $warned @($journal.steps).Count 'étapes'
            }
        }

        Invoke-Part 'Fonctions protégées' -Possible $script:built {
            $file = Join-Path $workspace "Logs\protections-$Index.json"
            Copy-Item -LiteralPath $file -Destination $ReportDirectory -Force
            $result = [IO.File]::ReadAllText($file, $script:Utf8) | ConvertFrom-Json
            foreach ($function in $result.functions) { Write-Host ('  {0} : {1}, {2} éléments ; conservés : {3}' -f $function.name, $function.state, $function.itemCount, ($function.kept -join ', ')) }
            Confirm-None "Rien ne manque, d'après NTLike" @(foreach ($function in $result.functions) { foreach ($item in $function.missing) { "$($function.name) > $($item.name)" } }) @($result.functions).Count 'fonctions'
            Confirm-Equal "Tout a pu être contrôlé après la construction" '' ($result.unread -join ', ')
            $kept = @($result.functions | Where-Object id -eq 'printing' | ForEach-Object kept)
            Confirm-None "Ce que la protection de l'impression a conservé est nommé" @(@('Spooler') + $printing | Where-Object { $kept -notcontains $_ }) (1 + $printing.Count) 'éléments'
        }

        Invoke-Part 'Image construite' -Possible $script:built {
            Mount-Install (Get-BuiltImage $workspace) $Index $mount -ReadOnly
            $content = Read-ImageContent $mount
            $after = @($content.Features | Where-Object { "$($_.State)" -match '^Enable' } | ForEach-Object FeatureName)
            Confirm-None "Fonctionnalités d'impression conservées" @($printing | Where-Object { $after -notcontains $_ }) $printing.Count 'fonctionnalités' -Optional
            $kept = @('Spooler', 'HTTP', 'wuauserv', 'BITS', 'TrustedInstaller' | Where-Object { $script:before.Services.Name -contains $_ })
            Confirm-None 'Services conservés' @($kept | Where-Object { $content.Services.Name -notcontains $_ }) $kept.Count 'services'
            Confirm-None 'Service retiré' @($service | Where-Object { $content.Services.Name -contains $_ }) $service.Count "service : $service" -Optional
            Confirm-None 'Fonctionnalité désactivée' @($feature | Where-Object { $after -contains $_ }) $feature.Count "fonctionnalité : $feature" -Optional
            Confirm-None 'Applications retirées' @($apps | Where-Object { $content.Apps.DisplayName -contains $_ }) $apps.Count "applications : $($apps -join ', ')" -Optional
            $left = @($content.Capabilities | Where-Object { "$($_.State)" -match '^Install' } | ForEach-Object Name)
            # La console de gestion de l'impression n'est pas nécessaire pour imprimer : l'ensemble « printing » la retire.
            $gone = @($capability) + @($installed -like 'Print.Management.Console~*')
            Confirm-None 'Capacités retirées' @($gone | Where-Object { $left -contains $_ }) $gone.Count "capacités : $($gone -join ', ')" -Optional
            $runtime = Test-Path -LiteralPath (Join-Path $mount 'Windows\Microsoft.NET\Framework\v2.0.50727\ngen.exe')
            Confirm-Equal '.NET 3.5 activé, ses fichiers présents' 'True True' "$($after -contains 'NetFx3') $runtime"

            if (Get-Package $Capabilities '^\.cab$') { Confirm-That "Capacité $CapabilityName ajoutée" { $left -contains $CapabilityName } } else { Add-Check 'Capacité ajoutée' 'IGNORE' "aucun .cab dans $Capabilities" }
            if (Get-Package $Updates '^\.(msu|cab)$') {
                $added = @($content.Packages | Where-Object { "$($_.PackageState)" -match '^Install' -and $_.PackageName -like 'Package_for_*' -and $script:before.Packages.PackageName -notcontains $_.PackageName } | ForEach-Object PackageName)
                Add-Check 'Mises à jour installées' $(if ($added) { 'OK' } else { 'ECHEC' }) "$($added -join ', ') ; noyau .$([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $mount 'Windows\System32\ntoskrnl.exe')).FilePrivatePart)"
            }
            else { Add-Check 'Mises à jour installées' 'IGNORE' "aucun .msu ni .cab dans $Updates" }

            $size = [IO.Directory]::GetDirectories((Join-Path $mount 'Windows\WinSxS')).Count
            Confirm-That 'Magasin de composants conservé pour Windows Update' { $size -ge 0.9 * $script:storeSize } "$($script:storeSize) dossiers avant, $size après"

            $left = @(Get-AppFolder)
            $inscribed = @($content.Registered | Where-Object List -eq 'Applications' | ForEach-Object Name)
            $expected = @($script:before.Registered | Where-Object { $_.List -eq 'Applications' -and $apps -notcontains ($_.Name -split '_')[0] -and $script:folders -contains $_.Name } | ForEach-Object Name)
            Confirm-None 'Applications inscrites encore là, avec leur dossier' @($expected | Where-Object { $inscribed -notcontains $_ -or $left -notcontains $_ }) $expected.Count 'applications'
            # Un dossier ne doit partir qu'avec son application, devant une version plus récente, ou quand plus rien n'a besoin de cette bibliothèque.
            $needed = @(Get-AppManifest | ForEach-Object Needs)
            $frameworks = @($script:manifests | Where-Object IsFramework | ForEach-Object Name)
            $gone = @($script:folders | Where-Object { $left -notcontains $_ })
            Confirm-None 'Aucun dossier supprimé sans raison dans WindowsApps' @(foreach ($folder in $gone) {
                $name, $version, $kind = $folder -split '_', 3
                $isLibrary = $frameworks -contains $name
                if ($apps -contains $name -or ($isLibrary -and $needed -notcontains $name)) { continue }
                # Une bibliothèque n'en remplace une autre que pour la même architecture.
                $newer = $left | Where-Object { $other = $_ -split '_', 3; $other[0] -eq $name -and [version] $other[1] -gt [version] $version -and ($other[2] -eq $kind -or -not $isLibrary) }
                if (-not $newer) { $folder }
            }) $script:folders.Count "dossiers avant, $($left.Count) après"
            if (Test-Path -LiteralPath (Join-Path $workspace 'Logs\ancienne-version.txt')) { Confirm-Equal "Ancienne version supprimée, l'autre gardée" 'False True' "$($left -contains $old) $($left -contains $library)" }
            else { Add-Check "Ancienne version supprimée, l'autre gardée" 'IGNORE' "copie impossible dans l'image : $old" }

            $identity = Get-BuildIdentity $mount
            if ($ExportedScript) { Confirm-That "Identité de la construction dans l'image" { [bool] $identity } $identity }
            else { Confirm-Equal "Identité de la construction dans l'image" (Get-Journal $workspace).id $identity }
            $script:after = $content
        }

        if ($Reference -and -not $ExportedScript) {
            Invoke-Part 'Référence pour Test-Resume.ps1' -Possible ($null -ne $script:after) { Save-Reference $script:after $mount $preset $workspace $Reference }
        }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally { Clear-Work $temporary }
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'protection'))
