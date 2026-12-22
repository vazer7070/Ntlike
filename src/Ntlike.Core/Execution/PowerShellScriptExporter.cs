using System.Globalization;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using static Ntlike.Core.Execution.PowerShellCode;

namespace Ntlike.Core.Execution;

/// <summary>Options d'export PowerShell.</summary>
public sealed class ScriptExportOptions
{
    /// <summary>Commentaires du plan dans le script (bandeaux d'étapes, titres des actions, problèmes de planification).</summary>
    public bool IncludeComments { get; init; } = true;

    /// <summary>Ajoute <c>#Requires -RunAsAdministrator</c>.</summary>
    public bool RequireAdministrator { get; init; } = true;

    /// <summary>
    /// Inclut le contenu des fichiers sensibles (mots de passe) dans le script, encodé en Base64 (ce n'est pas un
    /// chiffrement : le script doit alors être protégé). Par défaut, chaque contenu sensible est demandé au lancement
    /// (paramètre <c>-SensitiveN</c> de type SecureString, dossier <c>-SensitiveContentDirectory</c> ou saisie masquée).
    /// </summary>
    public bool IncludeSensitiveContent { get; init; }

    /// <summary>Outils utilisés par le script (dism.exe, reg.exe, powershell.exe) ; par défaut ceux du PATH.</summary>
    public IToolLocator? Tools { get; init; }

    /// <summary>
    /// Valeurs secrètes résolues lors de la planification (voir <see cref="RecordingSecretResolver"/>) : masquées dans les
    /// commentaires, l'aide, les titres, les messages et les lignes de commande affichées par le script, en plus de la
    /// détection automatique de <see cref="SecretMasker"/>. Les arguments réellement transmis aux programmes restent
    /// intacts ; l'aide du script signale les actions qui contiennent alors un secret en clair.
    /// </summary>
    public IReadOnlyList<string> SensitiveValues { get; init; } = [];
}

/// <summary>Paramètre du script exporté qui fournit le contenu d'un fichier sensible.</summary>
/// <param name="Name">Nom du paramètre SecureString (<c>Sensitive1</c>, <c>Sensitive2</c>…).</param>
/// <param name="StepId">Étape qui écrit le fichier.</param>
/// <param name="StepNumber">Numéro (1…n) de cette étape.</param>
/// <param name="Path">Fichier cible.</param>
/// <param name="FileName">Nom du fichier attendu dans le dossier <c>-SensitiveContentDirectory</c>.</param>
/// <param name="InRollback">Écrit par un retour arrière : demandé quelle que soit l'étape de reprise.</param>
public sealed record SensitiveContentParameter(string Name, string StepId, int StepNumber, string Path, string FileName, bool InRollback);

/// <summary>Exporte un plan en script Windows PowerShell 5.1 autonome et lisible.</summary>
/// <remarks>
/// <para>Le script reproduit l'exécuteur natif : étapes numérotées, arrêt à la première erreur d'une étape, blocs
/// « finally » toujours exécutés, pile de portées avec retours arrière dans l'ordre inverse puis <c>exit 1</c>, politique
/// d'échec, nouvelles tentatives, délais maximaux, reprise (<c>-StartAtStep</c>), journal horodaté.</para>
/// <para>Les programmes sont lancés par <see cref="System.Diagnostics.Process"/> avec la ligne d'arguments du plan transmise
/// telle quelle (<c>ProcessStartInfo.Arguments</c>) : pas d'interpréteur intermédiaire, mêmes règles de guillemets que
/// l'exécuteur natif, et pas de piège de l'opérateur d'appel <c>&amp;</c> de PowerShell 5.1 (guillemets imbriqués, sortie
/// d'erreur transformée en exception).</para>
/// <para>Le script est déterministe (aucune date de génération : la date affichée est celle du plan) et doit être
/// enregistré en <b>UTF-8 avec BOM</b> (<see cref="FileEncoding"/>, <see cref="ExportToFile"/>) : sans BOM, Windows
/// PowerShell 5.1 lit le fichier dans la page de codes ANSI et altère les caractères accentués.</para>
/// </remarks>
public sealed class PowerShellScriptExporter
{
    /// <summary>Modèle des fonctions communes du script.</summary>
    public const string PreludeTemplate = "Execution/ScriptPrelude.ps1";

    /// <summary>Extension du script exporté.</summary>
    public const string FileExtension = ".ps1";

    /// <summary>Espace réservé au nom de l'élément dans les commandes de suppression des actions DISM dynamiques.</summary>
    internal const string ItemPlaceholder = "__NTLIKE_ITEM__";

    private const string NewLine = "\r\n";

    /// <summary>Délai maximal du script de démasquage des paquets CBS (plusieurs milliers de clés).</summary>
    private const int UnhidePackagesTimeoutSeconds = 1800;

    /// <summary>Encodage d'enregistrement du script : UTF-8 avec BOM (obligatoire pour Windows PowerShell 5.1).</summary>
    public static Encoding FileEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>Script complet (fins de ligne CRLF), à enregistrer avec <see cref="FileEncoding"/>.</summary>
    public string Export(BuildPlan plan, ScriptExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new Generator(plan, options ?? new ScriptExportOptions()).Generate();
    }

    /// <summary>Exporte et enregistre le script en UTF-8 avec BOM (dossier parent créé si nécessaire).</summary>
    /// <param name="plan">Plan à exporter.</param>
    /// <param name="path">Fichier .ps1 de l'ordinateur local.</param>
    /// <param name="options">Options d'export.</param>
    public void ExportToFile(BuildPlan plan, string path, ScriptExportOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var script = Export(plan, options);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, script, FileEncoding);
    }

    /// <summary>
    /// Paramètres que le script exporté (sans <see cref="ScriptExportOptions.IncludeSensitiveContent"/>) attend pour les
    /// fichiers sensibles, dans l'ordre du plan.
    /// </summary>
    public static IReadOnlyList<SensitiveContentParameter> GetSensitiveParameters(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return CollectSensitive(plan).Select(s => s.Parameter).ToList();
    }

    /// <summary>
    /// Écrit le contenu exact de chaque fichier sensible du plan dans <paramref name="directory"/> (dossier de l'ordinateur
    /// local, créé si nécessaire), sous le nom attendu par le paramètre <c>-SensitiveContentDirectory</c> du script exporté
    /// (<see cref="SensitiveContentParameter.FileName"/>), en UTF-8 avec BOM. Le script réencode ensuite le contenu dans
    /// l'encodage du fichier cible. C'est la seule façon de fournir un contenu multiligne (fichier de réponses) sans
    /// l'inclure dans le script : la saisie interactive ne lit qu'une ligne.
    /// </summary>
    /// <remarks>Les secrets sont écrits <b>en clair</b> : protéger le dossier (droits d'accès, support amovible) et le
    /// supprimer après usage. Les fichiers existants sont remplacés.</remarks>
    /// <returns>Chemins des fichiers écrits, dans l'ordre de <see cref="GetSensitiveParameters"/>.</returns>
    public static IReadOnlyList<string> WriteSensitiveContentFiles(BuildPlan plan, string directory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var items = CollectSensitive(plan);
        var written = new List<string>(items.Count);
        if (items.Count == 0)
        {
            return written;
        }

        var root = Path.GetFullPath(directory);
        Directory.CreateDirectory(root);
        foreach (var (action, parameter) in items)
        {
            var path = Path.Combine(root, parameter.FileName);
            File.WriteAllText(path, action.Content ?? string.Empty, FileEncoding);
            written.Add(path);
        }

        return written;
    }

    private static List<(WriteTextFileAction Action, SensitiveContentParameter Parameter)> CollectSensitive(BuildPlan plan)
    {
        var result = new List<(WriteTextFileAction, SensitiveContentParameter)>();
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var actions = step.Actions.Concat(step.Finally).Select(a => (Action: a, InRollback: false))
                .Concat((step.OpensScope?.Rollback ?? []).Select(a => (Action: a, InRollback: true)));
            foreach (var (action, inRollback) in actions)
            {
                if (action is not WriteTextFileAction { Sensitive: true } file || result.Any(r => ReferenceEquals(r.Item1, file)))
                {
                    continue;
                }

                var name = "Sensitive" + (result.Count + 1).ToString(CultureInfo.InvariantCulture);
                var fileName = WinPath.GetFileName(file.Path);
                if (string.IsNullOrEmpty(fileName))
                {
                    fileName = name + ".txt";
                }

                var candidate = fileName;
                for (var n = 1; !fileNames.Add(candidate); n++)
                {
                    candidate = name + (n > 1 ? "-" + n.ToString(CultureInfo.InvariantCulture) : string.Empty) + "-" + fileName;
                }

                fileName = candidate;

                result.Add((file, new SensitiveContentParameter(name, step.Id, i + 1, file.Path, fileName, inRollback)));
            }
        }

        return result;
    }

    /// <summary>Lignes de code relatives ; les lignes « brutes » (contenu d'ici-chaîne) ne sont jamais indentées.</summary>
    private sealed class CodeBlock
    {
        private readonly List<(string Text, bool Raw)> _lines = new();

        public int Count => _lines.Count;

        public void Line(string text) => _lines.Add((text, false));

        public void Raw(string text) => _lines.Add((text, true));

        public void Comment(string text) => Line("# " + CommentText(text));

        /// <summary>Ajoute <paramref name="head"/> suivi d'une ici-chaîne entre apostrophes.</summary>
        public void HereString(string head, IEnumerable<string> lines)
        {
            Line(head + " @'");
            foreach (var line in lines)
            {
                Raw(line);
            }

            Raw("'@");
        }

        public void Append(CodeBlock other, int levels)
        {
            var indent = new string(' ', levels * 4);
            foreach (var (text, raw) in other._lines)
            {
                _lines.Add(raw || text.Length == 0 ? (text, raw) : (indent + text, false));
            }
        }

        public void WriteTo(StringBuilder sb)
        {
            foreach (var (text, _) in _lines)
            {
                sb.Append(text).Append(NewLine);
            }
        }
    }

    private sealed class Generator
    {
        /// <summary>Nombre maximal de données sensibles énumérées dans l'aide du script.</summary>
        private const int MaxListedSecrets = 10;

        private readonly BuildPlan _plan;
        private readonly ScriptExportOptions _options;
        private readonly IToolLocator _tools;
        private readonly SecretMasker _masker;
        private readonly List<(WriteTextFileAction Action, SensitiveContentParameter Parameter)> _sensitive;

        public Generator(BuildPlan plan, ScriptExportOptions options)
        {
            _plan = plan;
            _options = options;
            _tools = options.Tools ?? DefaultToolLocator.Instance;
            _masker = options.SensitiveValues.Count == 0 ? SecretMasker.Default : new SecretMasker(options.SensitiveValues);
            _sensitive = options.IncludeSensitiveContent ? [] : CollectSensitive(plan);
        }

        private bool Comments => _options.IncludeComments;

        private int StepCount => _plan.Steps.Count;

        private List<ValidationIssue> Errors => _plan.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();

        public string Generate()
        {
            var script = new CodeBlock();
            WriteHelp(script);
            script.Line("#Requires -Version 5.1");
            if (_options.RequireAdministrator)
            {
                script.Line("#Requires -RunAsAdministrator");
            }

            script.Line(string.Empty);
            WriteParameters(script);
            script.Line(string.Empty);
            script.Line("Set-StrictMode -Version Latest");
            script.Line("$ErrorActionPreference = 'Stop'");
            script.Line(string.Empty);
            WritePlanData(script);
            script.Line(string.Empty);
            WritePrelude(script);
            script.Line(string.Empty);
            WriteMain(script);

            var sb = new StringBuilder();
            script.WriteTo(sb);
            return sb.ToString();
        }

        private string Mask(string text) => _masker.Apply(text);

        private string Date => _plan.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

        private void WriteHelp(CodeBlock script)
        {
            var generatedNotice = EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt").Trim();
            script.Line("<#");
            script.Line(".SYNOPSIS");
            script.Line("    " + HelpText("Script NTLike : " + Mask(_plan.Title)));
            script.Line(string.Empty);
            script.Line(".DESCRIPTION");
            script.Line("    " + HelpText(generatedNotice));
            script.Line("    " + HelpText("Preset : " + (string.IsNullOrWhiteSpace(_plan.PresetName) ? "(aucun)" : Mask(_plan.PresetName))));
            script.Line("    " + HelpText("Plan créé le : " + Date));
            script.Line("    " + HelpText("Espace de travail : " + _plan.Layout.Root));
            script.Line("    " + HelpText("Étapes : " + StepCount.ToString(CultureInfo.InvariantCulture)));
            var clearText = ClearTextSecrets();
            if (clearText.Count > 0)
            {
                script.Line(string.Empty);
                script.Line("    Attention : ce script contient des données sensibles non chiffrées (en clair ou en Base64) ;");
                script.Line("    le protéger (droits d'accès) et le supprimer après usage :");
                foreach (var item in clearText.Take(MaxListedSecrets))
                {
                    script.Line("    " + HelpText("- " + item));
                }

                if (clearText.Count > MaxListedSecrets)
                {
                    script.Line("    - …");
                }
            }

            var copies = SensitiveCopies();
            if (copies.Count > 0)
            {
                script.Line(string.Empty);
                script.Line("    Contenus sensibles copiés par ce script (absents du script, mais lisibles dans la source et dans la");
                script.Line("    destination, à protéger) :");
                foreach (var item in copies.Take(MaxListedSecrets))
                {
                    script.Line("    " + HelpText("- " + item));
                }

                if (copies.Count > MaxListedSecrets)
                {
                    script.Line("    - …");
                }
            }

            if (Comments && _plan.Issues.Count > 0)
            {
                script.Line(string.Empty);
                script.Line("    Problèmes de planification :");
                foreach (var issue in _plan.Issues)
                {
                    script.Line("    " + HelpText("- " + IssueText(issue)));
                }
            }

            script.Line(string.Empty);
            script.Line("    À exécuter dans Windows PowerShell 5.1, en administrateur, sur l'ordinateur de construction.");
            script.Line("    Enregistrement : UTF-8 avec BOM (sans BOM, Windows PowerShell 5.1 lit le fichier en ANSI).");
            script.Line("    Codes de sortie : 0 = succès ; 1 = arrêt sur échec ou annulation (après retour arrière) ;");
            script.Line("    2 = plan terminé avec des étapes en échec (facultatives ou -ContinueOnError) ;");
            script.Line("    3 = exécution refusée (plan en erreur, reprise impossible, contenu sensible manquant).");
            script.Line("    Ctrl+C (dans une console) arrête l'action en cours puis exécute les retours arrière.");
            script.Line("    Registre : reg.exe import est refusé par les clés réservées à TrustedInstaller (l'exécuteur natif de");
            script.Line("    NTLike les ouvre avec les privilèges de restauration) et peut l'être pour les valeurs protégées par UCPD.");
            script.Line(string.Empty);
            script.Line(".PARAMETER StartAtStep");
            script.Line("    Identifiant de l'étape de reprise : les étapes précédentes sont ignorées. Reprendre à l'intérieur d'une");
            script.Line("    portée (image montée) est refusé sauf avec -ResumeInOpenScopes.");
            script.Line(string.Empty);
            script.Line(".PARAMETER ResumeInOpenScopes");
            script.Line("    Certifie que les images des portées englobant l'étape de reprise sont toujours montées.");
            script.Line(string.Empty);
            script.Line(".PARAMETER ContinueOnError");
            script.Line("    Poursuit le plan après une étape en échec, même si sa politique est l'arrêt.");
            script.Line(string.Empty);
            script.Line(".PARAMETER LogPath");
            script.Line("    Journal horodaté (UTF-8 avec BOM, ajout en fin de fichier). Chaîne vide : pas de journal.");
            script.Line(string.Empty);
            script.Line(".PARAMETER TempDirectory");
            script.Line("    Dossier des fichiers temporaires (scripts PowerShell, fichiers .reg).");
            script.Line(string.Empty);
            script.Line(".PARAMETER Transcript");
            script.Line("    Enregistre aussi une transcription PowerShell à côté du journal.");
            script.Line(string.Empty);
            script.Line(".PARAMETER SensitiveContentDirectory");
            script.Line("    Dossier contenant le contenu des fichiers sensibles absents du script (un fichier par paramètre");
            script.Line("    -SensitiveN, nommé comme indiqué ci-dessous).");
            foreach (var (_, parameter) in _sensitive)
            {
                script.Line(string.Empty);
                script.Line(".PARAMETER " + parameter.Name);
                script.Line("    " + HelpText($"Contenu sensible de {parameter.Path} (étape {parameter.StepNumber}, {parameter.StepId}), en SecureString."));
                script.Line("    " + HelpText($"À défaut : fichier « {parameter.FileName} » de -SensitiveContentDirectory, sinon saisie masquée au démarrage."));
            }

            if (_plan.HasErrors)
            {
                script.Line(string.Empty);
                script.Line(".PARAMETER AllowPlanErrors");
                script.Line("    Exécute le plan malgré ses erreurs de validation (déconseillé).");
            }

            script.Line("#>");
        }

        /// <summary>Copies de contenus sensibles (<see cref="CopyAction.Sensitive"/>) : source, destination et étape.</summary>
        private List<string> SensitiveCopies() =>
            _plan.Steps
                .SelectMany(step => step.Actions.Concat(step.Finally).Concat(step.OpensScope?.Rollback ?? [])
                    .OfType<CopyAction>()
                    .Where(copy => copy.Sensitive)
                    .Select(copy => $"{Mask(copy.Source)} vers {Mask(copy.Destination)} (étape {step.Id})"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>
        /// Données sensibles écrites sans chiffrement dans le script : contenus sensibles inclus à la demande, valeurs de
        /// registre au nom sensible (<see cref="SecretMasker.IsSensitiveName"/>), fichiers non marqués sensibles, lignes de
        /// commande et scripts PowerShell dont le texte contient un secret (valeur connue ou forme détectée par
        /// <see cref="SecretMasker"/>).
        /// </summary>
        private List<string> ClearTextSecrets()
        {
            var items = new List<string>();
            foreach (var step in _plan.Steps)
            {
                var actions = step.Actions.Concat(step.Finally).Concat(step.OpensScope?.Rollback ?? []);
                foreach (var action in actions)
                {
                    switch (action)
                    {
                        case WriteTextFileAction { Sensitive: true } file when _options.IncludeSensitiveContent:
                            items.Add("contenu du fichier " + file.Path);
                            break;
                        case WriteTextFileAction { Sensitive: false } file when !string.Equals(Mask(file.Content), file.Content ?? string.Empty, StringComparison.Ordinal):
                            items.Add("contenu du fichier " + file.Path + " (non marqué sensible)");
                            break;
                        case ApplyRegistryAction registry when RegistryOperationCheck.FirstProblem(registry.Operations, _masker) is null:
                            items.AddRange(SensitiveRegistryValues(registry).Select(v => "valeur de registre " + v));
                            break;
                        case RunProcessAction process when !string.Equals(Mask(ActionText.CommandLineText(process)), ActionText.CommandLineText(process), StringComparison.Ordinal):
                            items.Add($"ligne de commande de {ActionText.ProgramName(process.FileName)} (étape {step.Id})");
                            break;
                        case PowerShellAction script when !string.Equals(Mask(script.Script), script.Script ?? string.Empty, StringComparison.Ordinal):
                            items.Add($"script PowerShell de l'étape {step.Id}");
                            break;
                    }
                }
            }

            return items.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Valeurs écrites dont le nom évoque un secret (<c>DefaultPassword</c>…), au format <c>clé\nom</c>.</summary>
        private static List<string> SensitiveRegistryValues(ApplyRegistryAction action) =>
            action.Operations
                .Where(op => op.Kind == RegistryOperationKind.SetValue && SecretMasker.IsSensitiveName(op.Name))
                .Select(op => op.Key + "\\" + op.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private void WriteParameters(CodeBlock script)
        {
            var parameters = new List<string>
            {
                "[string]$StartAtStep",
                "[switch]$ResumeInOpenScopes",
                "[switch]$ContinueOnError",
                "[string]$LogPath = " + Literal(WinPath.Combine(_plan.Layout.LogDirectory, "ntlike-script.log")),
                "[string]$TempDirectory = " + Literal(WinPath.Combine(_plan.Layout.TempDirectory, "Scripts")),
                "[switch]$Transcript",
                "[string]$SensitiveContentDirectory",
            };
            parameters.AddRange(_sensitive.Select(s => "[System.Security.SecureString]$" + s.Parameter.Name));
            if (_plan.HasErrors)
            {
                parameters.Add("[switch]$AllowPlanErrors");
            }

            script.Line("[CmdletBinding()]");
            script.Line("param(");
            for (var i = 0; i < parameters.Count; i++)
            {
                script.Line("    " + parameters[i] + (i < parameters.Count - 1 ? "," : string.Empty));
            }

            script.Line(")");
        }

        private void WritePlanData(CodeBlock script)
        {
            script.Line("# ----- Données du plan -----");
            script.Line("$script:NtlPlanTitle = " + Literal(Mask(_plan.Title)));
            script.Line("$script:NtlStepCount = " + StepCount.ToString(CultureInfo.InvariantCulture));
            script.Line("$script:NtlDism = " + Literal(_tools.DismPath));
            script.Line("$script:NtlReg = " + Literal(_tools.RegPath));
            script.Line("$script:NtlPowerShell = " + Literal(_tools.PowerShellPath));
            script.Line("$script:NtlMountDirectory = " + Literal(_plan.Layout.MountDirectory));
            script.Line("$script:NtlHiveMounts = " + StringArray(OfflineHives.AllMountedRoots));
            script.Line("$script:NtlPlanErrors = " + StringArray(Errors.Select(IssueText)));
            if (StepCount == 0)
            {
                script.Line("$script:NtlSteps = @()");
            }
            else
            {
                script.Line("$script:NtlSteps = @(");
                for (var i = 0; i < StepCount; i++)
                {
                    var step = _plan.Steps[i];
                    script.Line($"    @{{ Number = {(i + 1).ToString(CultureInfo.InvariantCulture)}; Id = {Literal(step.Id)}; Title = {Literal(Mask(step.Title))}; "
                                + $"Opens = {Literal(step.OpensScope?.ScopeId)}; Closes = {Literal(step.ClosesScope?.ScopeId)} }}");
                }

                script.Line(")");
            }

            if (_sensitive.Count == 0)
            {
                script.Line("$script:NtlSensitiveItems = @()");
            }
            else
            {
                script.Line("$script:NtlSensitiveItems = @(");
                foreach (var (_, p) in _sensitive)
                {
                    script.Line($"    @{{ Name = {Literal(p.Name)}; Step = {p.StepNumber.ToString(CultureInfo.InvariantCulture)}; Always = {Bool(p.InRollback)}; "
                                + $"Path = {Literal(p.Path)}; FileName = {Literal(p.FileName)}; Value = ${p.Name} }}");
                }

                script.Line(")");
            }
        }

        private static void WritePrelude(CodeBlock script)
        {
            var prelude = EmbeddedTemplates.ReadText(PreludeTemplate).TrimStart('\uFEFF');
            foreach (var line in ActionText.SplitLines(prelude.TrimEnd()))
            {
                script.Raw(line.TrimEnd());
            }
        }

        private void WriteMain(CodeBlock script)
        {
            script.Line("# ===========================================================================");
            script.Line("# Exécution du plan");
            script.Line("# ===========================================================================");
            script.Line("try {");
            script.Line("    Initialize-NtlRun" + (_plan.HasErrors ? " -AllowPlanErrors:$AllowPlanErrors" : string.Empty));
            script.Line("    if (-not $script:NtlRefused) {");
            if (MountsImages())
            {
                script.Line("        Clear-NtlInterruptedHives");
            }

            var steps = new CodeBlock();
            for (var i = 0; i < StepCount; i++)
            {
                if (i > 0 && Comments)
                {
                    steps.Line(string.Empty);
                }

                WriteStep(steps, _plan.Steps[i], i + 1);
            }

            if (steps.Count > 0)
            {
                script.Append(steps, 2);
                script.Line(string.Empty);
            }

            script.Line("        Complete-NtlRun");
            script.Line("    }");
            script.Line("}");
            script.Line("catch {");
            script.Line("    Write-NtlLog -Message ('Erreur inattendue : ' + (Get-NtlErrorText $_)) -Level Error");
            script.Line("    if ($script:NtlExitCode -eq 0) {");
            script.Line("        $script:NtlExitCode = 1");
            script.Line("    }");
            script.Line("}");
            script.Line("finally {");
            script.Line("    Close-NtlRun");
            script.Line("}");
            script.Line("exit $script:NtlExitCode");
        }

        /// <summary>
        /// Vrai si le plan ouvre une portée (image montée) ou charge une ruche : les ruches laissées chargées par une
        /// exécution interrompue le gêneraient. Sinon, leur recherche est omise du script.
        /// </summary>
        private bool MountsImages() =>
            _plan.Steps.Any(step => step.OpensScope is not null
                                    || step.Actions.OfType<RunProcessAction>().Any(process => RegCommands.LoadedMountKey(process) is not null));

        private void WriteStep(CodeBlock code, PlanStep step, int number)
        {
            var title = Mask(step.Title);
            if (Comments)
            {
                code.Line("# " + new string('-', 75));
                code.Comment($"Étape {number}/{StepCount} : {title} [{step.Id}]");
                if (!string.IsNullOrWhiteSpace(step.TargetLabel))
                {
                    code.Comment("Cible : " + Mask(step.TargetLabel));
                }

                if (step.OpensScope is { } opened)
                {
                    code.Comment($"Ouvre la portée « {opened.ScopeId} » : retour arrière si le plan s'arrête avant sa fermeture.");
                }

                if (step.ClosesScope is { } closed)
                {
                    code.Comment($"Ferme la portée « {closed.ScopeId} ».");
                }

                if (step.OnFailure == FailurePolicy.Continue)
                {
                    code.Comment("Étape facultative : un échec n'arrête pas le plan.");
                }

                code.Line("# " + new string('-', 75));
            }

            var head = new StringBuilder("Invoke-NtlStep -Number ")
                .Append(number.ToString(CultureInfo.InvariantCulture))
                .Append(" -Id ").Append(Literal(step.Id))
                .Append(" -Title ").Append(Literal(title));
            if (!string.IsNullOrWhiteSpace(step.TargetLabel))
            {
                head.Append(" -Target ").Append(Literal(Mask(step.TargetLabel)));
            }

            if (step.OnFailure == FailurePolicy.Continue)
            {
                head.Append(" -OnFailure Continue");
            }

            if (step.OpensScope is { } scope)
            {
                head.Append(" -OpensScope ").Append(Literal(scope.ScopeId));
            }

            if (step.ClosesScope is { } close)
            {
                head.Append(" -ClosesScope ").Append(Literal(close.ScopeId));
            }

            var current = head.ToString();
            if (step.OpensScope is { Rollback.Count: > 0 } withRollback)
            {
                code.Line(current + " -Rollback @(");
                WriteBlocks(code, step, withRollback.Rollback);
                current = ")";
            }

            code.Line(current + " -Body {");
            var body = new CodeBlock();
            foreach (var action in step.Actions)
            {
                WriteAction(body, step, action);
            }

            code.Append(body, 1);
            current = "}";
            if (step.Finally.Count > 0)
            {
                code.Line(current + " -Finally @(");
                WriteBlocks(code, step, step.Finally);
                current = ")";
            }

            code.Line(current);
        }

        /// <summary>Un bloc de script par action (exécutés indépendamment : finally, retour arrière).</summary>
        private void WriteBlocks(CodeBlock code, PlanStep step, IEnumerable<PlanAction> actions)
        {
            foreach (var action in actions)
            {
                var block = new CodeBlock();
                WriteAction(block, step, action);
                code.Line("    {");
                code.Append(block, 2);
                code.Line("    }");
            }
        }

        private void WriteAction(CodeBlock code, PlanStep step, PlanAction action)
        {
            if (Comments)
            {
                code.Comment(Mask(ActionText.Title(action)));
            }

            switch (action)
            {
                case RunProcessAction process:
                    if (RegCommands.LoadedMountKey(process) is { } mountKey)
                    {
                        code.Line("Clear-NtlStaleHive -MountKey " + Literal(mountKey));
                    }

                    WriteProcess(code, process);
                    break;
                case PowerShellAction script:
                    WritePowerShell(code, step, script);
                    break;
                case WriteTextFileAction file:
                    WriteFile(code, file);
                    break;
                case CopyAction copy:
                    if (copy.Sensitive && Comments)
                    {
                        code.Comment("Contenu sensible : copié depuis la source, absent de ce script et jamais journalisé.");
                    }

                    code.Line($"Copy-NtlItem -Source {Literal(copy.Source)} -Destination {Literal(copy.Destination)} -Recurse {Bool(copy.Recurse)} -Overwrite {Bool(copy.Overwrite)}"
                              + (copy.Sensitive ? " -Sensitive" : string.Empty));
                    break;
                case CreateDirectoryAction directory:
                    code.Line($"New-NtlDirectory -Path {Literal(directory.Path)}");
                    break;
                case DeletePathAction delete:
                    code.Line($"Remove-NtlPath -Path {Literal(delete.Path)} -Recurse {Bool(delete.Recurse)} -IgnoreMissing {Bool(delete.IgnoreMissing)}"
                              + (delete.TakeOwnership ? " -TakeOwnership" : string.Empty));
                    break;
                case MessageAction message:
                    code.Line((message.Level == MessageLevel.Warning ? "Add-NtlWarning" : "Write-NtlLog") + " -Message " + Literal(Mask(message.Message)));
                    break;
                case ApplyRegistryAction registry:
                    WriteRegistry(code, registry);
                    break;
                case UnhidePackagesAction unhide:
                    WriteUnhidePackages(code, step, unhide);
                    break;
                case DismPatternAction dynamic:
                    WriteDismPattern(code, dynamic);
                    break;
                default:
                    code.Line("throw " + Literal($"Type d'action non pris en charge par l'export : {action.GetType().Name}."));
                    break;
            }
        }

        private void WriteProcess(CodeBlock code, RunProcessAction action)
        {
            var sb = new StringBuilder("Invoke-NtlProcess -FileName ").Append(Literal(action.FileName))
                .Append(" -Arguments ").Append(Literal(action.Arguments ?? string.Empty));
            var display = ActionText.CommandLineText(action);
            var masked = Mask(display);
            if (!string.Equals(display, masked, StringComparison.Ordinal))
            {
                sb.Append(" -Display ").Append(Literal(masked));
            }

            sb.Append(" -Description ").Append(Literal(Mask(ActionText.Title(action))));
            var codes = action.SuccessExitCodes.Count == 0 ? [0] : action.SuccessExitCodes;
            if (!codes.SequenceEqual([0]))
            {
                sb.Append(" -SuccessExitCodes ").Append(IntArray(codes));
            }

            if (action.Retries > 0)
            {
                sb.Append(" -Retries ").Append(action.Retries.ToString(CultureInfo.InvariantCulture))
                    .Append(" -RetryDelaySeconds ").Append(Math.Max(0, action.RetryDelaySeconds).ToString(CultureInfo.InvariantCulture));
            }

            if (action.TimeoutSeconds is > 0)
            {
                sb.Append(" -TimeoutSeconds ").Append(action.TimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (action.OutputKind == ProcessOutputKind.Dism)
            {
                sb.Append(" -OutputKind Dism");
            }

            if (!string.IsNullOrEmpty(action.WorkingDirectory))
            {
                sb.Append(" -WorkingDirectory ").Append(Literal(action.WorkingDirectory));
            }

            if (action.AllowFailure)
            {
                sb.Append(" -AllowFailure");
            }

            code.Line(sb.ToString());
        }

        private void WritePowerShell(CodeBlock code, PlanStep step, PowerShellAction action)
        {
            var head = new StringBuilder("Invoke-NtlPowerShellScript -StepId ").Append(Literal(step.Id))
                .Append(" -Description ").Append(Literal(Mask(ActionText.Title(action))));
            if (action.TimeoutSeconds is > 0)
            {
                head.Append(" -TimeoutSeconds ").Append(action.TimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (action.OutputKind == ProcessOutputKind.Dism)
            {
                head.Append(" -OutputKind Dism");
            }

            if (action.AllowFailure)
            {
                head.Append(" -AllowFailure");
            }

            // Le script exporté est en CRLF : l'ici-chaîne restitue des fins de ligne CRLF, ramenées à LF si le
            // script d'origine les utilise (le fichier temporaire est ainsi identique à celui de l'exécuteur natif).
            var text = action.Script ?? string.Empty;
            var style = DetectNewLines(text);
            var lines = HereStringLines(text, style);
            if (lines is not null)
            {
                code.HereString(head + (style == NewLineStyle.Lf ? " -NewLine LF" : string.Empty) + " -Text", lines);
            }
            else
            {
                if (Comments)
                {
                    code.Comment("Script encodé en Base64 (UTF-8) : fins de ligne mixtes ou caractères qu'une ici-chaîne ne peut pas restituer.");
                }

                code.HereString(head + " -Base64", Base64Lines(Encoding.UTF8.GetBytes(action.Script ?? string.Empty)));
            }
        }

        /// <summary>
        /// Démasquage des paquets CBS : script autonome (reg.exe et le fournisseur de registre de PowerShell ne savent pas
        /// ouvrir ces clés avec les privilèges de sauvegarde et de restauration), de même effet que l'écriture native.
        /// </summary>
        private void WriteUnhidePackages(CodeBlock code, PlanStep step, UnhidePackagesAction action)
        {
            if (CbsPackages.MountKeyProblem(action.SoftwareMountKey) is { } problem)
            {
                code.Line("throw " + Literal($"{Mask(ActionText.Title(action))} : {problem}."));
                return;
            }

            WritePowerShell(code, step, new PowerShellAction(RegistryPlanner.BuildUnhidePackagesScript(CbsPackages.PackagesSubKey(action.SoftwareMountKey)))
            {
                Description = ActionText.Title(action),
                TimeoutSeconds = UnhidePackagesTimeoutSeconds,
            });
        }

        private void WriteFile(CodeBlock code, WriteTextFileAction action)
        {
            var noOverwrite = action.Overwrite ? string.Empty : " -NoOverwrite";
            var sensitive = _sensitive.FirstOrDefault(s => ReferenceEquals(s.Action, action)).Parameter;
            if (sensitive is not null)
            {
                if (Comments)
                {
                    code.Comment($"Contenu sensible absent du script : paramètre -{sensitive.Name}, fichier « {sensitive.FileName} » de -SensitiveContentDirectory ou saisie au démarrage.");
                }

                code.Line($"Write-NtlSensitiveFile -Path {Literal(action.Path)} -Name {Literal(sensitive.Name)} -Encoding {action.Encoding}{noOverwrite}");
                return;
            }

            byte[] bytes;
            try
            {
                bytes = TextFileEncodings.GetBytes(action.Content ?? string.Empty, action.Encoding, action.Path);
            }
            catch (InvalidDataException ex)
            {
                // Pour un contenu sensible, le message détaillé citerait un caractère du secret.
                code.Line("throw " + Literal(action.Sensitive
                    ? $"{Mask(ActionText.Title(action))} : le contenu sensible n'est pas représentable en {TextFileEncodings.DisplayName(action.Encoding)}."
                    : ex.Message));
                return;
            }

            if (action.Sensitive)
            {
                if (Comments)
                {
                    code.Comment("Contenu sensible inclus à la demande (Base64, non chiffré) : protéger ce script.");
                }

                code.HereString($"Write-NtlBase64File -Path {Literal(action.Path)}{noOverwrite} -Sensitive -Base64", Base64Lines(bytes));
                return;
            }

            var content = action.Content ?? string.Empty;
            var style = DetectNewLines(content);
            var lines = HereStringLines(content, style);
            if (lines is not null)
            {
                var newLine = style switch
                {
                    NewLineStyle.CrLf => "CRLF",
                    NewLineStyle.Lf => "LF",
                    _ => "None",
                };
                code.HereString($"Write-NtlTextFile -Path {Literal(action.Path)} -Encoding {action.Encoding} -NewLine {newLine}{noOverwrite} -Text", lines);
                return;
            }

            if (Comments)
            {
                code.Comment($"Contenu exact encodé en Base64 ({TextFileEncodings.DisplayName(action.Encoding)}) : fins de ligne mixtes ou caractères spéciaux.");
            }

            code.HereString($"Write-NtlBase64File -Path {Literal(action.Path)}{noOverwrite} -Base64", Base64Lines(bytes));
        }

        private void WriteRegistry(CodeBlock code, ApplyRegistryAction action)
        {
            var title = Mask(ActionText.Title(action));
            if (action.Operations.Count == 0)
            {
                code.Line("Write-NtlLog -Message " + Literal("Aucune opération de registre."));
                return;
            }

            // Toutes les opérations sont validées à l'export : une donnée invalide fait échouer
            // l'action entière sans en appliquer une partie.
            if (RegistryOperationCheck.FirstProblem(action.Operations, _masker) is { } problem)
            {
                code.Line("throw " + Literal($"{title} : {problem}"));
                return;
            }

            if (Comments)
            {
                code.Comment("Import par reg.exe : refus possible pour les clés réservées à TrustedInstaller (l'exécuteur natif utilise les");
                code.Comment("privilèges de restauration) et pour les valeurs protégées par UCPD (Windows 11 24H2 et suivants).");
                var sensitive = SensitiveRegistryValues(action);
                if (sensitive.Count > 0)
                {
                    code.Comment("Attention : donnée sensible en clair dans ce script (" + string.Join(", ", sensitive) + ").");
                }
            }

            var selectKeys = action.Operations
                .Select(op => OfflineHives.SelectKeyFor(op.Key))
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < selectKeys.Count; i++)
            {
                tokens[selectKeys[i]] = selectKeys.Count == 1
                    ? OfflineHives.ControlSetToken
                    : "{ControlSet#" + (i + 1).ToString(CultureInfo.InvariantCulture) + "}";
            }

            var controlSets = string.Empty;
            if (selectKeys.Count > 0)
            {
                if (Comments)
                {
                    code.Comment($"{OfflineHives.ControlSetToken} : jeu de contrôle actif de la ruche SYSTEM hors ligne (valeur Current de la clé Select).");
                }

                code.Line("$controlSets = @{ " + string.Join(
                    "; ",
                    selectKeys.Select(k => Literal(tokens[k]) + " = (Get-NtlControlSet -SelectKey " + Literal(k) + ")")) + " }");
                controlSets = " -ControlSets $controlSets";
            }

            var operations = action.Operations.Select(op =>
            {
                var selectKey = OfflineHives.SelectKeyFor(op.Key);
                return selectKey is null ? op : WithKey(op, op.Key.Replace(OfflineHives.ControlSetToken, tokens[selectKey], StringComparison.OrdinalIgnoreCase));
            }).ToList();

            var index = 0;
            while (index < operations.Count)
            {
                var conditional = operations[index].OnlyIfKeyExists;
                var key = operations[index].Key;
                var segment = operations.Skip(index)
                    .TakeWhile(op => op.OnlyIfKeyExists == conditional
                                     && (!conditional || string.Equals(op.Key, key, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                index += segment.Count;
                if (!conditional)
                {
                    WriteImport(code, segment, title, controlSets);
                    continue;
                }

                code.Line($"if (Test-NtlRegistryKey -Key {Literal(key)}{controlSets}) {{");
                var guarded = new CodeBlock();
                WriteImport(guarded, segment, title + " (si la clé existe)", controlSets);
                code.Append(guarded, 1);
                code.Line("}");
            }
        }

        private static void WriteImport(CodeBlock code, IReadOnlyList<RegistryOperation> operations, string description, string controlSets)
        {
            // Les opérations ont déjà été validées par WriteRegistry.
            var content = RegFileWriter.Write(operations);
            var head = $"Import-NtlRegistry -Description {Literal(description)}{controlSets}";
            var lines = HereStringLines(content, DetectNewLines(content));
            if (lines is not null)
            {
                code.HereString(head + " -Content", lines);
            }
            else
            {
                code.HereString(head + " -Base64", Base64Lines(Encoding.UTF8.GetBytes(content)));
            }
        }

        private static RegistryOperation WithKey(RegistryOperation operation, string key) => new()
        {
            Kind = operation.Kind,
            Key = key,
            Name = operation.Name,
            Type = operation.Type,
            Data = operation.Data,
            Comment = operation.Comment,
            OnlyIfKeyExists = operation.OnlyIfKeyExists,
        };

        private void WriteDismPattern(CodeBlock code, DismPatternAction action)
        {
            var kind = action switch
            {
                RemoveProvisionedAppxAction => "Appx",
                RemoveCapabilitiesAction => "Capability",
                DisableFeaturesAction => "Feature",
                RemovePackagesAction => "Package",
                RemoveDriversAction => "Driver",
                _ => null,
            };
            if (kind is null)
            {
                code.Line("throw " + Literal($"Action DISM dynamique non prise en charge par l'export : {action.GetType().Name}."));
                return;
            }

            var list = DismPatternMatcher.ListArguments(action) + " /English"
                       + (action is RemoveProvisionedAppxAction ? string.Empty : " /Format:List")
                       + " " + CommandLine.Option("LogPath", _plan.Layout.DismLogFile);
            var template = DismPatternMatcher.RemoveArguments(action, ItemPlaceholder, _plan.Layout);
            if (Comments)
            {
                code.Comment("Résolution à l'exécution : liste DISM (/English), motifs comparés avec -like, une commande par élément retenu.");
            }

            var sb = new StringBuilder("Invoke-NtlDismPatternRemoval -Kind ").Append(kind)
                .Append(" -Label ").Append(Literal(DismPatternMatcher.KindLabel(action)))
                .Append(" -Image ").Append(Literal(action.ImagePath))
                .Append(" -Patterns ").Append(StringArray(DismPatternMatcher.NormalizePatterns(action.Patterns)))
                .Append(" -ListArguments ").Append(Literal(list))
                .Append(" -RemoveTemplate ").Append(Literal(template))
                .Append(" -RemoveVerb ").Append(Literal(ActionText.ItemVerb(action)))
                .Append(" -Description ").Append(Literal(Mask(ActionText.Title(action))));
            if (action is DisableFeaturesAction { RemovePayload: true })
            {
                sb.Append(" -IncludeDisabled");
            }

            if (action.ContinueOnItemError)
            {
                sb.Append(" -ContinueOnItemError");
            }

            code.Line(sb.ToString());
        }

        private string IssueText(ValidationIssue issue)
        {
            var severity = issue.Severity switch
            {
                IssueSeverity.Error => "Erreur",
                IssueSeverity.Warning => "Avertissement",
                _ => "Info",
            };
            var path = string.IsNullOrWhiteSpace(issue.Path) ? string.Empty : $" ({issue.Path})";
            return Mask($"[{severity}] {issue.Code} : {issue.Message}{path}");
        }
    }
}
