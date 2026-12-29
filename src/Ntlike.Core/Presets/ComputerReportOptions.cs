namespace Ntlike.Core.Presets;

/// <summary>
/// Rapport de chaque ordinateur déployé : image reçue, nom, domaine, client FOG, pilotes, logiciels, durées et erreurs, avec un verdict.
/// Il est écrit dans le dossier des journaux et ne contient aucun secret.
/// </summary>
public sealed class ComputerReportOptions
{
    /// <summary>Écrit le rapport à la fin du premier démarrage, même après un échec, et le refait tant qu'une étape attend.</summary>
    public bool Enabled { get; set; }

    /// <summary>Envoie le rapport à FOG par un snapin à part, publié avec ceux des logiciels.</summary>
    public bool SendToFog { get; set; } = true;

    /// <summary>Dossier partagé où l'ordinateur dépose son rapport avec son propre compte (<c>\\serveur\partage\dossier</c>) ; null = aucun.</summary>
    public string? Folder { get; set; }

    /// <summary>Refait le rapport à chaque démarrage, même quand plus rien n'attend.</summary>
    public bool EveryStartup { get; set; }

    /// <summary>
    /// Compare aussi Windows au preset : applications, capacités, fonctionnalités, fichiers, services, tâches et réglages. Une différence
    /// est à vérifier.
    /// </summary>
    public bool Compare { get; set; }

    /// <summary>Périphériques qui ne comptent pas dans le verdict : nom ou identifiant matériel, <c>*</c> et <c>?</c> acceptés.</summary>
    public List<string> IgnoredDevices { get; set; } = new();
}
