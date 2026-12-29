# ----- Édition et clé de produit ---------------------------------------------

# $NtlReference.edition : id, key (clé publique), hidden (clé propre à l'organisation, reçue par -SecretFile), installs, controlKey.
# Une clé n'est jamais le paramètre d'une commande : Windows peut les écrire dans ses journaux (événement 4103).

$script:NtlKey = $null

function Test-NtlEditionKey {
    # Prend la clé dans la référence ou dans les secrets ; faux si ce script n'en a pas.
    $script:NtlKey = [string]$NtlReference.edition.key
    if ($NtlReference.edition.hidden) { $script:NtlKey = [string]$NtlSecrets['productKey'] }
    return [bool]$script:NtlKey
}

function New-NtlCimKey {
    # Clé en cours, en argument d'une méthode WMI.
    param([string]$Name)
    $list = New-Object Microsoft.Management.Infrastructure.CimMethodParametersCollection
    $list.Add([Microsoft.Management.Infrastructure.CimMethodParameter]::Create($Name, $script:NtlKey, 'String', 'In'))
    return , $list
}

function Get-NtlLicensing {
    return (Get-CimInstance -Namespace 'root\cimv2\mdm\dmmap' -ClassName 'MDM_WindowsLicensing' -Filter "ParentID='./Vendor/MSFT' and InstanceID='WindowsLicensing'")
}

function Invoke-NtlLicensing {
    param([string]$Method)
    $instance = Get-NtlLicensing
    if (-not $instance) { throw 'ce Windows n''a pas le service WindowsLicensing' }
    $session = New-CimSession
    try { return $session.InvokeMethod('root\cimv2\mdm\dmmap', $instance, $Method, (New-NtlCimKey -Name 'param')).ReturnValue.Value }
    finally { $session.Dispose() }
}

function Test-NtlEditionApplicable {
    # Microsoft ne dit pas quelle valeur rend un refus. La réponse à une clé de Windows Server, qu'aucun client n'accepte, sert de témoin :
    # la clé convient si Windows répond autre chose, sans erreur.
    $key = $script:NtlKey
    try { $answer = Invoke-NtlLicensing -Method 'CheckApplicabilityMethod' } catch { return @{ Applicable = $false; Text = (Get-NtlMessage $_) } }
    $script:NtlKey = [string]$NtlReference.edition.controlKey
    try { $control = Invoke-NtlLicensing -Method 'CheckApplicabilityMethod' } catch { return @{ Applicable = $true; Text = [string]$answer } }
    finally { $script:NtlKey = $key }
    return @{ Applicable = ([string]$answer -ne [string]$control); Text = ('réponse ' + $answer) }
}

function Set-NtlEditionAsSystem {
    # État : 0 échec, 1 en attente, 2 en cours, 3 terminé, 4 inconnu.
    if (-not (Test-NtlEditionKey)) { throw 'clé de produit non fournie' }
    $status = [int](Get-NtlLicensing).Status
    # Terminé, mais Windows n'a pas redémarré : recommencer exposerait le changement à ce redémarrage. L'état d'un ancien changement, lui, reste affiché.
    $waits = $status -eq 3 -and [Ntlike.Offline.Registry]::Exists($NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending')
    if ($status -in @(1, 2) -or $waits) { return @{ status = $status } }
    $check = Test-NtlEditionApplicable
    if (-not $check.Applicable) { throw ('Windows refuse cette clé pour changer d''édition (' + $check.Text + ')') }
    $null = Invoke-NtlLicensing -Method 'UpgradeEditionWithProductKeyMethod'
    $limit = [DateTime]::UtcNow.AddMinutes(10)
    $grace = [DateTime]::UtcNow.AddSeconds($NtlEditionGrace)
    $before = $status
    do {
        Start-Sleep -Milliseconds $NtlEditionPause
        $status = [int](Get-NtlLicensing).Status
        # L'état d'un ancien changement reste affiché le temps que celui-ci commence.
        $sure = $status -ne $before -or [DateTime]::UtcNow -ge $grace
        if ($status -eq 0 -and $sure) { throw 'Windows n''a pas pu changer d''édition' }
    } while (-not ($status -eq 3 -and $sure) -and [DateTime]::UtcNow -lt $limit)
    return @{ status = $status }
}

$NtlEditionGrace = 60
$NtlEditionPause = 5000

function Get-NtlPartialKeys {
    # Cinq derniers caractères de chaque clé installée ; les modules complémentaires (mises à jour prolongées, ESU) ont la leur.
    foreach ($product in @(Get-CimInstance -ClassName 'SoftwareLicensingProduct' -Filter "ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' and PartialProductKey is not null" -ErrorAction SilentlyContinue)) {
        if ($product.PartialProductKey -and -not $product.LicenseIsAddon) { [string]$product.PartialProductKey }
    }
}

function Test-NtlKeyInstalled {
    param([string[]]$Partials)
    return @($Partials | Where-Object { $_ -and $script:NtlKey.EndsWith($_, [System.StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
}

function Install-NtlProductKey {
    $service = Get-CimInstance -Namespace 'root\cimv2' -ClassName 'SoftwareLicensingService'
    $session = New-CimSession
    try { $code = $session.InvokeMethod('root\cimv2', $service, 'InstallProductKey', (New-NtlCimKey -Name 'ProductKey')).ReturnValue.Value }
    finally { $session.Dispose() }
    if ([uint32]$code -ne 0) { throw ('clé refusée (0x{0:X8})' -f [uint32]$code) }
    if (-not (Test-NtlKeyInstalled -Partials @(Get-NtlPartialKeys))) { throw 'Windows a gardé son ancienne clé' }
}

function Sync-NtlEdition {
    $wanted = $NtlReference.edition
    if (-not $wanted) { return }
    $current = [string](Get-NtlComputer).edition
    $hasKey = Test-NtlEditionKey
    if ($wanted.id -and $current -ne $wanted.id) {
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name 'Édition' -Expected $wanted.id -Actual $current; return }
        # Un serveur démarré ne change d'édition qu'avec la clé sur une ligne de commande : l'administrateur la lance.
        if (-not $NtlHost.Online -or (Test-NtlServer) -or -not $hasKey) { [void]$script:NtlLeft.Add('Édition ' + $wanted.id); return }
        Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName 'Édition' -NtlDetail ($current + ' vers ' + $wanted.id + ' ; Windows redémarre dans les deux heures') -NtlChange {
            $result = Invoke-NtlAsSystem -Work 'edition' -Minutes 12
            # Un redémarrage avant la fin ferait échouer le changement ; après, il l'achève.
            if ([int]$result.status -eq 3) { $script:NtlRestart = $true }
            else { Add-NtlNote 'Changement d''édition en cours : ne redémarrez pas avant que Windows l''annonce terminé.' }
        }
        return
    }
    if (-not $wanted.installs) { return }
    if (-not $NtlHost.Online -or -not $hasKey) {
        if ($script:NtlApply) { [void]$script:NtlLeft.Add('Clé de produit') } else { Add-NtlNote 'Clé de produit non vérifiée.' }
        return
    }
    $partials = @(Get-NtlPartialKeys)
    if (Test-NtlKeyInstalled -Partials $partials) { return }
    if (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name 'Clé de produit' -Expected 'celle du preset' -Actual $(if ($partials.Count -gt 0) { '…' + $partials[0] } else { 'aucune' }); return }
    Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName 'Clé de produit' -NtlChange {
        Install-NtlProductKey
        # Une clé propre à l'organisation ne dit pas son édition : Windows peut en avoir changé.
        $after = [string](Get-NtlComputer).edition
        if ($after -ne $current) { Add-NtlNote ('La clé a changé l''édition de Windows : ' + $current + ' vers ' + $after + '.') }
    }
}
