using System.Text;
using System.Text.RegularExpressions;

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
public sealed record LinuxInput(string Name, string HostPath)
{
    /// <summary>Les étapes suivantes le voient aussi (dépôt de paquets) ; sinon, il disparaît à la fin de la sienne.</summary>
    public bool Stays { get; init; }

    internal string Call => $"ntl_input {(Stays ? "--stay " : string.Empty)}{LinuxShell.Quote(Name)} {LinuxShell.Quote(HostPath)}";
}

/// <summary>Étape prête à exécuter : un fichier bash autonome, ses entrées et ses secrets.</summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre ni le texte ni les secrets.</remarks>
public sealed partial class LinuxScript
{
    /// <summary>
    /// Nom de fichier sans extension, unique dans le plan (<c>003-packages-remove</c>) : il entre dans les scripts et dans le protocole de la
    /// session (<see cref="LinuxShell.Slug"/>).
    /// </summary>
    /// <exception cref="ArgumentException">Autre chose que des lettres et chiffres ASCII, « - », « . » et « _ », ou plus de 100 caractères.</exception>
    public required string Name
    {
        get;
        init => field = SafeName().IsMatch(value) ? value : throw new ArgumentException($"Nom d'étape incorrect : {value}", nameof(value));
    }

    /// <summary>Instructions bash.</summary>
    public required string Body { get; init; }

    public LinuxPlace Place { get; init; } = LinuxPlace.Root;

    /// <summary>
    /// L'étape change les fichiers de l'image que la construction remplace le temps des autres (<c>/etc/resolv.conf</c>, dépôt du support) :
    /// elle voit ceux de l'image, et n'a pas de noms de domaine.
    /// </summary>
    public bool UsesImageFiles { get; init; }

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

    /// <summary>Appel de l'étape, le même dans la session et dans le script exporté.</summary>
    internal string Call => $"ntl_run {(Place == LinuxPlace.Host ? "host" : UsesImageFiles ? "own" : "root")} {LinuxShell.Quote(Name)}";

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

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,99}\z")]
    private static partial Regex SafeName();
}
