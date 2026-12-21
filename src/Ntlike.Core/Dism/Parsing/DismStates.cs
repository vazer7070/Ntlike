using System.Globalization;
using System.Text;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>Statut d'une image montée (<c>/Get-MountedImageInfo</c>), d'après l'énumération de l'API DISM.</summary>
public enum MountStatus
{
    /// <summary>Statut absent ou non reconnu.</summary>
    Unknown,

    /// <summary>Montage sain (<c>Ok</c>).</summary>
    Ok,

    /// <summary>Remontage nécessaire (ex. après un redémarrage de l'hôte) : <c>/Remount-Image</c>.</summary>
    NeedsRemount,

    /// <summary>Montage invalide : <c>/Unmount-Image /Discard</c> puis <c>/Cleanup-Mountpoints</c>.</summary>
    Invalid,
}

/// <summary>Interprétation des états affichés par DISM (paquets, capacités, fonctionnalités, montages, Oui/Non).</summary>
public static class DismStates
{
    /// <summary>
    /// État d'un paquet ou d'une capacité : <c>Installed</c>, <c>Not Present</c>, <c>Install Pending</c>,
    /// <c>Uninstall Pending</c>, <c>Staged</c>, <c>Superseded</c>, <c>Partially Installed</c>, <c>Removed</c>
    /// (casse, espaces et tirets ignorés). Valeur inconnue : <see cref="InstallState.Unknown"/>.
    /// </summary>
    public static InstallState ParseInstallState(string? raw) => Compact(raw) switch
    {
        "installed" => InstallState.Installed,
        "notpresent" => InstallState.NotPresent,
        "installpending" or "installationpending" => InstallState.InstallPending,
        "uninstallpending" or "uninstallationpending" => InstallState.UninstallPending,
        "staged" => InstallState.Staged,
        "superseded" => InstallState.Superseded,
        "partiallyinstalled" => InstallState.PartiallyInstalled,
        "removed" or "resolved" => InstallState.Removed,
        _ => InstallState.Unknown,
    };

    /// <summary>
    /// État d'une fonctionnalité : <c>Enabled</c>, <c>Enable Pending</c>, <c>Disabled</c>, <c>Disable Pending</c>,
    /// <c>Disabled with Payload Removed</c>. Valeur inconnue : <see cref="FeatureState.Unknown"/>.
    /// </summary>
    public static FeatureState ParseFeatureState(string? raw) => Compact(raw) switch
    {
        "enabled" => FeatureState.Enabled,
        "enablepending" => FeatureState.EnablePending,
        "disabled" => FeatureState.Disabled,
        "disablepending" => FeatureState.DisablePending,
        "disabledwithpayloadremoved" or "removed" or "payloadremoved" => FeatureState.DisabledWithPayloadRemoved,
        _ => FeatureState.Unknown,
    };

    /// <summary>Statut d'un montage : <c>Ok</c> (ou <c>OK</c>), <c>Needs Remount</c>, <c>Invalid</c>.</summary>
    public static MountStatus ParseMountStatus(string? raw) => Compact(raw) switch
    {
        "ok" => MountStatus.Ok,
        "needsremount" or "remountneeded" or "remount" => MountStatus.NeedsRemount,
        "invalid" => MountStatus.Invalid,
        _ => MountStatus.Unknown,
    };

    /// <summary>Indique si l'état correspond à une opération en attente (l'image a des actions en attente).</summary>
    public static bool IsPending(InstallState state) => state is InstallState.InstallPending or InstallState.UninstallPending;

    /// <summary>Indique si l'état de fonctionnalité correspond à une opération en attente.</summary>
    public static bool IsPending(FeatureState state) => state is FeatureState.EnablePending or FeatureState.DisablePending;

    /// <summary>Oui/Non affiché par DISM (<c>Yes</c>, <c>No</c>, <c>True</c>, <c>False</c>), ou null si absent ou inconnu.</summary>
    public static bool? ParseYesNo(string? raw) => Compact(raw) switch
    {
        "yes" or "true" or "1" => true,
        "no" or "false" or "0" => false,
        _ => null,
    };

    /// <summary>Architecture affichée par DISM (<c>x86</c>, <c>x64</c>, <c>amd64</c>, <c>ARM64</c>...).</summary>
    public static ImageArchitecture ParseArchitecture(string? raw) => Compact(raw) switch
    {
        "x86" or "i386" or "i686" => ImageArchitecture.X86,
        "x64" or "amd64" or "x8664" => ImageArchitecture.Amd64,
        "arm64" or "aarch64" => ImageArchitecture.Arm64,
        _ => ImageArchitecture.Unknown,
    };

    /// <summary>Statut interprété d'une image montée.</summary>
    public static MountStatus GetStatus(this MountedImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return ParseMountStatus(image.Status);
    }

    /// <summary>Action de récupération conseillée pour une image montée (français), ou null si le montage est sain.</summary>
    public static string? GetRecoveryAdvice(this MountedImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.GetStatus() switch
        {
            MountStatus.Ok => null,
            MountStatus.NeedsRemount =>
                $"L'image montée dans « {image.MountDir} » doit être remontée (dism /Remount-Image) avant toute opération.",
            MountStatus.Invalid =>
                $"Le montage « {image.MountDir} » est invalide : démontez-le sans enregistrer (dism /Unmount-Image /Discard) puis exécutez dism /Cleanup-Mountpoints.",
            _ =>
                $"Statut de montage inconnu (« {image.Status} ») pour « {image.MountDir} » : consultez dism /Get-MountedImageInfo.",
        };
    }

    /// <summary>Minuscules, sans espaces, tirets ni soulignés (comparaison tolérante).</summary>
    internal static string Compact(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLower(c, CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }
}
