using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Choix et lecture de fichiers de script, communs aux pages.</summary>
internal sealed class ScriptFiles(string title, ProjectSession session, IDialogService dialogs, IClipboardService clipboard, IPlanInputs inputs) : ITextOrFileHost
{
    public const string ScriptFilter = "Scripts (*.ps1;*.cmd;*.bat;*.reg)|*.ps1;*.cmd;*.bat;*.reg|Tous les fichiers (*.*)|*.*";

    private const string OneScriptFilter = "Scripts (*.ps1;*.cmd;*.bat)|*.ps1;*.cmd;*.bat|Tous les fichiers (*.*)|*.*";

    private IntegrationPaths Paths => IntegrationPaths.FromSession(session);

    /// <summary>Dossier du preset : point de départ des boîtes de dialogue.</summary>
    public string? InitialDirectory => Paths.PresetDirectory;

    public string? Resolve(string? path) => Paths.Resolve(path);

    public string Portable(string path) => Paths.MakePortable(path);

    public string? BrowseScript(string? current)
    {
        var resolved = Resolve(current);
        return dialogs.OpenFile("Choisir un script", OneScriptFilter, resolved is null ? InitialDirectory : WinPath.GetDirectoryName(resolved)) is { Length: > 0 } file
            ? Portable(file)
            : null;
    }

    public void Copy(string text) => clipboard.SetText(text);

    public string? ReadScript(string path)
    {
        try
        {
            if (Resolve(path) is { } resolved && inputs.TryReadText(resolved) is { } text)
            {
                return text;
            }

            dialogs.ShowError(title, $"Fichier introuvable : {WinPath.GetFileName(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            dialogs.ShowError(title, $"Lecture impossible : {ex.Message}");
        }

        return null;
    }

    /// <summary>Script du preset pour un fichier : un .reg est converti, les autres restent des fichiers.</summary>
    /// <returns>Null si le fichier est illisible ; l'erreur a été affichée.</returns>
    public ScriptItem? CreateScript(string path)
    {
        if (!RegFileScript.IsRegFile(path))
        {
            return new ScriptItem
            {
                Name = WinPath.GetFileNameWithoutExtension(path),
                Path = Portable(path),
                Kind = ScriptItemViewModel.KindOf(path) ?? ScriptKind.PowerShell,
            };
        }

        if (ReadScript(path) is not { } text)
        {
            return null;
        }

        if (RegFileScript.Create(path, text) is { } script)
        {
            return script;
        }

        dialogs.ShowError(title, $"Fichier de registre illisible : {WinPath.GetFileName(path)}");
        return null;
    }
}
