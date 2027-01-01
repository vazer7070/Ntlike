# =============================================================================
# Mises à jour d'un Windows démarré par l'agent Windows Update (Windows PowerShell 4.0 et suivants).
#
# L'agent suit les réglages de l'ordinateur : Windows Update, ou le serveur WSUS d'une stratégie.
# =============================================================================

function Get-NtlUpdateMeaning {
    # Codes les plus fréquents de l'agent et de la maintenance ; vide si le code n'est pas connu.
    param([string]$Code)
    switch ($Code) {
        '0x80070BC9' { 'Un redémarrage est attendu' }
        '0x80070005' { 'Accès refusé' }
        '0x80070070' { 'Disque plein' }
        '0x80070422' { 'Service Windows Update désactivé' }
        '0x80072EE2' { 'Serveur sans réponse' }
        '0x80072EE7' { 'Serveur introuvable (DNS)' }
        '0x80072F8F' { 'Certificat ou horloge refusés' }
        '0x80073701' { 'Magasin de composants endommagé' }
        '0x80073712' { 'Magasin de composants endommagé' }
        '0x8007371B' { 'Magasin de composants endommagé' }
        '0x800F081F' { 'Fichiers source introuvables' }
        '0x800F0922' { 'Partition système trop petite ou mise à jour refusée' }
        '0x800F0988' { 'Magasin de composants endommagé' }
        '0x8024000B' { 'Annulée' }
        '0x80240017' { 'Ne concerne pas cet ordinateur' }
        '0x80240020' { 'Une session ouverte est nécessaire' }
        '0x8024001E' { 'Service arrêté pendant l''installation' }
        '0x80240022' { 'Toutes les mises à jour ont échoué' }
        '0x80240438' { 'Serveur inaccessible' }
        '0x8024402C' { 'Proxy ou serveur introuvable' }
        '0x80244022' { 'Serveur indisponible' }
        '0x8024A105' { 'Mises à jour automatiques occupées' }
        default { '' }
    }
}

function Format-NtlUpdateCode { param([long]$Code) if ($Code -eq 0) { return '' }; return '0x{0:X8}' -f ($Code -band 0xFFFFFFFFL) }

function Get-NtlKb { param([string]$Title) if ($Title -match '\bKB\s?(\d{6,8})\b') { return [int]$Matches[1] }; return 0 }

function New-NtlSession { $session = New-Object -ComObject 'Microsoft.Update.Session'; $session.ClientApplicationID = 'NTLike'; return $session }

function Get-NtlAvailable {
    $searcher = (New-NtlSession).CreateUpdateSearcher()
    $found = $searcher.Search('IsInstalled=0 and IsHidden=0')
    return @(foreach ($update in $found.Updates) {
            $kb = @($update.KBArticleIDs | ForEach-Object { [int]$_ }) | Select-Object -First 1
            [ordered]@{
                id = [string]$update.Identity.UpdateID; title = [string]$update.Title; kb = $(if ($kb) { $kb } else { Get-NtlKb $update.Title }); size = [long]$update.MaxDownloadSize
                category = [string](@($update.Categories | Where-Object { $_.Type -eq 'UpdateClassification' } | ForEach-Object { $_.Name }) | Select-Object -First 1)
                driver = ([int]$update.Type -eq 2); optional = [bool]$update.BrowseOnly; downloaded = [bool]$update.IsDownloaded; restart = ([int]$update.InstallationBehavior.RebootBehavior -ne 0)
            }
        })
}

function Get-NtlHistory {
    $searcher = (New-NtlSession).CreateUpdateSearcher()
    $count = [math]::Min(200, $searcher.GetTotalHistoryCount())
    if ($count -le 0) { return @() }
    return @(foreach ($entry in $searcher.QueryHistory(0, $count)) {
            if (-not $entry.Title) { continue }
            $code = Format-NtlUpdateCode $entry.HResult
            [ordered]@{
                date = ([DateTime]::SpecifyKind($entry.Date, [DateTimeKind]::Utc)).ToString('o'); title = [string]$entry.Title; kb = Get-NtlKb $entry.Title
                state = $(switch ([int]$entry.ResultCode) { 2 { 'succeeded' } 3 { 'partial' } 4 { 'failed' } 5 { 'aborted' } default { 'running' } }); uninstall = ([int]$entry.Operation -eq 2)
                code = $code; meaning = Get-NtlUpdateMeaning $code
            }
        })
}

function Repair-NtlStoreForUpdate {
    # Une seule fois. 0x800F081F n'en est pas : il manque des fichiers source, le magasin n'est pas endommagé.
    param([string]$Title, [long]$Code)
    if ($script:NtlStoreRepaired -or (Format-NtlUpdateCode $Code) -notin @('0x80073712', '0x8007371B')) { return $false }
    $script:NtlStoreRepaired = $true
    [Console]::Out.WriteLine('Magasin de composants endommagé (' + (Format-NtlUpdateCode $Code) + ') : réparation, puis nouvel essai')
    & (Join-Path $env:SystemRoot 'System32\Dism.exe') /English /Online /Cleanup-Image /RestoreHealth /NoRestart | ForEach-Object { [Console]::Out.WriteLine($_) }
    $done = @(0, 3010) -contains $LASTEXITCODE
    $text = if ($done) { 'Magasin de composants réparé' } else { 'Magasin de composants non réparé (' + (Format-NtlUpdateCode $LASTEXITCODE) + ')' }
    Write-NtlUpdate $(if ($done) { 'changed' } else { 'failed' }) $text $Title 'repair'
    return $done
}

function Install-NtlUpdates {
    # Une par une : l'échec de l'une n'empêche pas les autres. Rend le code de sortie.
    param([string[]]$Ids)
    $session = New-NtlSession
    $found = $session.CreateUpdateSearcher().Search('IsInstalled=0 and IsHidden=0')
    $failed = 0
    $restart = $false
    # 2 : à installer seule, donc après les autres.
    $chosen = @($found.Updates | Where-Object { $Ids -contains [string]$_.Identity.UpdateID } | Sort-Object -Property { [int]$_.InstallationBehavior.Impact -eq 2 })
    foreach ($id in $Ids) {
        if (@($chosen | Where-Object { [string]$_.Identity.UpdateID -eq $id }).Count -eq 0) { Write-NtlUpdate 'kept' ('Déjà installée ou retirée : ' + $id) }
    }
    foreach ($update in $chosen) {
        $title = [string]$update.Title
        [Console]::Out.WriteLine($title)
        for ($try = 0; $try -lt 2; $try++) { try {
            if (-not $update.EulaAccepted) { $update.AcceptEula() }
            $one = New-Object -ComObject 'Microsoft.Update.UpdateColl'
            [void]$one.Add($update)
            if (-not $update.IsDownloaded) {
                $downloader = $session.CreateUpdateDownloader()
                $downloader.Updates = $one
                $result = $downloader.Download()
                if (@(2, 3) -notcontains [int]$result.ResultCode) { throw (New-Object System.Runtime.InteropServices.COMException('Téléchargement échoué', [int]$result.GetUpdateResult(0).HResult)) }
            }
            $installer = $session.CreateUpdateInstaller()
            $installer.Updates = $one
            $result = $installer.Install()
            if ($result.RebootRequired) { $restart = $true }
            if (@(2, 3) -notcontains [int]$result.ResultCode) { throw (New-Object System.Runtime.InteropServices.COMException('Installation échouée', [int]$result.GetUpdateResult(0).HResult)) }
            Write-NtlUpdate 'added' $title $(if ($result.RebootRequired) { 'Redémarrage attendu' } else { '' })
            break
        }
        catch {
            $cause = $_.Exception.GetBaseException()
            if ($try -eq 0 -and (Repair-NtlStoreForUpdate $title $cause.HResult)) { continue }
            $failed++
            $code = Format-NtlUpdateCode $cause.HResult
            $meaning = Get-NtlUpdateMeaning $code
            $text = $title + ' : ' + $(if ($meaning) { $meaning } else { ($cause.Message -replace '\s+', ' ').Trim() }) + ' (' + $code + ')'
            Write-NtlUpdate 'failed' $title $text
            [Console]::Error.WriteLine($text)
            break
        } }
    }
    if ($failed -gt 0) { return 7 }
    if ($restart) { return 3010 }
    return 0
}

function Write-NtlUpdate {
    param([string]$Status, [string]$Name, [string]$Detail = '', [string]$Section = 'updates')
    [Console]::Out.WriteLine('##ntlike report ' + (ConvertTo-Json -Compress -InputObject ([ordered]@{ section = $Section; status = $Status; name = $Name; detail = $Detail })))
}
