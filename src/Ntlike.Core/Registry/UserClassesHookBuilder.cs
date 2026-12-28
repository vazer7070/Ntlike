using System.Globalization;
using System.Text;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Registry;

/// <summary>
/// Génère l'extrait PowerShell 5.1 qui rejoue les opérations <c>HKCU\Software\Classes\…</c> à la première ouverture de
/// session de chaque utilisateur (<see cref="PlanContributions.UserFirstLogonHooks"/>) : ces clés vivent dans UsrClass.dat,
/// créé à la première connexion, et n'existent donc pas dans l'image hors ligne. L'écriture passe par
/// <c>[Microsoft.Win32.Registry]::CurrentUser</c> (sans élévation, chemins littéraux, accolades des CLSID sans risque).
/// </summary>
public static class UserClassesHookBuilder
{
    /// <summary>Libellé de l'extrait contribué.</summary>
    public const string HookLabel = @"Registre : HKCU\Software\Classes";

    /// <summary>
    /// Crée l'extrait de première ouverture de session pour des opérations <c>HKCU\Software\Classes</c>, clés normalisées
    /// (séparateur <c>\</c> uniquement, comme dans <see cref="RegistryTranslation.UserClassesOperations"/> : une barre
    /// <c>/</c> fait partie du nom de clé). Une donnée sensible (<see cref="RegistryOperation.Sensitive"/>) figure en clair dans
    /// l'extrait, alors marqué <see cref="PostSetupHook.ContainsSecret"/> : le module Post-installation signale qu'elle reste
    /// lisible sur le poste.
    /// </summary>
    /// <exception cref="ArgumentException">Une opération ne vise pas <c>HKCU\Software\Classes</c> ou est invalide.</exception>
    public static PostSetupHook CreateHook(IReadOnlyList<RegistryOperation> operations, int order = 0) => new()
    {
        Label = HookLabel,
        PowerShell = BuildScript(operations),
        Stage = PostSetupHookStage.Final,
        Order = order,
        ContinueOnError = true,
        ContainsSecret = operations.Any(o => o is { Sensitive: true, Kind: RegistryOperationKind.SetValue }),
        Secrets = operations.Where(o => o is { Sensitive: true, Kind: RegistryOperationKind.SetValue }).Select(o => o.Data ?? string.Empty).ToList(),
    };

    /// <summary>Script PowerShell 5.1 appliquant les opérations dans l'ordre ; lève une exception à la fin si l'une a échoué.</summary>
    /// <exception cref="ArgumentException">Une opération ne vise pas <c>HKCU\Software\Classes</c> ou est invalide.</exception>
    public static string BuildScript(IReadOnlyList<RegistryOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var nl = PowerShellSyntax.NewLine;
        var sb = new StringBuilder();
        sb.Append(@"# NTLike : réglages HKCU\Software\Classes (UsrClass.dat, absent du profil par défaut hors ligne).").Append(nl);
        sb.Append("# Exécuté à la première ouverture de session de chaque utilisateur, sans élévation.").Append(nl);
        sb.Append("$ntlikeClassesFailures = 0").Append(nl);
        sb.Append("$ntlikeClassesRoot = [Microsoft.Win32.Registry]::CurrentUser").Append(nl);
        sb.Append("$ntlikeClassesLog = {").Append(nl);
        sb.Append("    param([string]$Message)").Append(nl);
        sb.Append("    if (Get-Command -Name Write-NtlikeLog -ErrorAction SilentlyContinue) { Write-NtlikeLog -Message $Message -Level Warning } else { Write-Warning $Message }").Append(nl);
        sb.Append('}').Append(nl);

        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i] ?? throw new ArgumentException($"Opération n° {i + 1} nulle.", nameof(operations));
            var translation = OfflineRegistryTranslator.TranslateKey(operation.Key, forwardSlashIsSeparator: false);
            if (translation.Destination != RegistryKeyDestination.UserClassesAtFirstLogon)
            {
                throw new ArgumentException($"L'opération n° {i + 1} ne vise pas HKCU\\Software\\Classes : {operation.Key}", nameof(operations));
            }

            if (RegistryValueEncoder.Validate(operation) is { } error)
            {
                throw new ArgumentException($"Opération n° {i + 1} invalide : {error}", nameof(operations));
            }

            var subKey = translation.UserRelativeKey!;
            var display = @"HKCU\" + subKey + (operation.Kind is RegistryOperationKind.SetValue or RegistryOperationKind.DeleteValue
                ? @"\" + (string.IsNullOrEmpty(operation.Name) ? "(par défaut)" : operation.Name)
                : string.Empty);
            sb.Append(nl).Append(PowerShellSyntax.Comment($"{i + 1}. {Describe(operation.Kind)} {display}")).Append(nl);
            sb.Append("try {").Append(nl);
            var body = Body(operation, subKey);
            if (operation.OnlyIfKeyExists && operation.Kind != RegistryOperationKind.DeleteKey)
            {
                sb.Append("    $ntlikeExisting = $ntlikeClassesRoot.OpenSubKey(").Append(PowerShellSyntax.Quote(subKey)).Append(')').Append(nl);
                sb.Append("    if ($null -ne $ntlikeExisting) {").Append(nl);
                sb.Append("        $ntlikeExisting.Close()").Append(nl);
                AppendIndented(sb, body, "        ");
                sb.Append("    }").Append(nl);
            }
            else
            {
                AppendIndented(sb, body, "    ");
            }

            sb.Append("} catch {").Append(nl);
            sb.Append("    $ntlikeClassesFailures++").Append(nl);
            sb.Append("    & $ntlikeClassesLog (").Append(PowerShellSyntax.Quote($"Échec de « {display} » : ")).Append(" + $_.Exception.Message)").Append(nl);
            sb.Append('}').Append(nl);
        }

        sb.Append(nl);
        sb.Append("if ($ntlikeClassesFailures -gt 0) {").Append(nl);
        sb.Append("    throw (").Append(PowerShellSyntax.Quote(@"{0} opération(s) HKCU\Software\Classes en échec.")).Append(" -f $ntlikeClassesFailures)").Append(nl);
        sb.Append('}').Append(nl);
        return sb.ToString();
    }

    private static IEnumerable<string> Body(RegistryOperation operation, string subKey)
    {
        var key = PowerShellSyntax.Quote(subKey);
        var name = PowerShellSyntax.Quote(operation.Name ?? string.Empty);
        switch (operation.Kind)
        {
            case RegistryOperationKind.SetValue:
                var (value, kind) = Value(operation);
                yield return $"$ntlikeKey = $ntlikeClassesRoot.CreateSubKey({key})";
                yield return $"try {{ $ntlikeKey.SetValue({name}, {value}, [Microsoft.Win32.RegistryValueKind]::{kind}) }} finally {{ $ntlikeKey.Close() }}";
                break;
            case RegistryOperationKind.CreateKey:
                yield return $"$ntlikeClassesRoot.CreateSubKey({key}).Close()";
                break;
            case RegistryOperationKind.DeleteValue:
                yield return $"$ntlikeKey = $ntlikeClassesRoot.OpenSubKey({key}, $true)";
                yield return $"if ($null -ne $ntlikeKey) {{ try {{ $ntlikeKey.DeleteValue({name}, $false) }} finally {{ $ntlikeKey.Close() }} }}";
                break;
            case RegistryOperationKind.DeleteKey:
                yield return $"$ntlikeClassesRoot.DeleteSubKeyTree({key}, $false)";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation.Kind, "Nature d'opération inconnue.");
        }
    }

    private static (string Value, string Kind) Value(RegistryOperation operation)
    {
        var data = operation.Data ?? string.Empty;
        return operation.Type switch
        {
            RegistryValueType.String => (PowerShellSyntax.Quote(data), "String"),
            RegistryValueType.ExpandString => (PowerShellSyntax.Quote(data), "ExpandString"),
            RegistryValueType.MultiString => (PowerShellSyntax.StringArray(RegistryValueEncoder.SplitMultiString(data)), "MultiString"),
            RegistryValueType.DWord => (PowerShellSyntax.Int32(RegFileWriter.ParseDword(data)), "DWord"),
            RegistryValueType.QWord => (PowerShellSyntax.Int64(RegFileWriter.ParseQword(data)), "QWord"),
            RegistryValueType.Binary => (PowerShellSyntax.ByteArray(RegFileWriter.ParseBinary(data)), "Binary"),
            RegistryValueType.None => (PowerShellSyntax.ByteArray(RegFileWriter.ParseBinary(data)), "None"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation.Type, "Type de valeur inconnu."),
        };
    }

    private static string Describe(RegistryOperationKind kind) => kind switch
    {
        RegistryOperationKind.SetValue => "Écrire",
        RegistryOperationKind.DeleteValue => "Supprimer la valeur",
        RegistryOperationKind.CreateKey => "Créer la clé",
        RegistryOperationKind.DeleteKey => "Supprimer la clé",
        _ => ((int)kind).ToString(CultureInfo.InvariantCulture),
    };

    private static void AppendIndented(StringBuilder sb, IEnumerable<string> lines, string indent)
    {
        foreach (var line in lines)
        {
            sb.Append(indent).Append(line).Append(PowerShellSyntax.NewLine);
        }
    }
}
