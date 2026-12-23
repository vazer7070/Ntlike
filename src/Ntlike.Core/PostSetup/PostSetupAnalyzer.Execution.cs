using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.PostSetup;

/// <summary>Extras d'exécution (dossier de travail, secret, conditions, redémarrage), détection et fichiers .reg.</summary>
internal static partial class PostSetupAnalyzer
{
    private const string RegFileHeader = "Windows Registry Editor Version 5.00";

    /// <summary>Éléments communs d'un logiciel et d'un script ; faux si l'élément ne peut pas être retenu.</summary>
    private static bool TryAnalyzeExecution(PlanContext context, object item, string name, string secretFileName, string label, string path, IssueSink sink, out PlannedExecution execution)
    {
        var (working, secret, conditions, restart, phase, takesArguments) = item switch
        {
            SoftwareItem s => (s.WorkingDirectory, s.SecretArguments, s.Conditions, s.RestartAfter, s.Phase, s.Kind is not (SoftwareKind.Msix or SoftwareKind.Registry)),
            ScriptItem s => (s.WorkingDirectory, s.SecretArguments, s.Conditions, s.RestartAfter, s.Phase, s.Kind != ScriptKind.Registry),
            _ => throw new ArgumentException("Logiciel ou script attendu.", nameof(item)),
        };
        execution = new PlannedExecution();
        working = string.IsNullOrWhiteSpace(working) ? null : working.Trim();
        if (working is not null && !IsWorkingDirectory(working))
        {
            sink.Add(IssueSeverity.Error, PostSetupIssueCodes.InvalidWorkingDirectory, $"{label} : dossier de travail invalide.", path + ".workingDirectory", "Attendu : un chemin du poste, comme %ProgramFiles%\\Outil, ou un sous-dossier du dossier du fichier.");
            return false;
        }

        string? secretFile = null;
        string? secretText = null;
        if (secret is { IsEmpty: false } && takesArguments)
        {
            var folder = phase switch
            {
                PostSetupPhase.FirstLogon => PostSetupPaths.LogonSecretsFolder,
                PostSetupPhase.EveryUserFirstLogon => PostSetupPaths.UserHooksFolder,
                _ => PostSetupPaths.SecretsFolder,
            };
            secretFile = WinPath.Combine(PayloadConventions.ScriptsFolder, folder, secretFileName);
            secretText = context.ResolveSecret(secret, SecretPurpose(name), path + ".secretArguments") ?? string.Empty;
            if (phase == PostSetupPhase.EveryUserFirstLogon)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SecretForEveryUser, $"{label} : arguments secrets lisibles par tous les utilisateurs du poste.", path + ".secretArguments");
            }
        }

        execution = new PlannedExecution
        {
            WorkingDirectory = working is null ? null : WinPath.Normalize(working),
            SecretFile = secretFile,
            SecretText = secretText,
            Conditions = conditions is { IsEmpty: false } ? conditions : null,
            RestartAfter = phase == PostSetupPhase.EveryUserFirstLogon ? RestartBehavior.AtEnd : restart,
        };
        return true;
    }

    /// <summary>Libellé des arguments secrets d'un logiciel ou d'un script, quand il faut les demander.</summary>
    internal static string SecretPurpose(string name) => $"Arguments secrets de « {name} »";

    /// <summary>Dossier de travail utilisable : variables <c>%…%</c> admises, aucun caractère interdit dans un chemin.</summary>
    internal static bool IsWorkingDirectory(string value)
    {
        var text = value.Trim();
        return text.Length is > 0 and <= 240
            && text.IndexOfAny(['"', '<', '>', '|', '*', '?']) < 0
            && !text.Any(char.IsControl)
            && !text.Contains("://", StringComparison.Ordinal);
    }

    /// <summary>Contrôle la détection ; faux si son critère manque ou est illisible.</summary>
    private static bool TryAnalyzeDetection(SoftwareDetection? detection, string label, string path, IssueSink sink, out SoftwareDetection? planned)
    {
        planned = detection;
        if (detection is null || DetectionProblem(detection) is not { } problem)
        {
            return true;
        }

        sink.Add(IssueSeverity.Error, PostSetupIssueCodes.InvalidDetection, $"{label} : {problem.Message}", path + "." + problem.Property);
        return false;
    }

    /// <summary>Ce qui rend une détection inutilisable ; null si elle est complète.</summary>
    internal static (string Property, string Message)? DetectionProblem(SoftwareDetection detection)
    {
        switch (detection.Kind)
        {
            case DetectionKind.Msi when NormalizeProductCode(detection.ProductCode) is null:
                return ("productCode", "code de produit MSI attendu pour la détection.");
            case DetectionKind.File when string.IsNullOrWhiteSpace(detection.Path) || !IsWorkingDirectory(detection.Path):
                return ("path", "fichier attendu pour la détection.");
            case DetectionKind.Registry when string.IsNullOrWhiteSpace(detection.RegistryKey) || !RegistryKeyRegex().IsMatch(detection.RegistryKey.Trim()):
                return ("registryKey", "clé HKLM, HKCU, HKCR ou HKU attendue pour la détection.");
            case DetectionKind.Script when string.IsNullOrWhiteSpace(detection.Script):
                return ("script", "script attendu pour la détection.");
        }

        return detection.Kind != DetectionKind.Script && !string.IsNullOrWhiteSpace(detection.MinimumVersion) && !DetectionVersionRegex().IsMatch(detection.MinimumVersion.Trim())
            ? ("minimumVersion", "version minimale illisible (ex. 24.08).")
            : null;
    }

    /// <summary>Code de produit <c>{GUID}</c> en majuscules, avec ou sans accolades à l'entrée ; null s'il est illisible.</summary>
    internal static string? NormalizeProductCode(string? value) =>
        Guid.TryParse(value?.Trim(), out var guid) ? guid.ToString("B").ToUpperInvariant() : null;

    /// <summary>Texte d'un .reg saisi : fins de ligne CRLF, en-tête ajouté s'il manque.</summary>
    internal static string RegistryText(string content)
    {
        var text = content.TrimStart('\uFEFF', '\r', '\n', ' ').TrimEnd() + "\r\n\r\n";
        return HasRegFileHeader(text) ? text : RegFileHeader + "\r\n\r\n" + text;
    }

    private static bool HasRegFileHeader(string text) =>
        text.TrimStart('\uFEFF', '\r', '\n', ' ').StartsWith(RegFileHeader, StringComparison.OrdinalIgnoreCase)
        || text.TrimStart('\r', '\n', ' ').StartsWith("REGEDIT4", StringComparison.OrdinalIgnoreCase);

    /// <summary>En-tête d'un fichier .reg et accord de ses ruches avec le compte qui l'importe.</summary>
    private static void CheckRegistryFile(PostSetupPhase phase, string text, bool requireHeader, string label, string path, IssueSink sink)
    {
        if (requireHeader && !HasRegFileHeader(text))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.InvalidRegFile, $"{label} : fichier .reg sans en-tête, reg.exe le refusera.", path, $"Première ligne attendue : « {RegFileHeader} ».");
        }

        var roots = RegistrySectionRegex().Matches(text).Select(m => m.Groups[1].Value.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        if (phase == PostSetupPhase.SetupComplete && roots.Contains("HKEY_CURRENT_USER"))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.RegistryHiveContext, $"{label} : HKEY_CURRENT_USER désigne ici le compte SYSTEM.", path, "Choisissez une phase d'ouverture de session pour les réglages d'un utilisateur.");
        }
        else if (phase == PostSetupPhase.EveryUserFirstLogon && (roots.Contains("HKEY_LOCAL_MACHINE") || roots.Contains("HKEY_USERS")))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.RegistryHiveContext, $"{label} : clés de la machine, refusées sans élévation.", path, "Cette phase s'exécute avec les droits de chaque utilisateur : utilisez SetupComplete.");
        }
    }

    private static string KindLabel(ScriptKind kind) => kind switch
    {
        ScriptKind.Cmd => "script cmd",
        ScriptKind.Registry => "fichier .reg",
        _ => "script PowerShell",
    };

    [GeneratedRegex(@"^(HKLM|HKCU|HKCR|HKU|HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER|HKEY_CLASSES_ROOT|HKEY_USERS):?\\[^\r\n]+$", RegexOptions.IgnoreCase)]
    private static partial Regex RegistryKeyRegex();

    [GeneratedRegex(@"^\d+(?:[.,_\-]\d+)*[A-Za-z0-9.+\-]*$")]
    private static partial Regex DetectionVersionRegex();

    [GeneratedRegex(@"^\s*\[-?(HKEY_[A-Z_]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex RegistrySectionRegex();
}
