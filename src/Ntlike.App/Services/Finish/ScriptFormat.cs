using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Finish;

/// <summary>Script exporté d'un plan : PowerShell pour une image Windows, bash ou PowerShell qui lance WSL pour une image Linux.</summary>
/// <param name="Name">Nom du langage (« bash »).</param>
/// <param name="Extension">Extension du fichier.</param>
public sealed record ScriptFormat(string Name, string Extension)
{
    private static readonly ScriptFormat PowerShell = new("PowerShell", ".ps1");
    private static readonly ScriptFormat Bash = new("bash", ".sh");

    /// <summary>Filtre de la boîte « Enregistrer ».</summary>
    public string Filter => $"Script {Name} (*{Extension})|*{Extension}" + (this == Bash ? $"|Script PowerShell, dans WSL (*{PowerShell.Extension})|*{PowerShell.Extension}" : string.Empty);

    public static ScriptFormat For(PresetSystem system) => system == PresetSystem.Linux ? Bash : PowerShell;
}
