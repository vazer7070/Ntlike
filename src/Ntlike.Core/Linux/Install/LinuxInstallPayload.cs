using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Install;

/// <summary>
/// Étapes de la fin de l'installation : le dossier <c>ntlike/</c> du support et son lanceur <c>install.sh</c>, que l'installeur appelle quand
/// le système est en place dans <c>/target</c>. Le lanceur monte ce qu'il faut, n'arrête jamais l'installation et garde les journaux dans
/// <c>/var/log/ntlike/install</c> du système installé.
/// </summary>
public static class LinuxInstallPayload
{
    /// <summary>Lanceur, dans le dossier <see cref="LinuxMedia.PayloadFolder"/> du support.</summary>
    public const string Launcher = "install.sh";

    /// <summary>Programme de l'initrd que l'installeur Debian lance à la fin (<c>install/hook.sh</c>) ; <c>ntl_installer_hook</c> le pose au même endroit.</summary>
    internal const string DebianHook = "usr/lib/finish-install.d/06zntlike";

    /// <summary>Fichier que le lanceur laisse au premier démarrage : les étapes de fin d'installation sont faites. Effacé avec le dossier.</summary>
    internal const string Mark = LinuxFirstBoot.Folder + "/installed";

    /// <summary>Fichiers à joindre au support ; vide sans étape.</summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="steps">Étapes de <see cref="LinuxWork.Install"/> ; pour un installeur sans système racine, celles de sa cible d'abord.</param>
    public static IReadOnlyList<LinuxFile> Files(LinuxPlanContext context, IReadOnlyList<LinuxStep> steps)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        return steps.Count == 0
            ? []
            :
            [
                .. LinuxPayload.Files(context, steps).Select(f => new LinuxFile { Path = $"{LinuxMedia.PayloadFolder}/{f.Path}", Content = f.Content, Source = f.Source, Mode = f.Mode, Sensitive = f.Sensitive }),
                new LinuxFile { Path = $"{LinuxMedia.PayloadFolder}/{Launcher}", Content = LinuxShell.Template("install/install.sh"), Mode = "0755" },
            ];
    }

    /// <summary>L'étape garde un secret en clair ; celle des comptes n'a que des empreintes.</summary>
    internal static bool HasClearSecret(LinuxStep step) => step.Secrets.Count > 0 && step.Name != "accounts";

    /// <summary>
    /// Signale les secrets que ces étapes laissent en clair sur le support. La phrase de passe du disque a son propre avertissement. Servis par
    /// le réseau, ils sont déjà nommés par <c>NTL-PXE-131</c>.
    /// </summary>
    internal static void WarnSecrets(LinuxPlanContext context, IReadOnlyList<LinuxStep> steps)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        if (LinuxNetworkSettings.IsRequested(context.Common.Preset) && context.HasIso)
        {
            return;
        }

        if (steps.Where(s => HasClearSecret(s) && s.Name != "disk-recovery").SelectMany(s => s.SecretNames.Count > 0 ? s.SecretNames : [s.Title]).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } titles)
        {
            context.Common.AddIssue(
                IssueSeverity.Warning, "NTL-LINS-003", "Secrets lisibles sur le support.", "linux.install",
                "Quiconque tient le support peut les lire : " + string.Join(", ", titles));
        }
    }

    /// <summary>Commande de fin d'installation qui appelle le lanceur s'il est sur le support ; elle réussit toujours.</summary>
    /// <param name="folder">Dossier <c>ntlike</c> vu par l'installeur (<c>/cdrom/ntlike</c>).</param>
    /// <param name="answers">Installation : le nom d'ordinateur propre à un profil, jetons compris, remplace celui des étapes.</param>
    public static string Command(string folder, LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var host = answers.OwnHostName is { } name ? $"NTL_HOST={LinuxShell.Quote(name)} " : string.Empty;
        return $"if [ -f {folder}/{Launcher} ]; then {host}sh {folder}/{Launcher}; fi";
    }
}
