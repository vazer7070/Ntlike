using Ntlike.Core.Registry;

namespace Ntlike.Core.Execution;

/// <summary>
/// Validation des opérations de registre avant leur application (exécuteur) ou leur export (script) : une donnée
/// invalide fait échouer l'action entière, sans qu'une partie des opérations soit appliquée.
/// </summary>
internal static class RegistryOperationCheck
{
    /// <summary>Raison (en français) pour laquelle l'opération n'est pas applicable, ou <c>null</c> si elle l'est.</summary>
    public static string? Problem(RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (string.IsNullOrWhiteSpace(operation.Key))
        {
            return "clé de registre vide";
        }

        try
        {
            RegFileWriter.FullKey(operation.Key);
        }
        catch (FormatException)
        {
            return "racine de registre inconnue (HKLM, HKCU, HKCR, HKU ou HKCC attendue)";
        }

        if (operation.Kind != RegistryOperationKind.SetValue)
        {
            return null;
        }

        try
        {
            RegFileWriter.Write([operation]);
            return null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            return operation.Type switch
            {
                RegistryValueType.DWord => "donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu",
                RegistryValueType.QWord => "donnée QWORD invalide : entier décimal ou hexadécimal 0x… sur 64 bits attendu",
                RegistryValueType.Binary or RegistryValueType.None => "données binaires invalides : octets hexadécimaux attendus (ex. 01,ff)",
                _ => "type de valeur de registre non pris en charge",
            };
        }
    }

    /// <summary>
    /// Message décrivant la première opération invalide (numéro, description masquée et raison), ou <c>null</c> si toutes
    /// les opérations sont applicables.
    /// </summary>
    public static string? FirstProblem(IEnumerable<RegistryOperation> operations, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(masker);
        var number = 0;
        foreach (var operation in operations)
        {
            number++;
            if (Problem(operation) is { } problem)
            {
                return $"opération de registre n° {number} invalide ({ActionText.Describe(operation, masker)}) : {problem}.";
            }
        }

        return null;
    }
}
