using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Commands;

/// <summary>Appel d'un programme par une commande de construction.</summary>
/// <param name="Program">Programme lancé.</param>
/// <param name="Arguments">Ligne de commande, jetons remplacés.</param>
/// <param name="SuccessExitCodes">Codes de sortie qui ne sont pas un échec.</param>
public sealed record BuildCommandCall(string Program, string Arguments, IReadOnlyList<int> SuccessExitCodes);

/// <summary>Contenu en ligne, à écrire dans un fichier avant l'exécution et à supprimer ensuite.</summary>
public sealed record PreparedScript(string Path, string Content, TextFileEncoding Encoding);

/// <summary>Commande du preset telle que la construction l'exécute (<see cref="BuildCommandPlanner.Prepare(PlanContext, BuildCommandItem)"/>).</summary>
/// <param name="Name">Nom affiché.</param>
/// <param name="Calls">Appels, dans l'ordre ; le premier échec arrête la commande.</param>
/// <param name="Variables">Variables d'environnement <c>NTLIKE_*</c>.</param>
public sealed record PreparedBuildCommand(string Name, IReadOnlyList<BuildCommandCall> Calls, IReadOnlyList<KeyValuePair<string, string>> Variables)
{
    /// <summary>Fichier à écrire ; null si la commande est lue dans un fichier existant ou lance dism.exe.</summary>
    public PreparedScript? Script { get; init; }

    /// <summary>Fichier existant que la commande exécute, ou null.</summary>
    public string? SourceFile { get; init; }

    public string? WorkingDirectory { get; init; }

    /// <summary>Délai de chaque appel ; 0 = illimité.</summary>
    public int TimeoutSeconds { get; init; }
}
