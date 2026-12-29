using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>
/// Écarts entre un rapport, le preset et l'hôte de FOG. L'ordinateur a déjà comparé ce que son image attendait : seuls s'ajoutent ici ce que
/// FOG demande et ce que le preset ouvert demande maintenant.
/// </summary>
internal static class ComputerReportReview
{
    public static IReadOnlyList<string> Compare(ComputerReport report, Preset? preset, FogReportHost? host = null, string? fogImage = null)
    {
        var differences = new List<string>();
        if (host is not null)
        {
            CompareHost(report, host, differences);
        }

        if (preset is not null)
        {
            ComparePreset(report, preset, fogImage, host, differences);
        }

        return differences;
    }

    private static void CompareHost(ComputerReport report, FogReportHost host, List<string> differences)
    {
        // Le nom voulu par FOG, sauf si un redémarrage va le donner.
        if (Has(host.Name) && !SameName(host.Name!, report.Name.Current) && !SameName(host.Name!, report.Name.Next))
        {
            differences.Add($"Nom {report.Name.Current}, {host.Name!.Trim()} dans FOG");
        }

        if (host.UseAd is "1" && Has(host.AdDomain))
        {
            if (!report.Domain.Joined)
            {
                if (report.Domain.Expected.Length == 0)
                {
                    differences.Add($"Non joint au domaine {host.AdDomain!.Trim()} demandé par FOG");
                }
            }
            else if (!SameDomain(host.AdDomain!.Trim(), report.Domain.Name))
            {
                differences.Add($"Domaine {report.Domain.Name}, {host.AdDomain!.Trim()} dans FOG");
            }
            else if (Has(host.AdOu) && report.Domain.Unit.Length > 0 && report.Domain.ExpectedUnit.Length == 0 && !SameUnit(host.AdOu!, report.Domain.Unit))
            {
                differences.Add($"Unité {report.Domain.Unit}, {host.AdOu!.Trim()} dans FOG");
            }
        }
    }

    private static void ComparePreset(ComputerReport report, Preset preset, string? fogImage, FogReportHost? host, List<string> differences)
    {
        var isImage = Same(report.Image.Preset, preset.Name);
        if (host is not null && Has(fogImage) && Same(host.ImageName, fogImage) && !isImage && report.Image.Preset.Length > 0)
        {
            // FOG a déployé l'image de ce preset, l'ordinateur en a une autre.
            differences.Add($"Image {report.Image.Preset} au lieu de {preset.Name}");
            return;
        }

        if (!isImage)
        {
            return;
        }

        if (host is not null && Has(host.ImageName) && Has(fogImage) && !Same(host.ImageName, fogImage))
        {
            differences.Add($"Image {host.ImageName!.Trim()} dans FOG, {preset.Name} sur l'ordinateur");
        }

        if (preset.System == PresetSystem.Linux)
        {
            // La suite lit les sections de Windows ; report.sh a déjà comparé le nom et le domaine de l'image Linux.
            return;
        }

        if (!Has(report.Name.Expected) && report.Name.Next.Length == 0 && ExpectedName(preset, report) is { } name && !Same(name, report.Name.Current))
        {
            differences.Add($"Nom {report.Name.Current} au lieu de {name}");
        }

        var join = DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain);
        var joins = join.Mode is not (DomainJoinMode.None or DomainJoinMode.Workgroup) && Has(join.Domain);
        if (joins && report.Domain.Expected.Length == 0 && !(report.Domain.Joined && SameDomain(join.Domain!.Trim(), report.Domain.Name)))
        {
            differences.Add($"Non joint au domaine {join.Domain!.Trim()} du preset");
        }

        // Un rapport raccourci par FOG ne dit pas tous les logiciels.
        if (report.Cut < 5)
        {
            var known = report.Software.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = ComputerReportScript.Software(preset, PostSetupPhase.SetupComplete).Concat(ComputerReportScript.Software(preset, PostSetupPhase.FirstLogon)).Concat(ComputerReportScript.Software(preset, PostSetupPhase.EveryUserFirstLogon)).Where(s => !known.Contains(s)).ToList();
            if (missing.Count > 0)
            {
                differences.Add($"Absent de l'image : {string.Join(", ", missing.Take(5))}{(missing.Count > 5 ? "…" : string.Empty)}");
            }
        }
    }

    /// <summary>Nom que donnerait le preset, s'il est fixe ou ne dépend que du matériel connu du rapport.</summary>
    private static string? ExpectedName(Preset preset, ComputerReport report)
    {
        if (ComputerReportScript.FixedName(preset) is { } name)
        {
            return name;
        }

        var address = report.Computer.Addresses is [var only] ? only : null;
        var first = ComputerNameExpectation.FromPreset(preset, address, report.Computer.Serial)?.Name;
        return first is not null && first == ComputerNameExpectation.FromPreset(preset, address, report.Computer.Serial)?.Name ? first : null;
    }

    private static bool Has(string? text) => !string.IsNullOrWhiteSpace(text);

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>FOG n'accepte que le nom court ; un ordinateur Linux peut porter un nom complet.</summary>
    private static bool SameName(string fog, string actual) => Same(fog, actual) || (!fog.Contains('.', StringComparison.Ordinal) && Same(fog, actual.Split('.')[0]));

    /// <summary>FOG et le preset acceptent le nom court d'un domaine.</summary>
    private static bool SameDomain(string expected, string actual) => Same(expected, actual) || actual.StartsWith(expected + ".", StringComparison.OrdinalIgnoreCase);

    private static bool SameUnit(string expected, string actual) => Same(expected.Replace(", ", ",", StringComparison.Ordinal), actual.Replace(", ", ",", StringComparison.Ordinal));
}
