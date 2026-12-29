using Ntlike.Core.Presets;

namespace Ntlike.Core.SecureBoot;

/// <summary>Chargeurs que la construction produira, d'après les fichiers de la source et les choix du preset.</summary>
public static class BootForecast
{
    /// <summary>Prévoit les supports et le disque des PC.</summary>
    /// <param name="preset">Preset.</param>
    /// <param name="source">Lecture de l'ISO ou du dossier source.</param>
    public static BootAudit Of(Preset preset, BootAudit source)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(source);
        var rows = new List<BootAuditRow>();
        var problems = new List<string>();
        var older = Find(source, "boot.wim", "EFI", "bootmgfw.efi");
        var newer = Find(source, "boot.wim", "EFI_EX", "bootmgfw_EX.efi");
        if (preset.Output.CreateIso)
        {
            Media("ISO produite", preset.Output.IsoBootCertificate);
        }

        var network = preset.Deployment.Network;
        if (network.Enabled)
        {
            if (network.KitImageSource == NetworkKitImageSource.MediaBootImage)
            {
                if (network.BootCertificate == IsoBootCertificate.Auto && source.Rows.FirstOrDefault(r => r.IsEntry && r.Place.EndsWith("efi/boot", StringComparison.OrdinalIgnoreCase)) is { } original)
                {
                    rows.Add(original with { Place = "Kit réseau", Files = [original.File] });
                }
                else
                {
                    Media("Kit réseau", network.BootCertificate);
                }
            }
            else if (network.KitImageSource != NetworkKitImageSource.None)
            {
                problems.Add("Kit réseau : le chargeur vient de l'ADK, il est lu à la construction.");
            }
        }

        // bcdboot copie le fichier de l'image installée ; le kit seul peut prendre celui de 2023.
        var installed = Find(source, "install.", "EFI", "bootmgfw.efi");
        var installedNewer = Find(source, "install.", "EFI_EX", "bootmgfw_EX.efi");
        if (installed is not null)
        {
            rows.Add(Entry("Disque des PC", installed));
            if (network is { Enabled: true, UseBootEx: true } && installedNewer is not null)
            {
                rows.Add(network.ForceBootEx
                    ? Entry("Disque des PC, par le kit réseau", installedNewer)
                    : Entry("Disque des PC, par le kit réseau", installedNewer) with { Results = [.. source.Families.Select((f, i) => Takes2023(f) ? installedNewer.Results[i] : installed.Results[i])] });
            }
        }
        else
        {
            problems.AddRange(source.Problems.Where(p => p.StartsWith("install.", StringComparison.OrdinalIgnoreCase)).Select(p => "Disque des PC : " + p));
        }

        if (rows.Count == 0 && problems.Count == 0)
        {
            problems.Add("Aucun fichier de démarrage de Windows lu dans la source.");
        }

        if (preset.Updates.Packages.Any(p => p is { Enabled: true }) || preset.Updates.Online is { Enabled: true })
        {
            problems.Add("Une mise à jour cumulative peut remplacer ces fichiers : ils sont relus après la construction.");
        }

        return new BootAudit { Source = source.Source, Families = source.Families, Rows = rows, Problems = problems };

        void Media(string place, IsoBootCertificate choice)
        {
            if (choice is IsoBootCertificate.UefiCa2023 or IsoBootCertificate.Both && newer is null)
            {
                problems.Add($"{place} : boot.wim n'a pas le chargeur 2023.");
                return;
            }

            if ((choice == IsoBootCertificate.Pca2011 ? older : newer ?? older) is { } loader)
            {
                rows.Add(Entry(place, loader));
            }

            if (choice == IsoBootCertificate.Both && older is not null)
            {
                rows.Add(Entry(place + " · efi/boot2011", older) with { IsEntry = false });
            }
        }
    }

    private static bool Takes2023(FirmwareTrust family) => family.Trusted.Contains(BootAuthority.WindowsUefiCa2023);

    private static BootAuditRow Entry(string place, BootAuditRow row) => row with { Place = place, IsEntry = true };

    /// <summary>Gestionnaire de démarrage d'une image de la source ; la dernière image de boot.wim est celle de l'installation.</summary>
    private static BootAuditRow? Find(BootAudit source, string image, string folder, string name)
    {
        foreach (var row in source.Rows.Reverse())
        {
            if (row.Place.StartsWith(image, StringComparison.OrdinalIgnoreCase) && row.Place.EndsWith(" · Windows/Boot/" + folder, StringComparison.OrdinalIgnoreCase)
                && !row.Place.Contains("WinRE", StringComparison.OrdinalIgnoreCase)
                && row.Files.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } file)
            {
                return row with { Files = [file] };
            }
        }

        return null;
    }
}
