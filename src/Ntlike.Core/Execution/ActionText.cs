using System.Globalization;
using Ntlike.Core.Components;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Textes français décrivant les actions (simulation, journal, aperçu, commentaires de l'export).</summary>
internal static class ActionText
{
    /// <summary>Ligne de commande affichée pour la création d'un script PowerShell temporaire.</summary>
    public const string PowerShellArguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File";

    /// <summary>Titre : description du planificateur, sinon résumé généré.</summary>
    public static string Title(PlanAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return string.IsNullOrWhiteSpace(action.Description) ? Summary(action) : OneLine(action.Description);
    }

    /// <summary>Résumé généré d'une action (sans sa description).</summary>
    public static string Summary(PlanAction action) => action switch
    {
        RunProcessAction process => $"Exécuter {ProgramName(process.FileName)}",
        PowerShellAction script => $"Exécuter un script PowerShell ({Count(LineCount(script.Script), "ligne", "lignes")})",
        WriteTextFileAction file => $"Écrire {file.Path} ({TextFileEncodings.DisplayName(file.Encoding)}{(file.Sensitive ? ", contenu sensible" : string.Empty)})",
        CopyAction copy => $"Copier {copy.Source} vers {copy.Destination}{(copy.Sensitive ? " (contenu sensible)" : string.Empty)}",
        CreateDirectoryAction directory => $"Créer le dossier {directory.Path}",
        DeletePathAction delete => $"Supprimer {delete.Path}",
        MessageAction message => OneLine(message.Message),
        ApplyRegistryAction registry => $"Appliquer {Count(registry.Operations.Count, "opération", "opérations")} de registre",
        UnhidePackagesAction unhide => $"Rendre supprimables les paquets CBS de la ruche {unhide.SoftwareMountKey}",
        DisableFeaturesAction features => $"Désactiver les fonctionnalités correspondant à : {Patterns(features.Patterns)}"
                                          + (features.RemovePayload ? " (avec suppression de la charge utile)" : string.Empty),
        DismPatternAction { Returned: true } dynamic => $"Supprimer ce qui est revenu parmi les {DismPatternMatcher.KindLabel(dynamic)}",
        DismPatternAction dynamic => $"Supprimer les {DismPatternMatcher.KindLabel(dynamic)} correspondant à : {Patterns(dynamic.Patterns)}",
        HostedAction hosted => OneLine(hosted.Summary),
        _ => action.GetType().Name,
    };

    /// <summary>
    /// Détails d'une action : ligne de commande, options non standard, script, opérations de registre, motifs…
    /// Les secrets sont masqués ; le contenu d'un fichier sensible n'est jamais restitué.
    /// </summary>
    public static IReadOnlyList<string> Details(PlanAction action, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(masker);
        var lines = new List<string>();
        switch (action)
        {
            case RunProcessAction process:
                lines.Add("> " + masker.Apply(CommandLineText(process)));
                AddIfAny(lines, ProcessOptions(process));
                break;
            case PowerShellAction script:
                lines.Add($"> powershell.exe {PowerShellArguments} <script temporaire>");
                AddIfAny(lines, Options(
                    script.TimeoutSeconds is > 0 ? $"délai maximal : {script.TimeoutSeconds} s" : null,
                    script.AllowFailure ? "échec toléré" : null));
                lines.AddRange(SplitLines(script.Script).Select(l => "| " + masker.Apply(l)));
                break;
            case WriteTextFileAction file:
                lines.Add(file.Sensitive
                    ? $"(contenu sensible masqué : {Count(file.Content.Length, "caractère", "caractères")})"
                    : $"{Count(LineCount(file.Content), "ligne", "lignes")}, {Count(file.Content.Length, "caractère", "caractères")}");
                AddIfAny(lines, Options(file.Overwrite ? null : "fichier existant conservé"));
                break;
            case CopyAction copy:
                AddIfAny(lines, Options(
                    copy.Recurse ? "récursif" : "sans les sous-dossiers",
                    copy.Overwrite ? "remplace les fichiers existants" : "conserve les fichiers existants",
                    copy.IntoExistingFolder ? "dans la destination si c'est un dossier" : null,
                    copy.Sensitive ? "contenu sensible, jamais journalisé" : null));
                break;
            case DeletePathAction delete:
                AddIfAny(lines, Options(
                    delete.Recurse ? "récursif" : null,
                    delete.TakeOwnership ? "prise de possession (takeown, icacls)" : null,
                    delete.IgnoreMissing ? null : "erreur si absent",
                    delete.AllowFailure ? "échec toléré" : null));
                break;
            case ApplyRegistryAction registry:
                lines.AddRange(registry.Operations.Select(op =>
                    Describe(op, masker) + (RegistryOperationCheck.Problem(op) is { } problem ? $" — INVALIDE : {problem}" : string.Empty)));
                AddIfAny(lines, Options(registry.Verify ? null : "sans vérification"));
                break;
            case UnhidePackagesAction unhide:
                if (CbsPackages.MountKeyProblem(unhide.SoftwareMountKey) is { } mountProblem)
                {
                    lines.Add("INVALIDE : " + mountProblem);
                    break;
                }

                lines.Add("Clé : " + CbsPackages.PackagesKey(unhide.SoftwareMountKey));
                lines.Add($"Pour chaque paquet, énuméré à l'exécution : {CbsPackages.VisibilityValue} = 1 (DWord), sous-clé {CbsPackages.OwnersKey} supprimée.");
                break;
            case DismPatternAction dynamic:
                lines.Add($"Image : {dynamic.ImagePath}");
                lines.Add($"Motifs : {Patterns(dynamic.Patterns)}");
                lines.Add(RemovalPatterns.Parse(dynamic.Patterns).IsEmpty
                    ? "Aucun motif : l'action sera ignorée (avertissement)."
                    : "Résolution à l'exécution : une commande DISM par élément trouvé"
                      + (dynamic.ContinueOnItemError ? " (un échec n'arrête pas les suivants)." : " (le premier échec arrête l'action)."));
                break;
            case HostedAction hosted:
                lines.AddRange(hosted.Details.Select(masker.Apply));
                break;
        }

        return lines;
    }

    /// <summary>Verbe de la commande appliquée à chaque élément d'une action DISM dynamique.</summary>
    public static string ItemVerb(DismPatternAction action) => action switch
    {
        RemoveProvisionedAppxAction => "Supprimer l'application provisionnée",
        RemoveCapabilitiesAction => "Supprimer la capacité",
        DisableFeaturesAction { RemovePayload: true } => "Désactiver la fonctionnalité (et supprimer sa charge utile)",
        DisableFeaturesAction => "Désactiver la fonctionnalité",
        RemovePackagesAction => "Supprimer le paquet",
        RemoveDriversAction => "Supprimer le pilote",
        _ => "Traiter",
    };

    /// <summary>Ligne de commande complète (programme quoté si nécessaire, puis arguments).</summary>
    public static string CommandLineText(RunProcessAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var program = CommandLine.Quote(action.FileName);
        return string.IsNullOrEmpty(action.Arguments) ? program : program + " " + action.Arguments;
    }

    /// <summary>Options non standard d'un processus (codes de succès, tentatives, délai, échec toléré, dossier).</summary>
    public static string? ProcessOptions(RunProcessAction process)
    {
        var codes = process.SuccessExitCodes.Count == 0 ? [0] : process.SuccessExitCodes;
        return Options(
            codes.SequenceEqual([0]) ? null : "codes de succès : " + string.Join(", ", codes.Select(c => c.ToString(CultureInfo.InvariantCulture))),
            process.Retries > 0 ? $"{Count(process.Retries, "nouvelle tentative", "nouvelles tentatives")} (pause {process.RetryDelaySeconds} s)" : null,
            process.TimeoutSeconds is > 0 ? $"délai maximal : {process.TimeoutSeconds} s" : null,
            process.AllowFailure ? "échec toléré" : null,
            string.IsNullOrEmpty(process.WorkingDirectory) ? null : $"dossier : {process.WorkingDirectory}");
    }

    /// <summary>Opération de registre lisible (donnée masquée si elle est sensible ou si le nom de la valeur évoque un secret).</summary>
    public static string Describe(RegistryOperation operation, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var name = string.IsNullOrEmpty(operation.Name) ? "(par défaut)" : operation.Name;
        var text = operation.Kind switch
        {
            RegistryOperationKind.SetValue => $"{operation.Key}\\{name} = {FormatData(operation)} ({operation.Type})",
            RegistryOperationKind.DeleteValue => $"Supprimer la valeur {operation.Key}\\{name}",
            RegistryOperationKind.CreateKey => $"Créer la clé {operation.Key}",
            RegistryOperationKind.DeleteKey => $"Supprimer la clé {operation.Key}",
            _ => operation.Key,
        };
        if (operation.OnlyIfKeyExists)
        {
            text += " (si la clé existe)";
        }

        return masker.Apply(text);
    }

    /// <summary>Motifs séparés par des virgules (ou « (aucun motif) »).</summary>
    public static string Patterns(IEnumerable<string> patterns)
    {
        var list = DismPatternMatcher.NormalizePatterns(patterns);
        return list.Count == 0 ? "(aucun motif)" : string.Join(", ", list);
    }

    /// <summary>Bilan d'un retrait par motifs, ex. « 12 éléments retirés, 1 en échec. ».</summary>
    public static string RemovalResult(DismPatternAction action, int removed, int failures) =>
        (action is DisableFeaturesAction ? Count(removed, "élément désactivé", "éléments désactivés") : Count(removed, "élément retiré", "éléments retirés"))
        + (failures > 0 ? $", {failures.ToString(CultureInfo.InvariantCulture)} en échec." : ".");

    /// <summary>« 1 opération », « 3 opérations ».</summary>
    public static string Count(int count, string singular, string plural) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count is 0 or 1 ? singular : plural);

    /// <summary>Durée lisible (« 0,4 s », « 2 min 05 s »).</summary>
    public static string Duration(TimeSpan duration)
    {
        if (duration.TotalSeconds < 60)
        {
            return duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " s";
        }

        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} h {duration.Minutes:00} min"
            : $"{(int)duration.TotalMinutes} min {duration.Seconds:00} s";
    }

    /// <summary>Code de sortie lisible : décimal, et hexadécimal pour les codes HRESULT (ex. <c>0x800F081F</c>).</summary>
    public static string ExitCode(int code)
    {
        var decimalText = code.ToString(CultureInfo.InvariantCulture);
        return code is < 0 or > 0xFFFF
            ? $"0x{unchecked((uint)code):X8} ({decimalText})"
            : decimalText;
    }

    /// <summary>Texte sur une ligne (sauts de ligne remplacés par des espaces).</summary>
    public static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    /// <summary>Lignes d'un texte (CRLF, LF ou CR).</summary>
    public static IReadOnlyList<string> SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    public static int LineCount(string text) => SplitLines(text).Count;

    /// <summary>Nom de fichier d'un programme (chemin Windows ou nom simple).</summary>
    public static string ProgramName(string fileName)
    {
        var name = WinPath.GetFileName(fileName);
        return string.IsNullOrEmpty(name) ? fileName : name;
    }

    private static string FormatData(RegistryOperation operation)
    {
        if (operation.HidesData)
        {
            return SecretMasker.Mask;
        }

        var data = operation.Data ?? string.Empty;
        return operation.Type is RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.MultiString
            ? "\"" + data.Replace("\r\n", "\\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\""
            : data;
    }

    private static string? Options(params string?[] options)
    {
        var present = options.Where(o => !string.IsNullOrEmpty(o)).ToList();
        return present.Count == 0 ? null : "(" + string.Join(" ; ", present) + ")";
    }

    private static void AddIfAny(List<string> lines, string? line)
    {
        if (!string.IsNullOrEmpty(line))
        {
            lines.Add(line);
        }
    }
}
