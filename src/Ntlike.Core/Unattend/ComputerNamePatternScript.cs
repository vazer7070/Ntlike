using Ntlike.Core.Utilities;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Fonction PowerShell 5.1 qui calcule, sur le poste déployé, le nom d'un modèle
/// (<see cref="Presets.ComputerNameMode.Pattern"/>). Utilisée par la jonction après l'installation et réutilisable par la
/// post-installation pour le renommage, afin que les deux calculent le même nom.
/// </summary>
/// <remarks>
/// Jetons : <c>{SERIAL[:n]}</c> numéro de série du BIOS (<c>Win32_BIOS</c>), <c>{MAC[:n]}</c> adresse MAC d'une carte réseau du
/// poste, avec <c>n</c> : les n derniers caractères (sans <c>n</c> : ceux qui tiennent dans le nom) ; <c>{RANDOM[:n]}</c> n
/// caractères aléatoires (6 par défaut, sans I, O, 0 ni 1). Un numéro de série générique (<see cref="PlaceholderSerials"/>) ou
/// absent est remplacé par l'adresse MAC, et inversement ; sans aucun des deux, par des caractères aléatoires : deux postes ne
/// reçoivent pas le même nom. Le remplacement est journalisé (<c>Write-NtlikeLog</c>, fonction de la post-installation).
/// Sans nom de repli (<see cref="Presets.ComputerNameFallback.None"/>), la fonction ne rend rien quand l'identifiant demandé manque,
/// et <c>{RANDOM}</c> cède la place au nom de l'hôte FOG s'il est connu.
/// La carte vient de <see cref="Presets.ComputerNameAddress"/> ; le Wi-Fi se reconnaît par <c>MSFT_NetAdapter</c>
/// (<c>NdisPhysicalMedium</c>) : <c>Win32_NetworkAdapter</c> le dit « Ethernet 802.3 ».
/// Le résultat est mis en majuscules, limité aux lettres, chiffres et tirets, tronqué à 15 caractères, débarrassé des tirets de
/// début et de fin, et préfixé par <c>PC</c> s'il est vide ou numérique. Un résultat d'un seul caractère ou réservé
/// (<see cref="ComputerNameRules.IsReserved"/>) est préfixé par <c>PC-</c> (<c>BA</c> donne <c>PC-BA</c>) : le nom calculé
/// respecte toujours <see cref="ComputerNameRules"/>.
/// </remarks>
public static class ComputerNamePatternScript
{
    /// <summary>Nom de la fonction définie par <see cref="Definition"/>.</summary>
    public const string FunctionName = "Get-NtlikeComputerNameFromPattern";

    /// <summary>Longueur par défaut du jeton <c>{RANDOM}</c>.</summary>
    public const int DefaultRandomLength = 6;

    /// <summary>
    /// Numéros de série que des constructeurs laissent sur tous leurs postes (lettres et chiffres seulement) : liste de FOG
    /// (<c>SmbiosIdentity::PLACEHOLDERS</c>), complétée des suites de chiffres. Un caractère répété est écarté par le script.
    /// </summary>
    internal const string PlaceholderSerials =
        "notpresent notsettable notspecified notapplicable notavailable none na unknown defaultstring tobefilledbyoem tobesetbyoem oem "
        + "enterserial serialnumber systemserialnumber chassisserialnumber baseboardserialnumber type2boardserialnumber chassisassettag assettag "
        + "noassettag noassetinformation asset1234567890 12345678 123456789 1234567890 0123456789";

    /// <summary>
    /// Fichier que FOS dépose sur le disque après l'image, relatif à <c>C:\Windows</c> : lignes <c>name=</c> et <c>mac=</c> de l'hôte
    /// FOG (<c>ntlike.host</c>).
    /// </summary>
    internal const string FogHostFile = @"Setup\ntlike-fog-host.txt";

    /// <summary>Définition des fonctions ; <c>Write-NtlikeLog</c> doit exister.</summary>
    public const string Definition = $$"""
        function Get-NtlikeFogHost {
            # Nom et adresse principale de l'hôte FOG, déposés par FOS au déploiement ; rien sans FOG.
            $path = Join-Path $env:SystemRoot '{{FogHostFile}}'
            $found = @{ Name = ''; Address = '' }
            try {
                foreach ($line in [System.IO.File]::ReadAllLines($path)) {
                    if ($line -match '^name=(\S+)\s*$') { $found.Name = $Matches[1] }
                    elseif ($line -match '^mac=([0-9A-Fa-f:.-]+)\s*$') { $found.Address = ($Matches[1] -replace '[^A-Fa-f0-9]', '').ToUpperInvariant() }
                }
            }
            catch { }
            return $found
        }
        function Get-NtlikeReferenceAddress {
            # Adresse MAC qui sert au nom (douze chiffres, ou rien), et sa raison au journal.
            param([string]$Rule = 'BuiltInWiredFirst', [string[]]$Ignore = @(), [switch]$Strict)
            $isIgnored = { param([string]$Address) foreach ($prefix in $Ignore) { if ($prefix -and $Address.StartsWith($prefix)) { return $true } }; return $false }
            if ($Rule -eq 'FogHost') {
                $address = (Get-NtlikeFogHost).Address
                if (($address.Length -eq 12) -and ($address -notmatch '^(.)\1*$') -and ($address -notlike '02*') -and (-not (& $isIgnored $address))) {
                    # 02 : adresse fabriquée par FOG derrière un dock partagé.
                    Write-NtlikeLog -Message ('Adresse de référence : {0}, adresse principale de l''hôte FOG.' -f $address)
                    return $address
                }
                if ($Strict) {
                    Write-NtlikeLog -Message 'Adresse principale de l''hôte FOG inconnue.' -Level Warning
                    return
                }
                Write-NtlikeLog -Message 'Adresse principale de l''hôte FOG inconnue : la carte filaire intégrée est utilisée.' -Level Warning
                $Rule = 'BuiltInWiredFirst'
            }
            $media = @{}
            try {
                foreach ($adapter in @(Get-CimInstance -Namespace 'root/StandardCimv2' -ClassName MSFT_NetAdapter -ErrorAction Stop)) {
                    if ($adapter.PNPDeviceID) { $media[[string]$adapter.PNPDeviceID] = [int]$adapter.NdisPhysicalMedium }
                }
            }
            catch { }
            $cards = @()
            try {
                foreach ($card in @(Get-CimInstance -ClassName Win32_NetworkAdapter -Filter 'PhysicalAdapter = TRUE' -ErrorAction Stop)) {
                    # Ni virtuelles, ni Bluetooth, ni adresse vide.
                    $device = [string]$card.PNPDeviceID
                    $address = (([string]$card.MACAddress) -replace '[^A-Fa-f0-9]', '').ToUpperInvariant()
                    if (($address.Length -ne 12) -or ($address -match '^(.)\1*$') -or ($device -match '^(ROOT|SWD|BTH)\\')) { continue }
                    # 1, 8, 9, 10 et 12 : sans fil.
                    $wired = -not ($media.ContainsKey($device) -and (1, 8, 9, 10, 12 -contains $media[$device]))
                    $kind = 'carte filaire'
                    if (-not $wired) { $kind = 'carte sans fil' }
                    $builtIn = $device -notlike 'USB\*'
                    if ($builtIn) { $kind += ' intégrée' } else { $kind += ' USB' }
                    $connected = $card.NetConnectionStatus -eq 2
                    if ($connected) { $kind += ', connectée' } else { $kind += ', non connectée' }
                    if (& $isIgnored $address) {
                        Write-NtlikeLog -Message ('Adresse {0} ignorée ({1}).' -f $address, $kind)
                        continue
                    }
                    $cards += New-Object psobject -Property @{ Address = $address; Wired = $wired; BuiltIn = $builtIn; Connected = $connected; Index = [int]$card.Index; Kind = $kind; Name = [string]$card.Name }
                }
            }
            catch { }
            if ($Rule -eq 'BuiltInWiredOnly') { $cards = @($cards | Where-Object { $_.BuiltIn -and $_.Wired }) }
            if ($Rule -eq 'AnyConnected') { $cards = @($cards | Where-Object { $_.Connected }) }
            $chosen = $cards | Sort-Object -Property @{ Expression = { -not $_.BuiltIn } }, @{ Expression = { -not $_.Wired } }, @{ Expression = { -not $_.Connected } }, @{ Expression = { $_.Index } } | Select-Object -First 1
            if (-not $chosen) {
                Write-NtlikeLog -Message 'Adresse de référence : aucune carte réseau ne convient.' -Level Warning
                return
            }
            Write-NtlikeLog -Message ('Adresse de référence : {0}, {1} {2}.' -f $chosen.Address, $chosen.Kind, $chosen.Name).Replace(' .', '.')
            return $chosen.Address
        }
        function Get-NtlikeComputerNameFromPattern {
            param([Parameter(Mandatory = $true)][string]$Pattern, [string]$Address = 'BuiltInWiredFirst', [string[]]$Ignore = @(), [switch]$Strict)
            if ($Strict -and ($Pattern -match '\{RANDOM')) {
                # Un nom aléatoire n'est jamais celui de FOG : le nom choisi dans FOG le remplace.
                $known = (Get-NtlikeFogHost).Name
                if (($known -match '^[A-Za-z0-9-]{2,15}$') -and ($known -notmatch '^([0-9]+|[0-9A-Fa-f]{12})$')) {
                    Write-NtlikeLog -Message ('Nom de l''ordinateur : {0}, celui de FOG.' -f $known)
                    return $known
                }
            }
            $identifiers = @{ 'SERIAL' = ''; 'MAC' = '' }
            $labels = @{ 'SERIAL' = 'numéro de série'; 'MAC' = 'adresse MAC' }
            try {
                $serial = [string](Get-CimInstance -ClassName Win32_BIOS -ErrorAction Stop | Select-Object -First 1).SerialNumber
                $serial = $serial -replace '[^A-Za-z0-9]', ''
                if (($serial -notmatch '^(.)\1*$') -and ('{{PlaceholderSerials}}'.Split(' ') -notcontains $serial)) { $identifiers['SERIAL'] = $serial }
            }
            catch { }
            if (($Pattern -match '\{MAC') -or (-not ($identifiers['SERIAL'] -or $Strict))) {
                $identifiers['MAC'] = [string](Get-NtlikeReferenceAddress -Rule $Address -Ignore $Ignore -Strict:$Strict)
            }
            $tokens = [regex]::Matches($Pattern, '\{(SERIAL|MAC|RANDOM)(?::(\d+))?\}', 'IgnoreCase, CultureInvariant')
            # Place d'un identifiant sans longueur : ce que le reste du modèle laisse libre.
            $room = 15 - $Pattern.Length
            $open = 0
            foreach ($token in $tokens) {
                $room += $token.Length
                if ($token.Groups[2].Success) { $room -= [int]$token.Groups[2].Value }
                elseif ($token.Groups[1].Value -eq 'RANDOM') { $room -= 6 }
                else { $open++ }
            }
            if ($open -gt 0) { $room = [int][Math]::Max(1, [Math]::Floor($room / $open)) }
            $name = ''
            $position = 0
            foreach ($token in $tokens) {
                $name += $Pattern.Substring($position, $token.Index - $position)
                $position = $token.Index + $token.Length
                $kind = $token.Groups[1].Value.ToUpperInvariant()
                $length = 6
                if ($token.Groups[2].Success) { $length = [int]$token.Groups[2].Value }
                elseif ($kind -ne 'RANDOM') { $length = $room }
                $value = ''
                if ($kind -ne 'RANDOM') {
                    $value = $identifiers[$kind]
                    if ((-not $value) -and $Strict) {
                        Write-NtlikeLog -Message ('Nom de l''ordinateur : {0} absent, ignoré ou générique, et aucun nom de repli.' -f $labels[$kind]) -Level Error
                        return
                    }
                    if (-not $value) {
                        $other = 'SERIAL'
                        if ($kind -eq 'SERIAL') { $other = 'MAC' }
                        $value = $identifiers[$other]
                        $used = 'caractères aléatoires'
                        if ($value) { $used = $labels[$other] }
                        Write-NtlikeLog -Message ('Nom de l''ordinateur : {0} absent ou générique, remplacé par : {1}.' -f $labels[$kind], $used) -Level Warning
                    }
                }
                if (-not $value) {
                    $alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'
                    $value = -join $(for ($i = 0; $i -lt $length; $i++) { $alphabet[(Get-Random -Minimum 0 -Maximum $alphabet.Length)] })
                }
                if ($value.Length -gt $length) { $value = $value.Substring($value.Length - $length) }
                $name += $value
            }
            $name += $Pattern.Substring($position)
            $name = $name.ToUpperInvariant() -replace '[^A-Z0-9-]', ''
            if ($name.Length -gt 15) { $name = $name.Substring(0, 15) }
            $name = $name.Trim('-')
            if ($name -match '^[0-9]*$') {
                if ($name.Length -gt 13) { $name = $name.Substring($name.Length - 13) }
                $name = 'PC' + $name
            }
            $reserved = '{{ComputerNameRules.ReservedNameList}}'.Split(' ')
            if (($name.Length -lt 2) -or ($reserved -contains $name)) { $name = '{{ComputerNameRules.SafePrefix}}' + $name }
            return $name
        }
        """;

    /// <summary>Appel de la fonction pour un modèle (littéral PowerShell entre apostrophes).</summary>
    public static string Invocation(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return $"{FunctionName} -Pattern {PowerShellLiteral.Quote(pattern)}";
    }

    /// <summary>Appel de la fonction pour une règle ; les valeurs habituelles ne sont pas écrites.</summary>
    public static string Invocation(ComputerNameRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var call = Invocation(rule.Pattern);
        if (rule.Address != Presets.ComputerNameAddress.BuiltInWiredFirst)
        {
            call += $" -Address {PowerShellLiteral.Quote(rule.Address.ToString())}";
        }

        if (rule.IgnoredAddresses.Count > 0)
        {
            call += $" -Ignore {PowerShellLiteral.Array(rule.IgnoredAddresses)}";
        }

        return rule.IsStrict ? call + " -Strict" : call;
    }
}

/// <summary>Littéraux PowerShell sûrs pour les scripts générés.</summary>
internal static class PowerShellLiteral
{
    /// <summary>
    /// Chaîne entre apostrophes : aucune expansion de variable ; les apostrophes (y compris typographiques, que PowerShell
    /// traite aussi comme délimiteurs) sont doublées.
    /// </summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('\'');
        foreach (var c in value)
        {
            builder.Append(c);
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                builder.Append(c);
            }
        }

        return builder.Append('\'').ToString();
    }

    /// <summary>Tableau PowerShell de chaînes (<c>@('a', 'b')</c>).</summary>
    public static string Array(IEnumerable<string> values) => "@(" + string.Join(", ", values.Select(Quote)) + ")";
}
