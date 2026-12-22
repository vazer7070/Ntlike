using System.Globalization;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Instructions bash qui écrivent des <see cref="LinuxFile"/> dans un dossier : les textes sont dans le script, les fichiers de l'ordinateur
/// arrivent par les entrées, les secrets par l'entrée standard.
/// </summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre pas les secrets.</remarks>
internal sealed class LinuxFileScript
{
    private LinuxFileScript(string body, IReadOnlyList<LinuxInput> inputs, IReadOnlyDictionary<string, string> secrets) => (Body, Inputs, Secrets) = (body, inputs, secrets);

    public string Body { get; }

    public IReadOnlyList<LinuxInput> Inputs { get; }

    public IReadOnlyDictionary<string, string> Secrets { get; }

    /// <param name="files">Fichiers à écrire.</param>
    /// <param name="folder">Dossier absolu, sans « / » final ; vide = la racine (<c>NTL_TARGET</c>).</param>
    /// <param name="inputPrefix">Début du nom des entrées, unique dans le plan.</param>
    public static LinuxFileScript For(IEnumerable<LinuxFile> files, string folder, string inputPrefix)
    {
        var body = new List<string>();
        var inputs = new List<LinuxInput>();
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var path = LinuxShell.Quote($"{folder}/{file.Path}");
            if (file.Source is { } source)
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"{inputPrefix}-{inputs.Count + 1}");
                inputs.Add(new LinuxInput(name, source));
                body.Add($"ntl_copy {LinuxShell.Quote(name)} {path}");
            }
            else if (file.Sensitive)
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"SECRET_{secrets.Count + 1}");
                secrets.Add(name, file.Content ?? string.Empty);
                body.Add($"ntl_write {path} {file.Mode} \"${name}\"");
            }
            else
            {
                body.Add($"ntl_write {path} {file.Mode} {LinuxShell.Quote(file.Content)}");
            }
        }

        return new LinuxFileScript(string.Join('\n', body), inputs, secrets);
    }
}
