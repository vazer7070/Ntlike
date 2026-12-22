using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Étapes réunies en un dossier autonome, exécuté sans NTLike par <c>run.sh</c> : fin d'une installation, premier démarrage, snapin FOG.
/// Il contient <c>common.sh</c>, une étape par fichier, <c>inputs/</c> (fichiers de l'ordinateur) et <c>secrets/</c> (0600, effacés après usage).
/// </summary>
public static class LinuxPayload
{
    /// <summary>Fichiers du dossier, avec des chemins relatifs à lui.</summary>
    public static IReadOnlyList<LinuxFile> Files(IEnumerable<LinuxScript> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        var files = new List<LinuxFile>
        {
            new() { Path = "run.sh", Content = LinuxShell.Template("payload.sh"), Mode = "0755" },
            new() { Path = "common.sh", Content = LinuxShell.Common() },
        };
        foreach (var script in scripts)
        {
            files.Add(new LinuxFile { Path = script.Name + ".sh", Content = script.Text() });
            files.AddRange(script.Inputs.Select(i => new LinuxFile { Path = "inputs/" + i.Name, Source = i.HostPath }));
            if (script.Secrets.Count > 0)
            {
                files.Add(new LinuxFile { Path = "secrets/" + script.Name, Content = LinuxShell.Secrets(script.Secrets), Mode = "0600", Sensitive = true });
            }
        }

        return files;
    }
}
