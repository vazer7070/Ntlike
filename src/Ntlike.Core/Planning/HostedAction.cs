using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;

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

    /// <summary>
    /// Vrai si un échec de <see cref="Command"/> dans un script exporté (ou l'absence de ntlike.exe) n'est qu'un avertissement. Pendant une
    /// exécution par NTLike, l'action elle-même le signale par <see cref="IHostedActionContext.Warn"/>.
    /// </summary>
    public virtual bool AllowFailure => false;

    /// <summary>Vrai si l'opération emploie ce secret en clair ; permet de ne lire que les secrets utiles.</summary>
    public virtual bool UsesSecret(string value) => false;

    /// <summary>
    /// Secrets du preset que <see cref="Command"/> lira. Un script exporté demande au début ceux que la commande ne trouvera pas dans le
    /// preset, et les lui donne par son environnement.
    /// </summary>
    public virtual IReadOnlyList<HostedSecret> CommandSecrets => [];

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

    /// <summary>
    /// Ce qui change le résultat de l'opération : une construction interrompue ne reprend après elle que si rien n'y a changé. Jamais de
    /// secret, pas même son empreinte.
    /// </summary>
    public virtual IEnumerable<string?> Definition => [Summary, .. Details, Command, CommandOptions];

    /// <summary>Fichiers et dossiers de l'ordinateur que l'opération lit : s'ils changent, une reprise refait l'étape.</summary>
    public virtual IEnumerable<string> Reads => [];

    /// <summary>L'opération n'a de sens que dans NTLike (<see cref="Command"/> est null) : un script exporté le dit et continue.</summary>
    public virtual bool IsProgramOnly => false;

    /// <summary>L'opération, coupée au milieu, peut être refaite dans une image déjà modifiée (ex. simple lecture).</summary>
    public virtual bool CanRepeat => false;

    /// <summary>
    /// L'opération ne change rien à l'image et n'en lit que les listes de DISM : celles qu'une autre vient de lire lui servent encore.
    /// </summary>
    public virtual bool OnlyReads => false;

    /// <summary>Faux si <see cref="CheckAsync"/> n'a rien à contrôler : l'opération n'est alors pas annoncée parmi les vérifications.</summary>
    public virtual bool HasChecks => true;
}

/// <summary>Secret du preset lu par la commande d'une <see cref="HostedAction"/>.</summary>
/// <param name="path">Chemin dans le preset.</param>
/// <param name="purpose">Libellé de la saisie.</param>
/// <param name="secret">Secret, sans sa valeur.</param>
/// <param name="resolver">Donne sa valeur.</param>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre rien.</remarks>
public sealed class HostedSecret(string path, string purpose, SecretValue secret, ISecretResolver resolver)
{
    public string Path { get; } = path;

    public string Purpose { get; } = purpose;

    public SecretValue Secret { get; } = secret;

    /// <summary>La commande ne le trouve pas dans le preset : saisi, chiffré pour un autre compte, ou dans l'environnement.</summary>
    public bool IsAsked => !Secret.IsEmpty && Secret.Storage != SecretStorage.Plain;

    /// <summary>Variable d'environnement où la commande le lit.</summary>
    public string Variable => Secret.Storage == SecretStorage.Environment ? Secret.Data!.Trim() : PresetSecrets.EnvironmentVariable(Path);

    internal string Value() => resolver.Resolve(Secret, Purpose, Path) ?? string.Empty;

    /// <summary>Liste d'un seul secret, vide s'il n'y en a pas.</summary>
    internal static IReadOnlyList<HostedSecret> Of(string path, string purpose, SecretValue? secret, ISecretResolver resolver) =>
        secret is null ? [] : [new HostedSecret(path, purpose, secret, resolver)];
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

    /// <summary>Ajoute une ligne au rapport de construction, dans la section qu'elle nomme.</summary>
    void Contribute(ReportEntry entry)
    {
    }

    /// <summary>
    /// Problème qui empêcherait l'opération. Pendant <see cref="HostedAction.CheckAsync"/>, il est retenu et le contrôle
    /// continue ; pendant <see cref="HostedAction.RunAsync"/>, il met fin à l'opération.
    /// </summary>
    void Fail(string message) => throw new InvalidOperationException(message);
}
