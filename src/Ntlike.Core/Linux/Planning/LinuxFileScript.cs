using System.Globalization;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Instructions bash qui écrivent des <see cref="LinuxFile"/> dans un dossier : les textes sont dans le script, les fichiers de l'ordinateur
/// arrivent par les entrées, les secrets par l'entrée standard, chacun dans sa variable.
/// </summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre pas les secrets.</remarks>
internal sealed class LinuxFileScript
{
    /// <summary>Début des variables qui reçoivent un fichier entier, écrit par NTLike.</summary>
    internal const string WholeFile = "FILE_";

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
            else if (file.Sensitive && LinuxSecretFile.Read(file.Content) is { } values)
            {
                var step = file.Path[(file.Path.LastIndexOf('/') + 1)..];
                body.Add($"ntl_write_secrets {path} {file.Mode} {string.Join(' ', values.Select(v => $"{v.Key}={Variable(LinuxSecretFile.Question(v.Key, step), v.Value)}"))}");
            }
            else if (file.Sensitive)
            {
                var step = file.Path[(file.Path.LastIndexOf('/') + 1)..];
                var name = Variable(LinuxSecretFile.Question(string.Create(CultureInfo.InvariantCulture, $"{WholeFile}{secrets.Count + 1}"), step), file.Content ?? string.Empty);
                body.Add($"ntl_write {path} {file.Mode} \"${name}\"");
            }
            else
            {
                body.Add($"ntl_write {path} {file.Mode} {LinuxShell.Quote(file.Content)}");
            }
        }

        return new LinuxFileScript(string.Join('\n', body), inputs, secrets);

        // Le même secret au même nom n'est demandé qu'une fois.
        string Variable(string name, string value)
        {
            var found = name;
            for (var n = 2; secrets.TryGetValue(found, out var known) && known != value; n++)
            {
                found = string.Create(CultureInfo.InvariantCulture, $"{name}_{n}");
            }

            secrets[found] = value;
            return found;
        }
    }
}
