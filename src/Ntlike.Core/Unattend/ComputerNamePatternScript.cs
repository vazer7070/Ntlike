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

    /// <summary>Définition de la fonction ; <c>Write-NtlikeLog</c> doit exister.</summary>
    public const string Definition = $$"""
        function Get-NtlikeComputerNameFromPattern {
            param([Parameter(Mandatory = $true)][string]$Pattern)
            $identifiers = @{ 'SERIAL' = ''; 'MAC' = '' }
            $labels = @{ 'SERIAL' = 'numéro de série'; 'MAC' = 'adresse MAC' }
            try {
                $serial = [string](Get-CimInstance -ClassName Win32_BIOS -ErrorAction Stop | Select-Object -First 1).SerialNumber
                $serial = $serial -replace '[^A-Za-z0-9]', ''
                if (($serial -notmatch '^(.)\1*$') -and ('{{PlaceholderSerials}}'.Split(' ') -notcontains $serial)) { $identifiers['SERIAL'] = $serial }
            }
            catch { }
            try {
                # Cartes du poste, même sans câble : ni virtuelles ni Bluetooth ; un adaptateur USB, souvent partagé, en dernier.
                $identifiers['MAC'] = [string](Get-CimInstance -ClassName Win32_NetworkAdapter -Filter 'PhysicalAdapter = TRUE' -ErrorAction Stop |
                    Where-Object { $_.MACAddress -and ([string]$_.PNPDeviceID -notmatch '^(ROOT|SWD|BTH)\\') } |
                    Sort-Object -Property @{ Expression = { [string]$_.PNPDeviceID -like 'USB\*' } }, @{ Expression = { $_.NetConnectionStatus -ne 2 } }, @{ Expression = { [int]$_.Index } } |
                    ForEach-Object { ([string]$_.MACAddress) -replace '[^A-Fa-f0-9]', '' } | Where-Object { $_ -notmatch '^(.)\1*$' } | Select-Object -First 1)
            }
            catch { }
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
