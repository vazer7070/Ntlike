using System.Text;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Où une étape s'exécute.</summary>
public enum LinuxPlace
{
    /// <summary>Système Linux qui construit : montages, paquetage, ISO.</summary>
    Host,

    /// <summary>Dans l'image, dont la racine est ouverte (chroot).</summary>
    Root,
}

/// <summary>Fichier ou dossier de l'ordinateur montré aux étapes sous <c>$NTL_DIR/inputs/NOM</c>, en lecture seule.</summary>
public sealed record LinuxInput(string Name, string HostPath);

/// <summary>Étape prête à exécuter : un fichier bash autonome, ses entrées et ses secrets.</summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre ni le texte ni les secrets.</remarks>
public sealed class LinuxScript
{
    /// <summary>Nom de fichier sans extension, unique dans le plan (<c>003-packages-remove</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Instructions bash.</summary>
    public required string Body { get; init; }

    public LinuxPlace Place { get; init; } = LinuxPlace.Root;

    /// <summary>Arguments de position (<c>"$@"</c>), écrits dans le fichier.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>
    /// Variables dont la valeur est un chemin de l'ordinateur. Un nom qui commence par <c>OUTPUT</c> désigne un résultat : par SSH, il est
    /// rapporté après l'étape ; les autres chemins sont envoyés avant elle.
    /// </summary>
    public IReadOnlyDictionary<string, string> HostPaths { get; init; } = new Dictionary<string, string>();

    public IReadOnlyList<LinuxInput> Inputs { get; init; } = [];

    /// <summary>Secrets (variable, valeur), transmis par l'entrée standard.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    /// <summary>Cette variable de <see cref="HostPaths"/> désigne un résultat.</summary>
    public static bool IsOutput(string name) => name.StartsWith("OUTPUT", StringComparison.Ordinal);

    /// <summary>Texte du fichier <c>NOM.sh</c>, sans aucun secret : le même dans la session, le script exporté et la charge d'un support.</summary>
    public string Text()
    {
        var text = new StringBuilder("#!/bin/bash\nset -euo pipefail\n. \"${NTL_DIR:=/run/ntlike}/common.sh\"\n");
        if (Place == LinuxPlace.Host)
        {
            text.Append(". \"$NTL_DIR/host.sh\"\n");
        }

        foreach (var (name, path) in HostPaths)
        {
            text.Append(name).Append('=').Append(LinuxShell.HostPath(path)).Append('\n');
        }

        if (Arguments.Count > 0)
        {
            text.Append("set -- ").AppendJoin(' ', Arguments.Select(LinuxShell.Quote)).Append('\n');
        }

        if (Secrets.Count > 0)
        {
            text.Append("ntl_secrets\n");
        }

        return text.Append(Body.ReplaceLineEndings("\n").TrimEnd('\n')).Append('\n').ToString();
    }

    public override string ToString() => Name;
}
