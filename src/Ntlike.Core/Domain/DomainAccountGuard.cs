namespace Ntlike.Core.Domain;

/// <summary>
/// À qui appartient le compte ordinateur du nom choisi (<c>domain.checkExistingAccount</c>). L'identifiant SMBIOS du poste est noté
/// sur le compte après la jonction : dans <c>netbootGUID</c>, l'attribut prévu pour cela, sinon dans une description vide. Un
/// compte noté pour un autre ordinateur arrête la jonction ; sans note, rien ne prouve à qui il est et Windows décide.
/// WDS écrit au même endroit, sur un compte préparé d'après l'adresse, vingt zéros puis cette adresse : elle vaut une note, et reste.
/// </summary>
internal static class DomainAccountGuard
{
    /// <summary>Lecture et note du compte par LDAP signé et chiffré, avec le compte de jonction.</summary>
    public const string Functions = """
        function Get-NtlikeSmbiosId {
            # Identifiant SMBIOS de cet ordinateur ; rien s'il est vide ou générique.
            try { $id = ([guid][string](Get-CimInstance -ClassName Win32_ComputerSystemProduct -ErrorAction Stop | Select-Object -First 1).UUID).ToString() } catch { return }
            if ((($id -replace '-', '') -match '^(.)\1*$') -or ($id -eq '03000200-0400-0500-0006-000700080009')) { return }
            return $id
        }
        function Get-NtlikeDomainAccount {
            # Compte ordinateur de ce nom dans le domaine ; rien s'il n'existe pas. Lève une exception si l'annuaire ne répond pas.
            param([string]$Domain, [string]$User, [string]$Password, [string]$Name)
            $type = [System.DirectoryServices.AuthenticationTypes]'Secure, Signing, Sealing'
            $root = New-Object -TypeName System.DirectoryServices.DirectoryEntry -ArgumentList "LDAP://$Domain", $User, $Password, $type
            $searcher = New-Object -TypeName System.DirectoryServices.DirectorySearcher -ArgumentList $root, "(&(objectClass=computer)(sAMAccountName=$Name`$))"
            try {
                $found = $searcher.FindOne()
                if ($null -eq $found) { return }
                return $found.GetDirectoryEntry()
            }
            finally { $searcher.Dispose() }
        }
        function Get-NtlikeAccountOwner {
            # Identifiant SMBIOS noté sur le compte, ou adresse écrite par WDS (douze chiffres) ; rien sans note.
            param($Account)
            $bytes = $Account.Properties['netbootGUID'].Value
            if (($bytes -is [byte[]]) -and ($bytes.Length -eq 16)) {
                $noted = (New-Object -TypeName System.Guid -ArgumentList (, $bytes)).ToString()
                if ($noted -notlike '00000000-0000-0000-0000-*') { return $noted }
                if ($noted -notlike '*-000000000000') { return $noted.Substring(24).ToUpperInvariant() }
            }
            if ([string]$Account.Properties['description'].Value -match 'NTLike ([0-9a-fA-F-]{36})') { return $Matches[1].ToLowerInvariant() }
        }
        function Test-NtlikeOwnAddress {
            # Vrai si l'adresse est celle d'une carte de cet ordinateur.
            param([string]$Address)
            foreach ($card in @(Get-CimInstance -ClassName Win32_NetworkAdapter -ErrorAction Stop)) {
                if ((([string]$card.MACAddress) -replace '[^A-Fa-f0-9]', '') -eq $Address) { return $true }
            }
            return $false
        }
        function Set-NtlikeAccountOwner {
            param($Account, [string]$Id)
            try {
                $Account.Properties['netbootGUID'].Value = ([guid]$Id).ToByteArray()
                $Account.CommitChanges()
                return $true
            }
            catch { }
            try {
                $Account.RefreshCache()
                if ([string]$Account.Properties['description'].Value) { return $false }
                $Account.Properties['description'].Value = 'NTLike ' + $Id
                $Account.CommitChanges()
                return $true
            }
            catch { return $false }
        }
        """;

    /// <summary>Avant la jonction : même ordinateur, autre ordinateur, ou inconnu.</summary>
    public const string Block = """
        # Compte ordinateur de ce nom : à cet ordinateur, à un autre, ou sans preuve.
        if ($null -eq $ntlWait) { $ntlWait = '' }
        $ntlOwner = ''
        $ntlSmbiosId = Get-NtlikeSmbiosId
        $ntlAccountName = $ntlDesiredName
        if (-not $ntlAccountName) { $ntlAccountName = $env:COMPUTERNAME }
        if (-not $ntlWait) {
            try {
                $ntlAccount = Get-NtlikeDomainAccount -Domain $ntlDomainName -User $ntlJoinUser -Password $ntlDirectoryPassword -Name $ntlAccountName
                if ($null -eq $ntlAccount) { Write-NtlikeLog -Message "Aucun compte $ntlAccountName dans le domaine : la jonction le crée." }
                else {
                    $ntlOwner = Get-NtlikeAccountOwner -Account $ntlAccount
                    if (-not $ntlOwner) { Write-NtlikeLog -Message "Le compte $ntlAccountName existe, sans identifiant d'ordinateur : rien ne prouve à qui il appartient." -Level Warning }
                    elseif ($ntlOwner.Length -eq 12) {
                        if (Test-NtlikeOwnAddress -Address $ntlOwner) { Write-NtlikeLog -Message "Le compte $ntlAccountName est celui de cet ordinateur : il est repris." }
                        else { $ntlWait = "le compte $ntlAccountName appartient à un autre ordinateur ($ntlOwner)" }
                    }
                    elseif (-not $ntlSmbiosId) { Write-NtlikeLog -Message "Le compte $ntlAccountName existe et cet ordinateur n'a pas d'identifiant SMBIOS utilisable : son propriétaire est inconnu." -Level Warning }
                    elseif ($ntlOwner -eq $ntlSmbiosId) { Write-NtlikeLog -Message "Le compte $ntlAccountName est celui de cet ordinateur : il est repris." }
                    else { $ntlWait = "le compte $ntlAccountName appartient à un autre ordinateur ($ntlOwner)" }
                }
            }
            catch { Write-NtlikeLog -Message "Compte $ntlAccountName non vérifié dans l'annuaire : $($_.Exception.Message)" -Level Warning }
        }
        """;

    /// <summary>Après la jonction : l'identifiant de l'ordinateur est noté sur son compte, sauf si WDS y a mis son adresse.</summary>
    public const string MarkBlock = """
        if ($ntlSmbiosId -and ([string]$ntlOwner).Length -ne 12) {
            $ntlMarked = $false
            try {
                $ntlAccount = Get-NtlikeDomainAccount -Domain $ntlDomainName -User $ntlJoinUser -Password $ntlDirectoryPassword -Name $ntlAccountName
                if ($null -ne $ntlAccount) { $ntlMarked = ((Get-NtlikeAccountOwner -Account $ntlAccount) -eq $ntlSmbiosId) -or (Set-NtlikeAccountOwner -Account $ntlAccount -Id $ntlSmbiosId) }
            }
            catch { }
            if (-not $ntlMarked) { Write-NtlikeLog -Message "L'identifiant de l'ordinateur n'a pas pu être noté sur le compte $ntlAccountName." -Level Warning }
        }
        $ntlAccount = $null
        $ntlDirectoryPassword = $null
        """;
}
