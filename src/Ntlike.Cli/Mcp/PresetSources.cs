using System.Security.Cryptography;
using Ntlike.Cli.Planning;
using Ntlike.Core.Assistants;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Mcp;

/// <summary>Début du nom des canaux vers les fenêtres de NTLike ; les tests en ont un à eux.</summary>
internal sealed record PresetLinkName(string Value);

/// <summary>Preset lu pour un outil.</summary>
/// <param name="Preset">Preset, secrets compris : seule sa <paramref name="View"/> sort.</param>
/// <param name="View">Ce qu'un assistant en voit.</param>
/// <param name="File">Fichier ; null si le preset ouvert dans NTLike n'a jamais été enregistré.</param>
/// <param name="Window">Réponse de la fenêtre où il est ouvert ; null s'il ne l'est pas.</param>
internal sealed record OpenedPreset(Preset Preset, PresetView View, string? File, PresetLinkAnswer? Window)
{
    /// <summary>Le fichier n'a pas les dernières modifications.</summary>
    public bool IsUnsaved => Window is { IsModified: true } || File is null;

    /// <summary>Canal de cette fenêtre.</summary>
    public string? Pipe { get; init; }

    /// <summary>Une fenêtre ouverte ne répond pas : elle a peut-être ce fichier, et l'enregistrera par-dessus ce qui y est écrit.</summary>
    public bool MayBeOpen { get; init; }

    /// <summary>Contenu lu du fichier ; null pour le preset ouvert dans NTLike.</summary>
    public byte[]? Bytes { get; init; }

    /// <summary>Réglages du fichier que NTLike ne connaît pas : ils disparaissent dès qu'il l'enregistre.</summary>
    public IReadOnlyList<string> Unknown { get; init; } = [];
}

/// <summary>Trouve un preset : celui ouvert dans la fenêtre de NTLike, ou un fichier.</summary>
internal sealed class PresetSources(PresetLinkName link, SafeOutput output) : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ntlike-mcp-" + Guid.NewGuid().ToString("N")[..12]);

    /// <param name="file">Fichier ; null : le preset ouvert.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CliException">Aucun preset.</exception>
    public async Task<OpenedPreset> OpenAsync(string? file, CancellationToken cancellationToken)
    {
        var path = file is null ? null : HostPaths.ToAbsolute(SafeOutput.Expand(file));
        var windows = await PresetLink.SendToAllAsync(new PresetLinkRequest(PresetLinkAction.Read), link.Value, cancellationToken).ConfigureAwait(false);
        List<PresetLinkWindow> open = [.. windows.Where(w => w.Answer is { Error: null, Content: not null } answer && (path is null || IsSame(answer.File, path)))];
        if (path is null && open.Count > 1)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Plusieurs fenêtres de NTLike sont ouvertes : donnez « preset », ou fermez les autres.");
        }

        if (open.Count > 0)
        {
            var answer = open[0].Answer!;
            var preset = PresetSerializer.Load(answer.Content!).Preset;
            return new OpenedPreset(preset, output.Add(preset), answer.File, answer) { Pipe = open[0].Pipe };
        }

        var mayBeOpen = windows.Any(w => w.Answer is null);
        if (path is null)
        {
            throw new CliException(ExitCodes.InvalidArguments, mayBeOpen
                ? "NTLike est ouvert mais ne répond pas : lancez cette application en administrateur elle aussi, ou donnez « preset »."
                : "Aucun preset n'est ouvert dans NTLike : donnez « preset ».");
        }

        // Une lecture contrôle le fichier (absent, trop gros), l'autre donne les octets : ce sont eux qui comptent.
        PresetFiles.Load(path);
        var bytes = PresetFiles.Bytes(path);
        var loaded = PresetSerializer.Load(bytes, path);
        return new OpenedPreset(loaded.Preset, output.Add(loaded.Preset), path, null)
        {
            Bytes = bytes,
            MayBeOpen = mayBeOpen,
            Unknown = [.. loaded.Issues.Where(i => i.Code == PresetIssueCodes.UnknownProperty).Select(i => i.Path ?? i.Message)],
        };
    }

    private static bool IsSame(string? file, string path) =>
        file is not null && string.Equals(HostPaths.ToAbsolute(file), path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Preset lié à une réponse, un rapport par exemple : ses secrets y seront masqués.</summary>
    public void Know(string? file)
    {
        try
        {
            if (file is not null && File.Exists(file))
            {
                output.Add(PresetSerializer.LoadFile(file).Preset);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            // Sans le preset, la réponse n'a que les masques du moteur, posés à l'écriture du rapport.
        }
    }

    /// <summary>
    /// Fichier à donner à une commande. Un preset pas encore enregistré est écrit sans aucun secret dans un dossier privé : assez pour
    /// un plan, pas pour construire ni pour se connecter.
    /// </summary>
    /// <param name="opened">Preset.</param>
    /// <param name="needsSecrets">La commande emploie les vrais secrets.</param>
    /// <param name="folder">Dossier du preset, à donner à la commande s'il n'est pas celui du fichier.</param>
    public string FileFor(OpenedPreset opened, bool needsSecrets, out string? folder)
    {
        folder = null;
        if (!opened.IsUnsaved)
        {
            return opened.File!;
        }

        if (needsSecrets)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Ce preset n'est pas enregistré : la personne doit d'abord l'enregistrer dans NTLike.");
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_folder);
        }
        else
        {
            Directory.CreateDirectory(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        folder = opened.File is null ? null : Path.GetDirectoryName(opened.File);
        var name = opened.File is null ? "preset" + PresetSerializer.FileExtension : Path.GetFileName(opened.File);
        var content = PresetSerializer.SaveToUtf8Bytes(PresetView.WithoutSecrets(opened.Preset));
        var directory = Directory.CreateDirectory(Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(content))[..12])).FullName;
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Aucun secret dans ces fichiers ; le dossier temporaire sera vidé plus tard.
        }
    }
}
