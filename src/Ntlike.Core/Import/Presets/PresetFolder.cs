using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Import;

/// <summary>
/// Fichiers qu'un preset désigne à partir de son dossier (<c>{preset}</c>, chemins relatifs) : repris dans un preset rangé ailleurs,
/// ils doivent rester les mêmes.
/// </summary>
public static partial class PresetFolder
{
    /// <summary>Résultats (le chemin part de <c>{output}</c>), partages et dossiers d'un serveur ou du poste installé.</summary>
    private static readonly string[] Elsewhere =
    [
        "output", "linux.output.iso", "linux.output.disk", "linux.output.archive.path", "linux.output.content", "postSetup.report", "additions.networkDrives", "linux.shares",
        "deployment.wds.stagingPath", "deployment.network.sharePath", "deployment.upgrade", "unattend.winPEDriverPaths",
    ];

    /// <summary>Copie dont les fichiers sont désignés sans dépendre du dossier du preset ; le même preset si rien n'est à changer.</summary>
    /// <param name="preset">Preset à reprendre ; il n'est pas modifié.</param>
    /// <param name="from">Son dossier.</param>
    /// <param name="to">Dossier du preset d'arrivée ; null s'il n'est pas encore connu.</param>
    public static Preset Keep(Preset preset, string from, string? to)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        if (to is not null && WinPath.EqualsPath(from, to))
        {
            return preset;
        }

        var folder = from.TrimEnd('\\', '/') is { Length: > 0 } trimmed ? trimmed : from;
        var document = PresetTree.ToJson(preset);
        PresetAnonymizer.Walk(document, PresetParts.Defaults, PresetContract.PresetTypeInfo, string.Empty, (path, _, value) =>
            IsFile(path) ? Full(value) : Token().Replace(value, _ => folder));

        var copy = PresetTree.FromJson(document);
        var linux = copy.Linux;

        // Un nom, une adresse ou un fichier : la forme du texte le dit.
        foreach (var repository in linux.Repositories.Add)
        {
            repository.Url = LinuxArguments.IsHostPath(repository.Url) ? Full(repository.Url) : repository.Url;
            repository.Key = repository.Key is { } key && LinuxArguments.IsHostPath(key) ? Full(key) : repository.Key;
        }

        foreach (var remote in linux.Flatpaks.Remotes.Where(r => r.Url is not null && LinuxArguments.IsHostPath(r.Url)))
        {
            remote.Url = Full(remote.Url!);
        }

        foreach (var shortcut in linux.Desktop.Shortcuts.Where(s => s.Icon is not null && LinuxDesktopModule.IsHostFile(s.Icon)))
        {
            shortcut.Icon = Full(shortcut.Icon!);
        }

        foreach (var software in linux.Software.Items.Where(LinuxSoftwareModule.IsHostFile))
        {
            software.Source = Full(software.Source);
        }

        linux.Kernel.Install = linux.Kernel.Install.ConvertAll(p => LinuxKernelModule.IsFile(p) ? Full(p) : p);
        linux.Media.Packages = linux.Media.Packages.ConvertAll(p => LinuxMediaModule.IsFile(p) ? Full(p) : p);
        return copy;

        string Full(string value)
        {
            var text = Token().Replace(value.Trim(), _ => folder);
            return text.Length == 0 || text[0] is '{' or '%' || text.Contains("://", StringComparison.Ordinal) || WinPath.IsRooted(text) || Path.IsPathRooted(text)
                ? text
                : folder + (folder.Contains('/', StringComparison.Ordinal) ? '/' : '\\') + text;
        }
    }

    private static bool IsFile(string path) =>
        (PrivacyMap.Of(path) == PrivacyKind.Path || PrivacyMap.WithoutIndexes(path) is "postSetup.software.source" or "drivers.hardware" or "linux.media.whitelabel")
        && PrivacyMap.WithoutIndexes(path) != "linux.desktop.shortcuts.icon"
        && !Elsewhere.Any(e => PresetParts.IsWithin(PrivacyMap.WithoutIndexes(path), e));

    [GeneratedRegex(@"\{preset\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Token();
}
