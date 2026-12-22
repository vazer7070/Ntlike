#requires -Version 5.1
#requires -Modules DhcpServer
# @@HEADER@@
# Démarrage réseau (PXE) sur le rôle DHCP de Windows Server. Relançable ; -Remove retire tout.
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    # Adresse IPv4 ou nom du serveur TFTP.
    [string]$BootServer = @@SERVER@@,
    # Étendues concernées ; aucune = tout le serveur.
    [string[]]$ScopeId = @(@@SCOPES@@),
    # Serveur DHCP ; vide = cet ordinateur.
    [string]$ComputerName = '',
    [switch]$Remove
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$prefix = 'NTLike PXE'
$userClass = 'NTLike PXE iPXE'
$biosClass = 'NTLike PXE Arch 00000'
$clients = @(
@@CLIENTS@@
)
$ipxeFile = @@IPXE@@

$target = @{}
if ($ComputerName -ne '') {
    $target['ComputerName'] = $ComputerName
}

$levels = New-Object 'System.Collections.Generic.List[hashtable]'
if ($ScopeId.Count -eq 0) {
    $levels.Add(@{})
}
else {
    foreach ($id in $ScopeId) {
        $null = Get-DhcpServerv4Scope -ScopeId $id @target
        $levels.Add(@{ ScopeId = $id })
    }
}

function Remove-PxePolicy {
    param([hashtable]$Level)
    foreach ($policy in @(Get-DhcpServerv4Policy @Level @target | Where-Object { $_.Name -like ($prefix + ' *') })) {
        Remove-DhcpServerv4Policy -Name $policy.Name @Level @target
    }
}

function Set-PxeClass {
    param([string]$Name, [string]$Type, [string]$Data)
    $class = @(Get-DhcpServerv4Class -Type $Type @target | Where-Object { $_.Name -eq $Name })
    if ($class.Count -eq 0) {
        Add-DhcpServerv4Class -Name $Name -Type $Type -Data $Data -Description $prefix @target
    }
    elseif ([string]$class[0].AsciiData -ne $Data) {
        Set-DhcpServerv4Class -Name $Name -Type $Type -Data $Data @target
    }
}

function Add-PxePolicy {
    param([hashtable]$Level, [string]$Name, [hashtable]$Criteria, [hashtable]$Options)
    Add-DhcpServerv4Policy -Name $Name -Description $prefix -Condition And -ProcessingOrder 1 @Criteria @Level @target
    foreach ($option in ($Options.Keys | Sort-Object)) {
        Set-DhcpServerv4OptionValue -PolicyName $Name -OptionId $option -Value $Options[$option] @Level @target
    }
}

if ($Remove) {
    if ($PSCmdlet.ShouldProcess($prefix, 'Retirer les stratégies et les classes')) {
        # Une classe ne se retire que si plus aucune stratégie ne l'emploie, à aucun niveau.
        Remove-PxePolicy -Level @{}
        foreach ($scope in @(Get-DhcpServerv4Scope @target)) {
            Remove-PxePolicy -Level @{ ScopeId = $scope.ScopeId }
        }

        foreach ($type in 'Vendor', 'User') {
            foreach ($class in @(Get-DhcpServerv4Class -Type $type @target | Where-Object { $_.Name -like ($prefix + ' *') })) {
                Remove-DhcpServerv4Class -Name $class.Name -Type $type @target
            }
        }

        foreach ($definition in @(Get-DhcpServerv4OptionDefinition @target | Where-Object { $_.OptionId -eq 60 -and $_.Description -eq $prefix })) {
            Remove-DhcpServerv4OptionDefinition -OptionId $definition.OptionId @target
        }

        Write-Host 'Démarrage réseau retiré du serveur DHCP.'
    }

    return
}

# Un nom non résolu dans l'option 66 bloque le serveur DHCP à chaque demande : seule l'adresse est écrite.
$address = $null
$parsed = $null
if ([System.Net.IPAddress]::TryParse($BootServer, [ref]$parsed) -and $parsed.AddressFamily -eq 'InterNetwork') {
    $address = $parsed.ToString()
}
else {
    $address = [string](@([System.Net.Dns]::GetHostAddresses($BootServer) | Where-Object { $_.AddressFamily -eq 'InterNetwork' }) | Select-Object -First 1)
    if ($address -eq '') {
        throw ('Aucune adresse IPv4 pour le serveur ' + $BootServer)
    }
}

if (-not $PSCmdlet.ShouldProcess($address, 'Configurer le démarrage réseau')) {
    return
}

Set-PxeClass -Name $userClass -Type User -Data 'iPXE'
Set-PxeClass -Name $biosClass -Type Vendor -Data 'PXEClient:Arch:00000'
foreach ($client in $clients) {
    Set-PxeClass -Name $client.Class -Type Vendor -Data $client.Data
}

if (@($clients | Where-Object { $_.Http }).Count -gt 0 -and @(Get-DhcpServerv4OptionDefinition @target | Where-Object { $_.OptionId -eq 60 }).Count -eq 0) {
    Add-DhcpServerv4OptionDefinition -OptionId 60 -Name 'PXEClient' -Type String -Description $prefix @target
}

foreach ($level in $levels) {
    Remove-PxePolicy -Level $level
    foreach ($client in $clients) {
        $criteria = @{ VendorClass = @('EQ', ($client.Class + '*')) }
        $options = @{ 66 = $address; 67 = $client.File }
        if ($client.Http) {
            $options = @{ 60 = 'HTTPClient'; 67 = $client.File }
        }
        elseif ($client.Class -ne $biosClass -and $ipxeFile -ne '') {
            $criteria['UserClass'] = @('NE', ($userClass + '*'))
        }

        Add-PxePolicy -Level $level -Name $client.Policy -Criteria $criteria -Options $options
    }

    # Seconde étape. Un iPXE de BIOS reçoit le fichier BIOS, qui charge lui-même le script.
    if ($ipxeFile -ne '') {
        Add-PxePolicy -Level $level -Name ($prefix + ' - iPXE') -Criteria @{
            UserClass = @('EQ', ($userClass + '*'))
            VendorClass = @('NE', ($biosClass + '*'))
        } -Options @{ 66 = $address; 67 = $ipxeFile }
    }

    Write-Host ('Démarrage réseau configuré : ' + $(if ($level.Count -eq 0) { 'tout le serveur' } else { 'étendue ' + $level.ScopeId }))
}

# Une option 60, 66 ou 67 hors stratégie atteint aussi les postes sans type connu, et peut contredire les stratégies.
$places = @(@{ Text = 'serveur'; Level = @{} })
foreach ($scope in @(Get-DhcpServerv4Scope @target)) {
    $places += @{ Text = ('étendue ' + $scope.ScopeId); Level = @{ ScopeId = $scope.ScopeId } }
}

foreach ($place in $places) {
    $level = $place.Level
    foreach ($value in @(Get-DhcpServerv4OptionValue @level @target | Where-Object { @(60, 66, 67) -contains [int]$_.OptionId })) {
        Write-Warning ('Option {0} déjà définie ({1}) : {2}. Retirez-la.' -f $value.OptionId, $place.Text, ($value.Value -join ', '))
    }
}

if (@(Get-DhcpServerv4Failover @target).Count -gt 0) {
    Write-Warning 'Basculement DHCP : relancez ce script sur le serveur partenaire (-ComputerName).'
}
