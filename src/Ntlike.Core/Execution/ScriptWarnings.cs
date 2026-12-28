using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

/// <summary>
/// Avertissements des scripts lancés par NTLike : ceux de <c>Write-Warning</c> et des cmdlets sortent sur une seule ligne,
/// avec <see cref="PowerShellAction.WarningPrefix"/>. Sans cela, le préfixe dépend de la langue de Windows et le texte est
/// coupé à la largeur de la console.
/// </summary>
internal static class ScriptWarnings
{
    /// <summary>Suite d'un bloc de script (<c>&amp; { … } </c>) dont les avertissements sont réécrits.</summary>
    public const string Capture =
        "3>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.WarningRecord]) { Write-Host ('"
        + PowerShellAction.WarningPrefix + "' + ($_.Message -replace '\\s+', ' ').Trim()) } else { $_ } }";

    /// <summary>Avant le script, sur sa première ligne : les numéros de ligne des erreurs restent ceux du script.</summary>
    public const string Open = ". { ";

    /// <summary>Après le script, sur une ligne à part.</summary>
    public const string Close = "} " + Capture;

    /// <summary>Préfixe des avertissements d'un Windows PowerShell anglais (script de l'utilisateur lancé par la construction).</summary>
    public const string EnglishPrefix = "WARNING: ";

    /// <summary>Fait écrire les lignes du rapport de construction (<c>Write-NtlReport</c>, Templates/Components/Common.ps1).</summary>
    private const string Report = "$NtlReport = $true; ";

    /// <summary>Script à écrire pour l'exécution (mêmes fins de ligne).</summary>
    public static string Wrap(string script) =>
        Open + Report + script + (script.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") + Close;
}
