using System.Globalization;
using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Execution;

/// <summary>Rendu texte d'un plan (aperçu « what-if ») : en-tête, problèmes, étapes numérotées, portées, actions.</summary>
/// <remarks>
/// Les secrets reconnus (options <c>/password:…</c>, valeurs de registre au nom évocateur…) sont masqués et le contenu des
/// fichiers sensibles n'est jamais restitué. Les actions DISM dynamiques affichent leurs motifs : les éléments réels ne
/// sont connus qu'à l'exécution. Fins de ligne : <see cref="Environment.NewLine"/>.
/// </remarks>
public static class PlanTextRenderer
{
    /// <summary>Texte de l'aperçu.</summary>
    /// <param name="plan">Plan à décrire.</param>
    /// <param name="includeCommands">Détaille les actions (lignes de commande, scripts, opérations de registre, motifs).</param>
    public static string Render(BuildPlan plan, bool includeCommands = true) => Render(plan, includeCommands, SecretMasker.Default);

    /// <summary>Texte de l'aperçu, avec le masqueur indiqué (valeurs secrètes connues, voir <see cref="RecordingSecretResolver"/>).</summary>
    /// <param name="plan">Plan à décrire.</param>
    /// <param name="includeCommands">Détaille les actions (lignes de commande, scripts, opérations de registre, motifs).</param>
    /// <param name="masker">Masqueur des secrets (par ex. <c>new SecretMasker(recorder.Values)</c>).</param>
    public static string Render(BuildPlan plan, bool includeCommands, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(masker);
        var sb = new StringBuilder();
        var longSteps = plan.Steps.Count(s => s.IsLongRunning);
        sb.AppendLine("Plan : " + masker.Apply(plan.Title));
        sb.AppendLine("Preset : " + (string.IsNullOrWhiteSpace(plan.PresetName) ? "(aucun)" : masker.Apply(plan.PresetName)));
        sb.AppendLine("Créé le : " + plan.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        sb.AppendLine("Espace de travail : " + masker.Apply(plan.Layout.Root));
        sb.AppendLine("Étapes : " + plan.Steps.Count.ToString(CultureInfo.InvariantCulture)
                      + (longSteps > 0 ? $" (dont {ActionText.Count(longSteps, "longue", "longues")})" : string.Empty));
        sb.AppendLine();
        AppendIssues(sb, plan, masker);

        for (var i = 0; i < plan.Steps.Count; i++)
        {
            sb.AppendLine();
            AppendStep(sb, plan.Steps[i], i + 1, includeCommands, masker);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Titre d'une action sur une ligne (description du planificateur, sinon résumé généré), secrets masqués : à utiliser
    /// par les interfaces pour afficher l'action en cours (<see cref="IExecutionObserver.ActionStarted"/>).
    /// </summary>
    public static string DescribeAction(PlanAction action) => DescribeAction(action, SecretMasker.Default);

    /// <summary>Titre d'une action sur une ligne, secrets masqués par <paramref name="masker"/> (valeurs connues comprises).</summary>
    public static string DescribeAction(PlanAction action, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(masker);
        return masker.Apply(ActionText.Title(action));
    }

    /// <summary>
    /// Détails d'une action (ligne de commande, options, script, opérations de registre, motifs DISM), secrets masqués ;
    /// le contenu d'un fichier sensible n'est jamais restitué.
    /// </summary>
    public static IReadOnlyList<string> DescribeActionDetails(PlanAction action) => DescribeActionDetails(action, SecretMasker.Default);

    /// <summary>Détails d'une action, secrets masqués par <paramref name="masker"/> (valeurs connues comprises).</summary>
    public static IReadOnlyList<string> DescribeActionDetails(PlanAction action, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(masker);
        return ActionText.Details(action, masker);
    }

    /// <summary>Libellé français d'une phase.</summary>
    public static string PhaseLabel(PlanPhase phase) => phase switch
    {
        PlanPhase.Prepare => "Préparation",
        PlanPhase.Mount => "Montage",
        PlanPhase.RemoveComponents => "Suppression de composants",
        PlanPhase.Updates => "Mises à jour",
        PlanPhase.EnableFeatures => "Activation de fonctionnalités",
        PlanPhase.Drivers => "Pilotes",
        PlanPhase.Registry => "Registre",
        PlanPhase.Settings => "Paramètres",
        PlanPhase.Files => "Fichiers",
        PlanPhase.Domain => "Domaine",
        PlanPhase.PostSetup => "Post-installation",
        PlanPhase.Unattend => "Installation automatisée",
        PlanPhase.Deployment => "Déploiement",
        PlanPhase.Cleanup => "Nettoyage",
        PlanPhase.Unmount => "Démontage",
        PlanPhase.Export => "Export",
        PlanPhase.BootImage => "Image de démarrage",
        PlanPhase.Media => "Support d'installation",
        PlanPhase.Iso => "ISO",
        PlanPhase.Artifacts => "Fichiers produits",
        PlanPhase.Commands => "Commandes",
        PlanPhase.Publish => "Publication",
        PlanPhase.Software => "Logiciels",
        _ => phase.ToString(),
    };

    /// <summary>Libellé français d'une gravité.</summary>
    public static string SeverityLabel(IssueSeverity severity) => severity switch
    {
        IssueSeverity.Error => "Erreur",
        IssueSeverity.Warning => "Avertissement",
        _ => "Info",
    };

    private static void AppendIssues(StringBuilder sb, BuildPlan plan, SecretMasker masker)
    {
        if (plan.Issues.Count == 0)
        {
            sb.AppendLine("Aucun problème de planification.");
            return;
        }

        var errors = plan.Issues.Count(i => i.Severity == IssueSeverity.Error);
        var warnings = plan.Issues.Count(i => i.Severity == IssueSeverity.Warning);
        var infos = plan.Issues.Count - errors - warnings;
        var counts = new List<string>();
        if (errors > 0)
        {
            counts.Add(ActionText.Count(errors, "erreur", "erreurs"));
        }

        if (warnings > 0)
        {
            counts.Add(ActionText.Count(warnings, "avertissement", "avertissements"));
        }

        if (infos > 0)
        {
            counts.Add(ActionText.Count(infos, "information", "informations"));
        }

        sb.AppendLine("Problèmes de planification : " + string.Join(", ", counts)
                      + (errors > 0 ? " — le plan ne peut pas être exécuté en l'état." : "."));
        foreach (var issue in plan.Issues.OrderByDescending(i => i.Severity))
        {
            var path = string.IsNullOrWhiteSpace(issue.Path) ? string.Empty : $" ({issue.Path})";
            sb.AppendLine($"  [{SeverityLabel(issue.Severity)}] {issue.Code} : {masker.Apply(ActionText.OneLine(issue.Message) + path)}");
            if (!string.IsNullOrWhiteSpace(issue.Detail))
            {
                sb.AppendLine(masker.Apply("      " + ActionText.OneLine(issue.Detail)));
            }
        }
    }

    private static void AppendStep(StringBuilder sb, PlanStep step, int number, bool includeCommands, SecretMasker masker)
    {
        const string indent = "   ";
        sb.AppendLine(masker.Apply($"{number.ToString(CultureInfo.InvariantCulture)}. {ActionText.OneLine(step.Title)} [{step.Id}]"));
        var facts = new List<string> { "Phase : " + PhaseLabel(step.Phase) };
        if (!string.IsNullOrWhiteSpace(step.TargetLabel))
        {
            facts.Add("cible : " + ActionText.OneLine(step.TargetLabel));
        }

        if (step.IsLongRunning)
        {
            facts.Add("opération longue");
        }

        sb.AppendLine(masker.Apply(indent + string.Join(" — ", facts)));
        if (step.OpensScope is { } opened)
        {
            sb.AppendLine($"{indent}>> Ouvre la portée « {opened.ScopeId} »"
                          + (opened.RequiredFile is null ? string.Empty : masker.Apply($", ignorée si {opened.RequiredFile} est absent")));
            if (opened.Rollback.Count > 0)
            {
                sb.AppendLine($"{indent}   Retour arrière si le plan s'arrête avant sa fermeture :");
                AppendActions(sb, opened.Rollback, indent + "   ", includeCommands, masker);
            }
        }

        if (step.Actions.Count == 0)
        {
            sb.AppendLine(indent + "(aucune action)");
        }

        AppendActions(sb, step.Actions, indent, includeCommands, masker);
        if (step.Finally.Count > 0)
        {
            sb.AppendLine(indent + "Toujours exécuté (finally) :");
            AppendActions(sb, step.Finally, indent, includeCommands, masker);
        }

        if (step.ClosesScope is { } closed)
        {
            sb.AppendLine($"{indent}<< Ferme la portée « {closed.ScopeId} »");
        }

        if (step.OnFailure == FailurePolicy.Continue)
        {
            sb.AppendLine(indent + "Étape facultative : un échec n'arrête pas le plan.");
        }
    }

    private static void AppendActions(StringBuilder sb, IEnumerable<PlanAction> actions, string indent, bool includeCommands, SecretMasker masker)
    {
        foreach (var action in actions)
        {
            sb.AppendLine(masker.Apply($"{indent}- {ActionText.Title(action)}"));
            if (!includeCommands)
            {
                continue;
            }

            foreach (var detail in ActionText.Details(action, masker))
            {
                sb.AppendLine($"{indent}  {detail}");
            }
        }
    }
}
