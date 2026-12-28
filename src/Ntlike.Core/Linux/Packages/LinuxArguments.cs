using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Arguments « genre valeur » des fonctions bash des paquets, et fichiers de l'ordinateur qu'elles emploient.</summary>
internal static class LinuxArguments
{
    public static void Add(List<string> arguments, string kind, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            arguments.Add(kind);
            arguments.Add(value.Trim());
        }
    }

    public static void Add(List<string> arguments, string kind, IEnumerable<string?> values)
    {
        foreach (var value in values)
        {
            Add(arguments, kind, value);
        }
    }

    /// <summary>Exceptions « !nom » d'une liste de retraits.</summary>
    public static IEnumerable<string> Kept(IEnumerable<string?> lines) =>
        lines.OfType<string>().Where(l => l is ['!', _, ..]).SelectMany(l => new[] { "keep", l[1..].Trim() });

    /// <summary>Déclare un fichier de l'ordinateur ; son nom dans l'étape garde l'extension, dont les gestionnaires de paquets ont besoin.</summary>
    public static string Input(List<LinuxInput> inputs, LinuxPlanContext context, string prefix, string path)
    {
        var name = $"{prefix}-{inputs.Count + 1}{Extension(path)}";
        inputs.Add(new LinuxInput(name, context.HostPath(path)));
        return name;
    }

    /// <summary>Vrai pour un fichier ou un dossier de l'ordinateur, faux pour une adresse.</summary>
    public static bool IsHostPath(string text) =>
        text is ['/' or '\\' or '{', ..] || text is [var drive, ':', '\\' or '/', ..] && char.IsAsciiLetter(drive)
        || !text.Contains(':') && (text.StartsWith('.') || Extension(text).Length > 0 || KeyExtensions.Any(e => text.EndsWith(e, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Extension d'un paquet ou d'un dépôt, vide pour un dossier (<c>depot-1.0</c>).</summary>
    public static string Extension(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.IndexOf(".pkg.tar", StringComparison.Ordinal) is var package and >= 0)
        {
            return name[package..];
        }

        return Extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
    }

    private static readonly string[] KeyExtensions = [".key", ".pub", ".pem"];

    private static readonly string[] Extensions = [".deb", ".rpm", ".repo", ".snap", ".assert", ".flatpak", ".flatpakref", ".flatpakrepo", ".asc", ".gpg"];
}
