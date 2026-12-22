using Ntlike.Core.Utilities;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Fonction PowerShell 5.1 qui calcule, sur le poste déployé, le nom d'un modèle
/// (<see cref="Presets.ComputerNameMode.Pattern"/>). Utilisée par la jonction après l'installation et réutilisable par la
/// post-installation pour le renommage, afin que les deux calculent le même nom.
/// </summary>
/// <remarks>
/// Jetons : <c>{SERIAL[:n]}</c> numéro de série du BIOS (<c>Win32_BIOS</c>), <c>{MAC[:n]}</c> adresse MAC de la première
/// carte réseau active (chiffres hexadécimaux), avec <c>n</c> : les n derniers caractères ; <c>{RANDOM[:n]}</c> n caractères
/// aléatoires (6 par défaut, sans I, O, 0 ni 1). Le résultat est mis en majuscules, limité aux lettres, chiffres et tirets,
/// tronqué à 15 caractères, débarrassé des tirets de début et de fin, et préfixé par <c>PC</c> s'il est vide ou numérique.
/// Un résultat d'un seul caractère ou réservé (<see cref="ComputerNameRules.IsReserved"/>) est préfixé par <c>PC-</c>
/// (<c>BA</c> donne <c>PC-BA</c>) : le nom calculé respecte toujours <see cref="ComputerNameRules"/>.
/// </remarks>
public static class ComputerNamePatternScript
{
    /// <summary>Nom de la fonction définie par <see cref="Definition"/>.</summary>
    public const string FunctionName = "Get-NtlikeComputerNameFromPattern";

    /// <summary>Longueur par défaut du jeton <c>{RANDOM}</c>.</summary>
    public const int DefaultRandomLength = 6;

    /// <summary>Définition de la fonction (aucune dépendance aux autres extraits).</summary>
    public const string Definition = $$"""
        function Get-NtlikeComputerNameFromPattern {
            param([Parameter(Mandatory = $true)][string]$Pattern)
            $serial = ''
            try { $serial = [string](Get-CimInstance -ClassName Win32_BIOS -ErrorAction Stop).SerialNumber } catch { $serial = '' }
            $mac = ''
            try {
                $adapter = Get-CimInstance -ClassName Win32_NetworkAdapterConfiguration -Filter 'IPEnabled = TRUE' -ErrorAction Stop | Select-Object -First 1
                if ($adapter) { $mac = [string]$adapter.MACAddress }
            }
            catch { $mac = '' }
            $values = @{
                'SERIAL' = ($serial -replace '[^A-Za-z0-9]', '')
                'MAC' = ($mac -replace '[^A-Fa-f0-9]', '')
            }
            $evaluator = {
                param($match)
                $kind = $match.Groups[1].Value.ToUpperInvariant()
                $length = 0
                if ($match.Groups[2].Success) { $length = [int]$match.Groups[2].Value }
                if ($kind -eq 'RANDOM') {
                    if ($length -le 0) { $length = 6 }
                    $alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'
                    $chars = for ($i = 0; $i -lt $length; $i++) { $alphabet[(Get-Random -Minimum 0 -Maximum $alphabet.Length)] }
                    return (-join $chars)
                }
                $value = [string]$values[$kind]
                if ($length -gt 0 -and $value.Length -gt $length) { $value = $value.Substring($value.Length - $length) }
                return $value
            }.GetNewClosure()
            $name = [regex]::Replace($Pattern, '\{(SERIAL|MAC|RANDOM)(?::(\d+))?\}', [System.Text.RegularExpressions.MatchEvaluator]$evaluator, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
            $name = $name.ToUpperInvariant() -replace '[^A-Z0-9-]', ''
            if ($name.Length -gt 15) { $name = $name.Substring(0, 15) }
            $name = $name.Trim('-')
            if ($name -match '^[0-9]*$') {
                $name = 'PC' + $name
                if ($name.Length -gt 15) { $name = $name.Substring(0, 15) }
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
