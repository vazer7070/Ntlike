using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Dépôts et applications Flatpak de toute la machine.</summary>
public sealed partial class LinuxFlatpakModule : LinuxModule
{
    /// <summary>Identifiant, référence entière (<c>app/x/x86_64/stable</c>) ou motif.</summary>
    [GeneratedRegex(@"^!?[A-Za-z0-9_*?][A-Za-z0-9_.*?/-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_./-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Application();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Remote();

    public override string Section => "flatpaks";

    public override IEnumerable<string> Describe(LinuxOptions options) =>
    [
        .. LinuxModules.Count(options.Flatpaks.Remotes.Count, "dépôt Flatpak", "dépôts Flatpak"),
        .. LinuxModules.Count(options.Flatpaks.Remove.Count(l => l is not ['!', ..]), "Flatpak retiré", "Flatpak retirés"),
        .. LinuxModules.Count(options.Flatpaks.Install.Count + options.Flatpaks.Files.Count, "Flatpak ajouté", "Flatpak ajoutés"),
    ];

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Flatpaks;
        for (var i = 0; i < options.Remove.Count; i++)
        {
            CheckName(context, options.Remove[i], Pattern(), PresetPath.Index("linux.flatpaks.remove", i));
        }

        for (var i = 0; i < options.Install.Count; i++)
        {
            var path = PresetPath.Index("linux.flatpaks.install", i);
            CheckName(context, options.Install[i], Application(), path);
            if (options.Remove.Contains(options.Install[i], StringComparer.Ordinal))
            {
                context.Warn("NTL-LFLT-103", path, $"Application « {options.Install[i]} » retirée et ajoutée.");
            }
        }

        for (var i = 0; i < options.Files.Count; i++)
        {
            if (LinuxArguments.Extension(options.Files[i] ?? string.Empty) is not (".flatpak" or ".flatpakref"))
            {
                context.Error("NTL-LFLT-104", PresetPath.Index("linux.flatpaks.files", i), $"« {options.Files[i]} » n'est ni un .flatpak ni un .flatpakref.");
            }
        }

        for (var i = 0; i < options.Remotes.Count; i++)
        {
            var (remote, path) = (options.Remotes[i], PresetPath.Index("linux.flatpaks.remotes", i));
            if (!Remote().IsMatch(remote.Name ?? string.Empty) || string.IsNullOrWhiteSpace(remote.Url))
            {
                context.Error("NTL-LFLT-102", path + (string.IsNullOrWhiteSpace(remote.Url) ? ".url" : ".name"), $"Dépôt Flatpak « {remote.Name} » incomplet.");
            }
            else if (LinuxArguments.Extension(remote.Url) != ".flatpakrepo")
            {
                context.Warn("NTL-LFLT-105", path + ".url", $"Dépôt Flatpak « {remote.Name} » sans clé : ses applications ne sont pas vérifiées.");
            }
        }

        if (options.Install.Count > 0 && options.Remotes.Count == 0 && context.Image?.Distribution is "ubuntu" or "debian")
        {
            context.Warn("NTL-LFLT-106", "linux.flatpaks.install", "Aucun dépôt Flatpak dans cette image.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Flatpaks;
        var groups = LinuxRemovalRequest.Of(context.Options, context.Image.Family, context.Image.Distribution, context.Image.Architecture).GroupFlatpaks
            .Except(options.Remove, StringComparer.Ordinal).ToList();
        var removed = new List<string>();
        LinuxArguments.Add(removed, "group", groups);
        LinuxArguments.Add(removed, "remove", options.Remove.Where(l => l is not ['!', ..]));
        if (removed.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "flatpaks-remove",
                Title = "Retrait d'applications Flatpak",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Remove,
                Lines = [.. options.Remove, .. groups],
                Body = "ntl_flatpaks_change \"$@\"",
                Arguments = [.. removed, .. LinuxArguments.Kept(options.Remove)],
            };
        }

        if (options.Remotes.Count + options.Install.Count + options.Files.Count == 0)
        {
            yield break;
        }

        var arguments = new List<string>();
        var inputs = new List<LinuxInput>();
        foreach (var remote in options.Remotes)
        {
            LinuxArguments.Add(arguments, "remote", remote.Name);
            if (LinuxArguments.IsHostPath(remote.Url))
            {
                LinuxArguments.Add(arguments, "file", LinuxArguments.Input(inputs, context, "flatpak", remote.Url));
            }
            else
            {
                LinuxArguments.Add(arguments, "url", remote.Url);
            }
        }

        LinuxArguments.Add(arguments, "install", options.Install);
        LinuxArguments.Add(arguments, "bundle", options.Files.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => LinuxArguments.Input(inputs, context, "flatpak", f)));
        yield return new LinuxStep
        {
            Name = "flatpaks-install",
            Title = options.Install.Count + options.Files.Count == 0 ? "Dépôts Flatpak" : "Ajout d'applications Flatpak",
            Phase = PlanPhase.Software,
            Stage = LinuxStage.Install,
            Lines = [.. options.Remotes.Select(r => $"{r.Name} : {r.Url}"), .. options.Install, .. options.Files],
            Body = "ntl_flatpaks_change \"$@\"",
            Arguments = arguments,
            Inputs = inputs,
            NeedsNetwork = true,
            IsLongRunning = true,
        };
    }

    private static void CheckName(LinuxCheckContext context, string? name, Regex expected, string path)
    {
        if (!expected.IsMatch(name ?? string.Empty))
        {
            context.Error("NTL-LFLT-101", path, $"Identifiant Flatpak « {name} » impossible.");
        }
    }
}
