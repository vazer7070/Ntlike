using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Snaps retirés et ajoutés ; snapd lui-même part avec les paquets.</summary>
public sealed partial class LinuxSnapModule : LinuxModule
{
    [GeneratedRegex("^!?[a-z0-9*?-]*[a-z*?][a-z0-9*?-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [GeneratedRegex("^[a-z0-9-]*[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Snap();

    public override string Section => "snaps";

    public override IEnumerable<string> Describe(LinuxOptions options) => options.Snaps.RemoveSnapd
        ? ["snapd retiré", .. LinuxModules.Count(options.Snaps.Install.Count, "snap ajouté", "snaps ajoutés")]
        :
        [
            .. LinuxModules.Count(options.Snaps.Remove.Count(l => l is not ['!', ..]), "snap retiré", "snaps retirés"),
            .. LinuxModules.Count(options.Snaps.Install.Count, "snap ajouté", "snaps ajoutés"),
        ];

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Snaps;
        for (var i = 0; i < options.Remove.Count; i++)
        {
            CheckName(context, options.Remove[i], Pattern(), PresetPath.Index("linux.snaps.remove", i));
        }

        for (var i = 0; i < options.Install.Count; i++)
        {
            var (snap, path) = (options.Install[i], PresetPath.Index("linux.snaps.install", i));
            CheckName(context, snap.Name, Snap(), path + ".name");
            if (options.Remove.Contains(snap.Name, StringComparer.Ordinal))
            {
                context.Warn("NTL-LSNP-102", path + ".name", $"Snap « {snap.Name} » retiré et ajouté.");
            }

            if (!string.IsNullOrWhiteSpace(snap.File) && string.IsNullOrWhiteSpace(snap.Assertion))
            {
                context.Warn("NTL-LSNP-104", path + ".assertion", $"Snap « {snap.Name} » sans fichier .assert : ni vérifié ni mis à jour.");
            }
        }

        if (options.Install.Count > 0 && (options.RemoveSnapd || context.Options.Packages.RemoveGroups.Contains(LinuxRemovalRequest.SnapdGroup)))
        {
            context.Warn("NTL-LSNP-103", "linux.snaps.install", "snapd retiré : les snaps ajoutés ne serviront pas.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Snaps;
        var removal = LinuxRemovalRequest.Of(context.Options, context.Image.Family, context.Image.Distribution, context.Image.Architecture);
        if (removal.RemovesSnapd)
        {
            yield break;
        }

        var removed = new List<string>();
        LinuxArguments.Add(removed, "group", removal.GroupSnaps.Except(options.Remove, StringComparer.Ordinal));
        LinuxArguments.Add(removed, "remove", options.Remove.Where(l => l is not ['!', ..]));
        if (removed.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "snaps-remove",
                Title = "Retrait de snaps",
                Phase = PlanPhase.RemoveComponents,
                Stage = LinuxStage.Remove,
                Lines = [.. options.Remove, .. removal.GroupSnaps.Except(options.Remove, StringComparer.Ordinal)],
                Body = "ntl_snaps_change \"$@\"",
                Arguments = [.. removed, .. LinuxArguments.Kept(options.Remove)],
                IsLongRunning = true,
            };
        }

        if (options.Install.Count > 0)
        {
            var arguments = new List<string>();
            var inputs = new List<LinuxInput>();
            foreach (var snap in options.Install)
            {
                LinuxArguments.Add(arguments, "install", snap.Name);
                LinuxArguments.Add(arguments, "channel", snap.Channel);
                LinuxArguments.Add(arguments, "classic", snap.Classic ? "yes" : null);
                if (!string.IsNullOrWhiteSpace(snap.File))
                {
                    LinuxArguments.Add(arguments, "file", LinuxArguments.Input(inputs, context, "snap", snap.File));
                    LinuxArguments.Add(arguments, "assertion", string.IsNullOrWhiteSpace(snap.Assertion) ? null : LinuxArguments.Input(inputs, context, "snap", snap.Assertion));
                }
            }

            yield return new LinuxStep
            {
                Name = "snaps-install",
                Title = options.Install.Count == 1 ? "Ajout d'un snap" : "Ajout de snaps",
                Phase = PlanPhase.Software,
                Stage = LinuxStage.Install,
                Lines = [.. options.Install.Select(s => string.IsNullOrWhiteSpace(s.Channel) ? s.Name : $"{s.Name} ({s.Channel})")],
                Body = "ntl_snaps_change \"$@\"",
                Arguments = arguments,
                Inputs = inputs,
                NeedsNetwork = options.Install.Any(s => string.IsNullOrWhiteSpace(s.File)),
                IsLongRunning = true,
            };
        }
    }

    private static void CheckName(LinuxCheckContext context, string? name, Regex expected, string path)
    {
        if (!expected.IsMatch(name ?? string.Empty))
        {
            context.Error("NTL-LSNP-101", path, $"Nom de snap « {name} » impossible.");
        }
    }
}
