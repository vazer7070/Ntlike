using System.Globalization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Scripts qui relèvent le matériel d'un ordinateur dans un fichier <see cref="HardwareList.Extension"/>.</summary>
public static class HardwareScripts
{
    /// <summary>Script à lancer sur un ordinateur, sans rien y installer.</summary>
    public const string ExportFileName = "Export-NtlikeHardware.ps1";

    /// <summary>Script du kit réseau, lancé dans WinPE.</summary>
    public const string WinPEFileName = "materiel.vbs";

    /// <summary>Dossier du partage où le kit réseau écrit un fichier par poste.</summary>
    public const string ShareFolder = "Materiel";

    /// <summary>Fonctions PowerShell 5.1 communes : <c>Get-NtlikeDevice</c>, <c>Get-NtlikeMissingDriver</c>, <c>Get-NtlikeDisk</c>.</summary>
    public static string Devices() => EmbeddedTemplates.ReadText("Drivers/Devices.ps1").ReplaceLineEndings("\r\n").TrimEnd();

    /// <summary>Contenu d'<see cref="ExportFileName"/> (à écrire en UTF-8 avec BOM) : <c>-Path</c> choisit le fichier écrit, dont le chemin est affiché.</summary>
    public static string Export() => Fill("Drivers/" + ExportFileName).Replace("@@DEVICES@@", Devices(), StringComparison.Ordinal);

    /// <summary>
    /// Contenu de <see cref="WinPEFileName"/> (ASCII). Arguments : dossier de destination, lecteur du partage. Les disques sont lus par le même code que
    /// celui de la règle du disque cible.
    /// </summary>
    public static string WinPE()
    {
        var disks = EmbeddedTemplates.ReadText("Deployment/TargetDisk.vbs").ReplaceLineEndings("\r\n");
        var start = disks.IndexOf("'#inventory", StringComparison.Ordinal);
        var end = disks.IndexOf("Function Gigabytes", StringComparison.Ordinal);
        return start < 0 || end < start
            ? throw new InvalidOperationException("TargetDisk.vbs : lecture des disques introuvable.")
            : "' " + ScriptText.ToAscii(ScriptText.GeneratedHeader()) + "\r\n" + Fill("Drivers/Materiel.vbs").Replace("@@DISKS@@", disks[start..end].TrimEnd(), StringComparison.Ordinal);
    }

    private static string Fill(string template) => EmbeddedTemplates.ReadText(template).ReplaceLineEndings("\r\n")
        .Replace("@@HEADER@@", ScriptText.GeneratedHeader(), StringComparison.Ordinal)
        .Replace("@@EXTENSION@@", HardwareList.Extension, StringComparison.Ordinal)
        .Replace("@@FORMAT@@", HardwareList.FormatName, StringComparison.Ordinal)
        .Replace("@@VERSION@@", HardwareList.CurrentVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
