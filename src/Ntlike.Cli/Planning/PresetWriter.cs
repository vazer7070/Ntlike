using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;

namespace Ntlike.Cli.Planning;

/// <summary>Enregistre un preset ; le fichier qu'il remplace reste dans l'historique.</summary>
internal sealed class PresetWriter(PresetHistory history, ErrorConsole errors)
{
    /// <summary>Écrit le preset et retourne son chemin complet.</summary>
    /// <exception cref="CliException">Écriture impossible.</exception>
    public string Save(string path, Preset preset)
    {
        var full = HostPaths.ToAbsolute(path);
        Try(() => history.Keep(full));
        return OutputFiles.WriteBytes(full, PresetSerializer.SaveToUtf8Bytes(preset), sensitive: PresetSecrets.HasPlainSecrets(preset));
    }

    /// <summary>Note la construction qui emploie ce preset, tel qu'il est dans son fichier.</summary>
    public void Record(string path, BuildIdentity? build)
    {
        if (build is not null)
        {
            Try(() => history.Record(HostPaths.ToAbsolute(path), PresetSerializer.LoadFile(HostPaths.ToAbsolute(path)).Preset, build));
        }
    }

    /// <summary>L'historique est un filet : son échec n'empêche ni l'enregistrement, ni la construction.</summary>
    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            errors.Console.WriteWarning($"Historique non tenu : {ex.Message}");
        }
    }
}
