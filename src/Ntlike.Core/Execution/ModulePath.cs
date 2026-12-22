namespace Ntlike.Core.Execution;

/// <summary>
/// Variable <c>PSModulePath</c> transmise aux programmes. Lancé depuis PowerShell 7, NTLike en hérite les dossiers de
/// modules : Windows PowerShell 5.1 y trouverait des modules qu'il ne sait pas charger et perdrait les siens (Get-Acl,
/// Get-FileHash…). <c>pwsh</c> les retire de même pour les <c>powershell.exe</c> qu'il lance directement.
/// </summary>
internal static class ModulePath
{
    private const string Variable = "PSModulePath";

    /// <summary>Retire les dossiers de PowerShell 7 de l'environnement d'un programme (Windows uniquement).</summary>
    public static void Clean(IDictionary<string, string?> environment)
    {
        if (!OperatingSystem.IsWindows() || !environment.TryGetValue(Variable, out var value) || value is null)
        {
            return;
        }

        if (WithoutPowerShell7(
                value, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Directory.Exists) is { } cleaned)
        {
            environment[Variable] = cleaned;
        }
        else
        {
            // Absente, la variable est reconstruite par PowerShell à partir du registre.
            environment.Remove(Variable);
        }
    }

    /// <summary>Dossiers restants, ou <c>null</c> s'il n'en reste aucun.</summary>
    internal static string? WithoutPowerShell7(string value, string documents, string programFiles, Func<string, bool> directoryExists)
    {
        var kept = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(d => !BelongsToPowerShell7(d.TrimEnd('\\')))
            .ToList();
        return kept.Count == 0 ? null : string.Join(';', kept);

        bool BelongsToPowerShell7(string directory) =>
            directory.Equals(documents + @"\PowerShell\Modules", StringComparison.OrdinalIgnoreCase)
            || directory.Equals(programFiles + @"\PowerShell\Modules", StringComparison.OrdinalIgnoreCase)
            || (!directory.Contains(@"\WindowsPowerShell\", StringComparison.OrdinalIgnoreCase)
                && directoryExists(directory + @"\Microsoft.PowerShell.Security"));
    }
}
