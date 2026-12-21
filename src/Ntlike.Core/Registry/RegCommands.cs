using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Registry;

/// <summary>Actions reg.exe de base (chargement/déchargement de ruches hors ligne, import de fichiers .reg).</summary>
public static class RegCommands
{
    /// <summary><c>reg load HKLM\NTLIKE_SOFTWARE "C:\...\config\SOFTWARE"</c>.</summary>
    public static RunProcessAction Load(PlanContext context, string mountedRoot, string hiveFile) =>
        new(context.Tools.RegPath, $"load {CommandLine.QuoteAlways(mountedRoot)} {CommandLine.QuoteAlways(hiveFile)}")
        {
            Description = $"Charger la ruche {WinPath.GetFileName(hiveFile)} dans {mountedRoot}",
        };

    /// <summary><c>reg unload HKLM\NTLIKE_SOFTWARE</c>, avec nouvelles tentatives (poignées ouvertes par un antivirus).</summary>
    public static RunProcessAction Unload(PlanContext context, string mountedRoot) =>
        new(context.Tools.RegPath, $"unload {CommandLine.QuoteAlways(mountedRoot)}")
        {
            Description = $"Décharger {mountedRoot}",
            Retries = 5,
            RetryDelaySeconds = 2,
        };

    /// <summary><c>reg import "fichier.reg"</c> (fichier UTF-16 LE avec BOM).</summary>
    public static RunProcessAction Import(PlanContext context, string regFile, string? description = null) =>
        new(context.Tools.RegPath, $"import {CommandLine.QuoteAlways(regFile)}")
        {
            Description = description ?? $"Importer {WinPath.GetFileName(regFile)}",
        };
}
