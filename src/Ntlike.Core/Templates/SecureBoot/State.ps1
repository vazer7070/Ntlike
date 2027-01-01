# --- État de Secure Boot de l'ordinateur : variables du micrologiciel, mise à jour vers les certificats de 2023, journal ---
# Lecture seule. Le même texte sert au rapport des ordinateurs déployés, à « ntlike secureboot host » et aux étapes de préparation.

function Get-NtlikeSbValue {
    # Valeur du Registre, ou $null.
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Key, [Parameter(Mandatory = $true)][string]$Name)
    try { return (Get-ItemProperty -LiteralPath ('Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot' + $Key) -Name $Name -ErrorAction Stop).$Name } catch { return $null }
}

function Read-NtlikeSbVariable {
    # Octets d'une variable du micrologiciel, ou $null.
    param([Parameter(Mandatory = $true)][string]$Name)
    try { return , [byte[]](Get-SecureBootUEFI -Name $Name -ErrorAction Stop).Bytes } catch { return $null }
}

function Read-NtlikeSbDatabase {
    # Listes EFI_SIGNATURE_LIST : certificats (nom et début de l'empreinte SHA-256), SVN minimaux et nombre d'empreintes de fichiers.
    param([byte[]]$Bytes)
    $result = @{ certificates = @(); svn = @{}; hashes = 0 }
    if (-not $Bytes) { return $result }
    $applications = @{
        '9d132b61-59d5-4388-ab1c-185c3cb2eb92' = 'bootmgr'
        'e8f82e9d-e127-4158-a488-4c18abe2f284' = 'cdboot'
        'c999cac2-7ffe-496f-8127-9e2a8a535976' = 'wdsmgfw'
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $at = 0
    while (($at + 28) -le $Bytes.Length) {
        $type = (New-Object System.Guid (, [byte[]]$Bytes[$at..($at + 15)])).ToString()
        $list = [BitConverter]::ToUInt32($Bytes, $at + 16)
        $header = [BitConverter]::ToUInt32($Bytes, $at + 20)
        $size = [BitConverter]::ToUInt32($Bytes, $at + 24)
        if (($list -lt 28) -or ($size -lt 16) -or (($at + $list) -gt $Bytes.Length)) { break }
        for ($item = $at + 28 + $header; ($item + $size) -le ($at + $list); $item += $size) {
            if ($type -eq 'a5c059a1-94e4-4aa7-87b5-ab155c2bf072') {
                $raw = New-Object byte[] ($size - 16)
                [Array]::Copy($Bytes, [int]($item + 16), $raw, 0, $raw.Length)
                try {
                    $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, $raw)
                    $name = $certificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
                    $id = [BitConverter]::ToString($sha.ComputeHash($certificate.RawData), 0, 8).Replace('-', '')
                    $result.certificates += [ordered]@{ name = [string]$name; id = $id }
                }
                catch { $null = $_ }
            }
            elseif (($type -eq 'c1c41626-504c-4092-aca9-41f936934328') -and ($size -eq 48)) {
                # Un SVN est écrit comme une empreinte : 1, application, SVN (mineur, majeur), puis des zéros.
                $isVersion = $Bytes[$item + 16] -eq 1
                for ($i = $item + 37; $isVersion -and ($i -lt ($item + 48)); $i++) { if ($Bytes[$i] -ne 0) { $isVersion = $false } }
                if ($isVersion) {
                    $application = (New-Object System.Guid (, [byte[]]$Bytes[($item + 17)..($item + 32)])).ToString()
                    if ($applications.ContainsKey($application)) {
                        $version = New-Object System.Version ([BitConverter]::ToUInt16($Bytes, $item + 35)), ([BitConverter]::ToUInt16($Bytes, $item + 33))
                        $key = $applications[$application]
                        if ((-not $result.svn.ContainsKey($key)) -or ($version -gt [version]$result.svn[$key])) { $result.svn[$key] = $version.ToString() }
                    }
                }
                else { $result.hashes++ }
            }
        }
        $at += $list
    }
    $sha.Dispose()
    return $result
}

function Get-NtlikeSbEmbeddedSigner {
    # Certificat de la signature écrite dans le fichier : celle que lit le micrologiciel.
    param([Parameter(Mandatory = $true)][string]$Path)
    return New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 ([System.Security.Cryptography.X509Certificates.X509Certificate]::CreateFromSignedFile($Path))
}

function Get-NtlikeSbBootManager {
    # Autorité qui a signé le gestionnaire de démarrage de la partition EFI, lu sans lui donner de lettre.
    $copy = $null
    try {
        $partition = Get-Partition -ErrorAction Stop | Where-Object { ($_.GptType -eq '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}') -and $_.IsSystem } | Select-Object -First 1
        $root = @($partition.AccessPaths | Where-Object { $_ -like '\\?\Volume*' })[0]
        $copy = Join-Path ([System.IO.Path]::GetTempPath()) ('ntlike-' + [guid]::NewGuid().ToString('N') + '.efi')
        Copy-Item -LiteralPath ($root + 'EFI\Microsoft\Boot\bootmgfw.efi') -Destination $copy -ErrorAction Stop
        # Get-AuthenticodeSignature rend la signature du catalogue de Windows quand le fichier en a une : toujours la même autorité, quel que soit le chargeur.
        $signer = $null
        try { $signer = Get-NtlikeSbEmbeddedSigner -Path $copy } catch { $signer = $null }
        if (-not $signer) { $signer = (Get-AuthenticodeSignature -LiteralPath $copy -ErrorAction Stop).SignerCertificate }
        return [string]$signer.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $true)
    }
    catch { return '' }
    finally { if ($copy) { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue } }
}

function Get-NtlikeSecureBoot {
    $state = Get-NtlikeSbValue -Key '\State' -Name 'UEFISecureBootEnabled'
    $db = Read-NtlikeSbVariable -Name 'db'
    if (($null -eq $state) -and (-not $db)) { return $null }
    $dbx = Read-NtlikeSbDatabase -Bytes (Read-NtlikeSbVariable -Name 'dbx')
    $setup = Read-NtlikeSbVariable -Name 'SetupMode'
    $events = @()
    try {
        $filter = @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-TPM-WMI'; Id = @(1032, 1033, 1034, 1036, 1037, 1042, 1043, 1044, 1045) + @(1795..1803) + 1808 }
        $events = @(Get-WinEvent -FilterHashtable $filter -MaxEvents 200 -ErrorAction Stop | Group-Object -Property Id | ForEach-Object { $_.Group | Sort-Object -Property TimeCreated -Descending | Select-Object -First 1 } |
                Sort-Object -Property TimeCreated -Descending | ForEach-Object { [ordered]@{ id = [int]$_.Id; date = $_.TimeCreated.ToString('yyyy-MM-ddTHH:mm:sszzz', [System.Globalization.CultureInfo]::InvariantCulture) } })
    }
    catch { $null = $_ }
    $firmware = ''
    try {
        $bios = Get-CimInstance -ClassName 'Win32_BIOS' -OperationTimeoutSec 15 -ErrorAction Stop | Select-Object -First 1
        $firmware = ('{0} {1}' -f $bios.SMBIOSBIOSVersion, $(if ($bios.ReleaseDate) { $bios.ReleaseDate.ToString('yyyy-MM-dd', [System.Globalization.CultureInfo]::InvariantCulture) })).Trim()
    }
    catch { $null = $_ }
    $task = ''
    try { $task = [string](Get-ScheduledTask -TaskPath '\Microsoft\Windows\PI\' -TaskName 'Secure-Boot-Update' -ErrorAction Stop).State } catch { $null = $_ }
    return [ordered]@{
        enabled = $(if ($null -eq $state) { $null } else { [int]$state -eq 1 })
        setupMode = [bool]($setup -and ($setup[0] -eq 1))
        firmware = $firmware
        read = [bool]$db
        platformKey = @((Read-NtlikeSbDatabase -Bytes (Read-NtlikeSbVariable -Name 'PK')).certificates)
        keyExchange = @((Read-NtlikeSbDatabase -Bytes (Read-NtlikeSbVariable -Name 'KEK')).certificates)
        trusted = @((Read-NtlikeSbDatabase -Bytes $db).certificates)
        revoked = @($dbx.certificates)
        revokedFiles = $dbx.hashes
        svn = $dbx.svn
        bootManager = Get-NtlikeSbBootManager
        status = [string](Get-NtlikeSbValue -Key '\Servicing' -Name 'UEFICA2023Status')
        error = [string](Get-NtlikeSbValue -Key '\Servicing' -Name 'UEFICA2023Error')
        errorEvent = [string](Get-NtlikeSbValue -Key '\Servicing' -Name 'UEFICA2023ErrorEvent')
        capable = [string](Get-NtlikeSbValue -Key '\Servicing' -Name 'WindowsUEFICA2023Capable')
        confidence = [string](Get-NtlikeSbValue -Key '\Servicing' -Name 'ConfidenceLevel')
        pending = [int](Get-NtlikeSbValue -Key '' -Name 'AvailableUpdates')
        task = $task
        events = @($events | Select-Object -First 12)
    }
}
