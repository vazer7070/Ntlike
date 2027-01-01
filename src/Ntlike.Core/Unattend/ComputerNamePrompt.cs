using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Files;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using PowerShellLiteral = Ntlike.Core.Unattend.PowerShellLiteral;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Nom demandé pendant l'installation (<see cref="ComputerNameMode.Prompt"/>) : Windows ne pose plus la question depuis Windows 10. Un
/// script de l'image la pose pendant la passe specialize, écrit la réponse dans le fichier que Windows est en train de lire et la garde
/// pour le premier démarrage, qui renomme l'ordinateur si Windows n'en a pas tenu compte.
/// </summary>
/// <remarks>
/// Le script reste sur le poste, comme ceux des cartes réseau : un poste copié d'une machine de référence demande son propre nom. Sans
/// fenêtre possible, la console demande ; sans console, le nom aléatoire reste et l'échec est gardé avec la réponse.
/// </remarks>
internal static class ComputerNamePrompt
{
    /// <summary>Dossier du script, relatif à la charge utile.</summary>
    public const string Folder = "Naming";

    public const string ScriptName = "ComputerName.ps1";

    /// <summary>
    /// Réponse, relative à la charge utile : lignes <c>name=</c> (nom saisi) ou <c>error=</c> (question impossible), et <c>clone=</c>
    /// (préparation de Windows à laquelle elle répond).
    /// </summary>
    public const string AnswerFile = @"State\ComputerName.txt";

    /// <summary>Réponse gardée, lue sur le poste : <c>Name</c> et <c>Error</c>, vides sans question.</summary>
    public const string AnswerFunction = $$"""
        function Get-NtlikeAskedName {
            # Nom saisi pendant l'installation, ou raison pour laquelle il n'a pas pu l'être. Root : charge utile sur le poste.
            param([string]$Root)
            $found = @{ Name = ''; Error = '' }
            try {
                foreach ($line in [System.IO.File]::ReadAllLines((Join-Path $Root '{{AnswerFile}}'))) {
                    if ($line -match '^name=(\S+)$') { $found.Name = $Matches[1] }
                    elseif ($line -match '^error=(.+)$') { $found.Error = $Matches[1] }
                }
            }
            catch { }
            return $found
        }
        """;

    /// <summary>Raison du refus d'un nom déjà pris par un compte local du preset : Windows ne pourrait pas créer ce compte.</summary>
    public const string AccountProblem = "nom déjà utilisé par un compte local";

    /// <summary>
    /// Commande de la passe specialize ; sans effet dans une image qui n'a pas le script. Sans <c>-NonInteractive</c> : la console doit
    /// pouvoir demander le nom.
    /// </summary>
    public static readonly string Command = $@"cmd.exe /c if exist ""{ScriptPath}"" powershell.exe -NoProfile -ExecutionPolicy Bypass -File ""{ScriptPath}""";

    public const string CommandDescription = "Nom de l'ordinateur";

    private const string ScriptPath = PayloadConventions.RootCmdExpression + @"\" + Folder + @"\" + ScriptName;

    /// <summary>Le fichier de réponses généré par NTLike pose la question.</summary>
    public static bool IsAsked(UnattendOptions? unattend) =>
        unattend is { Enabled: true, ComputerNameMode: ComputerNameMode.Prompt } && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);

    /// <summary>Texte proposé dans la question, nom ou modèle ; null s'il n'y en a pas, ou s'il est refusé.</summary>
    public static string? Proposal(UnattendOptions? unattend) =>
        IsAsked(unattend) && unattend!.ComputerName?.Trim() is { Length: > 0 } text && text != "*" && UnattendValidation.CheckProposedName(text) is null ? text : null;

    /// <summary>Règle du modèle proposé ; null si rien n'est proposé, ou un texte sans jeton.</summary>
    public static ComputerNameRule? ProposedRule(UnattendOptions? unattend) =>
        Proposal(unattend) is { } text && text.Contains('{') ? new ComputerNameRule(text, unattend!.ComputerNameAddress, NetworkAddress.Prefixes(unattend.ComputerNameIgnoredAddresses), unattend.ComputerNameFallback) : null;

    /// <summary>Copie du script dans l'édition montée ; null si le nom n'est pas demandé.</summary>
    public static PlanStep? CreateStep(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IsAsked(context.Preset.Unattend))
        {
            return null;
        }

        return new PlanStep
        {
            Id = context.StepId("unattend.name"),
            Title = "Nom demandé à l'installation",
            Phase = PlanPhase.Unattend,
            TargetLabel = context.Target?.Label,
            Actions =
            [
                new WriteTextFileAction(context.InImage(PayloadConventions.InImage(Folder, ScriptName)), Script(context.Preset))
                {
                    Description = "Script qui demande le nom",
                    Encoding = TextFileEncoding.Utf8Bom,
                    Overwrite = true,
                },
            ],
        };
    }

    /// <summary>Script complet (CRLF).</summary>
    public static string Script(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var logDirectory = PostSetupAnalyzer.NormalizeLogDirectory(preset.PostSetup.LogDirectory) ?? PostSetupPaths.DefaultLogDirectory;
        var accounts = (preset.Unattend.LocalAccounts ?? []).Select(a => a?.Name?.Trim()).OfType<string>().Where(n => n.Length > 0);
        var script = new StringBuilder(PostSetup.PowerShellLiteral.Requirement).Append("\n\n")
            .Append("$NtlLogDirectory = ").Append(PowerShellLiteral.Quote(logDirectory)).Append('\n')
            .Append("$NtlAccounts = ").Append(PowerShellLiteral.Array(accounts)).Append("\n\n")
            .Append(ProblemFunction).Append("\n\n");
        if (ProposedRule(preset.Unattend) is { } rule)
        {
            script.Append(ComputerNamePatternScript.Definition).Append("\n\n");
            AppendProposal(ComputerNamePatternScript.Invocation(rule));
        }
        else
        {
            AppendProposal(PowerShellLiteral.Quote(Proposal(preset.Unattend) ?? string.Empty));
        }

        script
            .Append(EmbeddedTemplates.ReadText("Unattend/ComputerNamePrompt.ps1").TrimEnd()).Append('\n');
        return MediaScripts.ToCrLf(script.ToString());

        void AppendProposal(string value) => script.Append("function Get-NtlProposal { return ").Append(value).Append(" }\n\n");
    }

    /// <summary>Raison du refus d'un nom, avec les règles et les mots de <see cref="ComputerNameRules"/> ; rien si le nom convient.</summary>
    private static readonly string ProblemFunction = $$"""
        function Get-NtlNameProblem([string]$Name) {
            if (-not $Name.Trim()) { return {{Reason(ComputerNameProblem.Empty)}} }
            if ($Name.Length -lt {{ComputerNameRules.MinLength}}) { return {{Reason(ComputerNameProblem.TooShort)}} }
            if ($Name.Length -gt {{ComputerNameRules.MaxLength}}) { return {{Reason(ComputerNameProblem.TooLong)}} }
            if ($Name -cnotmatch '^[A-Za-z0-9-]+\z') { return {{Reason(ComputerNameProblem.InvalidCharacters)}} }
            if (($Name[0] -eq '-') -or ($Name[-1] -eq '-')) { return {{Reason(ComputerNameProblem.EdgeHyphen)}} }
            if ($Name -match '^[0-9]+\z') { return {{Reason(ComputerNameProblem.DigitsOnly)}} }
            if ('{{ComputerNameRules.SddlSidStringList}}'.Split(' ') -contains $Name) { return ({{Reserved(ComputerNameRules.SddlSidStrings)}} -f $Name) }
            if ('{{ComputerNameRules.RfcReservedNameList}}'.Split(' ') -contains $Name) { return ({{Reserved(ComputerNameRules.RfcReservedNames)}} -f $Name) }
            if ('{{ComputerNameRules.WindowsReservedWordList}}'.Split(' ') -contains $Name) { return ({{Reserved(ComputerNameRules.WindowsReservedWords)}} -f $Name) }
            if ($NtlAccounts -contains $Name) { return {{PowerShellLiteral.Quote(AccountProblem)}} }
        }
        """;

    private static string Reason(ComputerNameProblem problem) => PowerShellLiteral.Quote(ComputerNameRules.Describe(string.Empty, problem));

    private static string Reserved(IReadOnlyList<string> names) =>
        PowerShellLiteral.Quote(ComputerNameRules.Describe(names[0], ComputerNameProblem.Reserved).Replace($"« {names[0]} »", "« {0} »", StringComparison.Ordinal));
}
