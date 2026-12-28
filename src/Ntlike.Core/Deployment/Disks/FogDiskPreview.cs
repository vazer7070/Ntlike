namespace Ntlike.Core.Deployment.Disks;

/// <summary>Ce que FOG effacera sur un poste, d'après sa fiche, la règle et son inventaire.</summary>
/// <param name="Text">Disque, ou « À demander », en quelques mots ; vide si rien n'est connu.</param>
/// <param name="Detail">Ce que l'inventaire de FOG ne permet pas de savoir, ou null.</param>
/// <param name="IsUncertain">L'opérateur devra choisir, ou FOG refusera peut-être le poste.</param>
public sealed record FogDiskPreview(string Text, string? Detail = null, bool IsUncertain = false)
{
    /// <summary>Texte entier et détail, pour une infobulle ; null si rien n'est connu.</summary>
    public string? ToolTip => Text.Length == 0 ? null : Detail is null ? Text : Text + Environment.NewLine + Detail;

    /// <summary>Prévoit le disque d'un poste. L'inventaire de FOG ne retient qu'un disque par poste, sans sa taille.</summary>
    /// <param name="rule">Règle que la publication donnera au poste ; null = sa fiche reste comme elle est.</param>
    /// <param name="kernelDevice">Disque principal de sa fiche.</param>
    /// <param name="kernelArgs">Arguments du noyau de sa fiche.</param>
    /// <param name="model">Modèle du disque inventorié (<c>hdmodel</c>).</param>
    /// <param name="serial">Numéro de série du disque inventorié (<c>hdserial</c>).</param>
    public static FogDiskPreview Of(FogTargetDisk? rule, string? kernelDevice, string? kernelArgs, string? model, string? serial)
    {
        var known = string.IsNullOrWhiteSpace(model) ? serial?.Trim() ?? string.Empty : model.Trim();
        var inventory = known.Length == 0 ? null : "Disque inventorié : " + known;
        var device = rule is { KernelDevice.Length: > 0 } ? rule.KernelDevice : kernelDevice?.Trim() ?? string.Empty;
        if (device.Length > 0)
        {
            var parts = device.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return !string.IsNullOrWhiteSpace(serial) && parts.Contains(serial.Trim(), StringComparer.OrdinalIgnoreCase)
                ? new FogDiskPreview(known, "Numéro de série " + serial.Trim())
                : new FogDiskPreview(device, inventory, IsUncertain: known.Length > 0 && !parts.Any(p => p.StartsWith("/dev/", StringComparison.Ordinal)));
        }

        var arguments = (rule?.MergeArguments(kernelArgs) ?? kernelArgs ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (arguments.FirstOrDefault(a => a.StartsWith("diskselect=", StringComparison.Ordinal)) is { } select)
        {
            // Presque tous les postes n'ont qu'un disque : celui de l'inventaire, sauf s'il en a d'autres que FOG n'inventorie pas.
            return select == "diskselect=multi"
                ? new FogDiskPreview(known.Length > 0 ? known : "Le seul", "S'il y en a plusieurs, le poste demande lequel.")
                : new FogDiskPreview("À demander", inventory, IsUncertain: true);
        }

        return arguments.Any(a => a.StartsWith("largesize=", StringComparison.Ordinal)) ? new FogDiskPreview("Le plus grand", inventory)
            : arguments.Any(a => a.StartsWith("smallsize=", StringComparison.Ordinal)) ? new FogDiskPreview("Le plus petit", inventory)
            : new FogDiskPreview(known);
    }
}
