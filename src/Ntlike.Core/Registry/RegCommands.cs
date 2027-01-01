using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Registry;

/// <summary>Actions reg.exe de base (chargement/déchargement de ruches hors ligne, import de fichiers .reg).</summary>
public static partial class RegCommands
{
    /// <summary><c>reg load HKLM\NTLIKE_SOFTWARE "C:\...\config\SOFTWARE"</c>.</summary>
    public static RunProcessAction Load(PlanContext context, string mountedRoot, string hiveFile) =>
        new(context.Tools.RegPath, $"load {CommandLine.QuoteAlways(mountedRoot)} {CommandLine.QuoteAlways(hiveFile)}")
        {
            Description = $"Charger la ruche {WinPath.GetFileName(hiveFile)} dans {mountedRoot}",
        };

    /// <summary><c>reg unload HKLM\NTLIKE_SOFTWARE</c>, avec nouvelles tentatives (poignées ouvertes par un antivirus).</summary>
    public static RunProcessAction Unload(PlanContext context, string mountedRoot) => Unload(context.Tools, mountedRoot);

    /// <summary><c>reg import "fichier.reg"</c> (fichier UTF-16 LE avec BOM).</summary>
    public static RunProcessAction Import(PlanContext context, string regFile, string? description = null) =>
        new(context.Tools.RegPath, $"import {CommandLine.QuoteAlways(regFile)}")
        {
            Description = description ?? $"Importer {WinPath.GetFileName(regFile)}",
        };

    /// <summary>
    /// Clé de montage (<c>HKLM\NTLIKE_…</c>) d'une action <c>reg load</c>, ou null si l'action ne charge pas une ruche sous
    /// un nom réservé à NTLike.
    /// </summary>
    public static string? LoadedMountKey(RunProcessAction action) => MountKey(action, "load");

    /// <summary>Clé de montage (<c>HKLM\NTLIKE_…</c>) d'une action <c>reg unload</c>, ou null (voir <see cref="LoadedMountKey"/>).</summary>
    public static string? UnloadedMountKey(RunProcessAction action) => MountKey(action, "unload");

    /// <summary>Déchargement sans contexte de planification (exécuteur).</summary>
    internal static RunProcessAction Unload(IToolLocator tools, string mountedRoot) => Unload(tools.RegPath, mountedRoot);

    /// <param name="regPath">Chemin de reg.exe.</param>
    /// <param name="mountedRoot">Racine de la ruche.</param>
    internal static RunProcessAction Unload(string regPath, string mountedRoot) =>
        new(regPath, $"unload {CommandLine.QuoteAlways(mountedRoot)}")
        {
            Description = $"Décharger {mountedRoot}",
            Retries = 5,
            RetryDelaySeconds = 2,
        };

    private static string? MountKey(RunProcessAction action, string verb)
    {
        ArgumentNullException.ThrowIfNull(action);
        var match = HiveCommand().Match(action.Arguments ?? string.Empty);
        return match.Success && match.Groups["verb"].Value.Equals(verb, StringComparison.OrdinalIgnoreCase)
            ? @"HKLM\" + match.Groups["name"].Value
            : null;
    }

    /// <summary>
    /// <c>load</c> ou <c>unload</c> suivi d'une clé <c>HKLM\NTLIKE_…</c>, entre guillemets ou non. Le programme n'est pas
    /// vérifié (reg.exe peut être configuré) : cette forme d'arguments n'appartient qu'à lui.
    /// </summary>
    [GeneratedRegex(
        @"^\s*(?<verb>load|unload)\s+(?<quote>""?)(?:HKLM|HKEY_LOCAL_MACHINE)\\(?<name>" + OfflineHives.MountPrefix + @"[^\\""\s]+)\k<quote>(?:\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HiveCommand();
}
