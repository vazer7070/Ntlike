using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Fichier des secrets d'une étape jointe à un dossier (<see cref="LinuxPayload"/>) : ce que lit <c>ntl_secrets</c>, une ligne « NOM=base64 »
/// par secret. Sa première ligne le fait reconnaître où qu'il soit copié : le script exporté demande alors chaque secret, et non le fichier.
/// </summary>
public static partial class LinuxSecretFile
{
    /// <summary>Première ligne ; <c>ntl_secrets</c> ne la lit pas.</summary>
    internal const string Header = "# ntlike:secrets";

    /// <summary>Contenu du fichier : à placer dans un <see cref="LinuxFile"/> ou une action marqués <c>Sensitive</c>.</summary>
    /// <param name="secrets">Variables et valeurs.</param>
    public static string Write(IReadOnlyDictionary<string, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        return Header + "\n" + LinuxShell.Secrets(secrets);
    }

    /// <summary>Variables et valeurs d'un contenu écrit par <see cref="Write"/> ; null si ce n'en est pas un.</summary>
    public static IReadOnlyDictionary<string, string>? Read(string? content)
    {
        if (content?.StartsWith(Header + "\n", StringComparison.Ordinal) != true)
        {
            return null;
        }

        return content.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split('=', 2))
            .ToDictionary(p => p[0], p => Encoding.UTF8.GetString(Convert.FromBase64String(p[1])), StringComparer.Ordinal);
    }

    /// <summary>Nom de la question d'un secret : sa variable, puis l'étape (<c>SECRET_software_agent</c>), sans le numéro qui change d'un système à l'autre.</summary>
    /// <param name="variable">Variable lue par l'étape.</param>
    /// <param name="step">Nom de l'étape ou du fichier.</param>
    internal static string Question(string variable, string step) => variable + "_" + Unsafe().Replace(StepNumber().Replace(step, string.Empty), "_");

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex Unsafe();

    [GeneratedRegex("^[0-9]+-")]
    private static partial Regex StepNumber();
}
