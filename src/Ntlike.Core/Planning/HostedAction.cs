using Ntlike.Core.Execution;

namespace Ntlike.Core.Planning;

/// <summary>
/// Opération que NTLike réalise lui-même (API de FOG, SSH…). Contrairement aux autres actions, elle porte sa description, son
/// exécution et la commande de même effet pour un script exporté : un module en ajoute une sans modifier l'exécuteur,
/// l'aperçu ni l'export.
/// </summary>
/// <remarks>
/// Un enregistrement affiche toutes ses propriétés (<c>ToString</c>) : un secret y est tenu dans un type qui ne le restitue pas.
/// </remarks>
public abstract record HostedAction : PlanAction
{
    /// <summary>Résumé d'une ligne, employé quand <see cref="PlanAction.Description"/> est absente.</summary>
    public abstract string Summary { get; }

    /// <summary>Détails de l'aperçu et de la simulation, une ligne chacun ; au moins une ligne, jamais de secret.</summary>
    public abstract IReadOnlyList<string> Details { get; }

    /// <summary>
    /// Commande de <c>ntlike.exe</c> de même effet, sans le fichier de preset, <c>--yes</c> ni <c>--workspace</c>, que le script exporté ajoute
    /// (ex. <c>fog publish</c>). Null pour une action d'un plan Linux, exporté autrement (<c>BashScriptExporter</c>).
    /// </summary>
    public abstract string? Command { get; }

    /// <summary>Options de <see cref="Command"/> propres à cette action (ex. <c>--item 2</c>), entre guillemets si nécessaire ; jamais de secret.</summary>
    public virtual string? CommandOptions => null;

    /// <summary>Faux si <see cref="Command"/> ne demande jamais de confirmation : elle n'a alors pas d'option <c>--yes</c>.</summary>
    public virtual bool AsksConfirmation => true;

    /// <summary>Vrai si l'opération emploie ce secret en clair ; permet de ne lire que les secrets utiles.</summary>
    public virtual bool UsesSecret(string value) => false;

    /// <summary>
    /// Réalise l'opération. Un échec est une exception, dont le message est montré tel quel ; une réserve passe par
    /// <see cref="IHostedActionContext.Warn"/>. N'est jamais appelée par une simulation.
    /// </summary>
    public abstract Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Contrôle, avant la première étape d'une exécution réelle, ce que l'opération demandera : serveur, compte, droits, place.
    /// Ne modifie rien. Chaque problème passe par <see cref="IHostedActionContext.Fail"/> (une exception compte aussi pour un
    /// problème), une réserve par <see cref="IHostedActionContext.Warn"/>. Un problème arrête l'exécution avant son début.
    /// </summary>
    public virtual Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Faux si <see cref="CheckAsync"/> n'a rien à contrôler : l'opération n'est alors pas annoncée parmi les vérifications.</summary>
    public virtual bool HasChecks => true;
}

/// <summary>Moyens donnés à une <see cref="HostedAction"/> pendant l'exécution d'un plan.</summary>
public interface IHostedActionContext
{
    IProcessRunner Processes { get; }

    IFileSystem Files { get; }

    IToolLocator Tools { get; }

    /// <summary>Service de l'application (ou de la doublure d'un test), ou null.</summary>
    T? GetService<T>()
        where T : class;

    /// <summary>Ligne montrée à l'utilisateur et écrite au journal (secrets connus masqués).</summary>
    void Report(string message);

    /// <summary>Progression de l'action, de 0 à 100.</summary>
    void ReportProgress(double percent);

    /// <summary>Avertissement ajouté au résultat de l'étape.</summary>
    void Warn(string message);

    /// <summary>
    /// Problème qui empêcherait l'opération. Pendant <see cref="HostedAction.CheckAsync"/>, il est retenu et le contrôle
    /// continue ; pendant <see cref="HostedAction.RunAsync"/>, il met fin à l'opération.
    /// </summary>
    void Fail(string message) => throw new InvalidOperationException(message);
}
