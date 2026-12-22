using System.Text;
using Ntlike.Core.Utilities;

namespace Ntlike.Platform.Windows;

/// <summary>Origine du dism.exe retenu.</summary>
public enum DismSource
{
    /// <summary><c>%SystemRoot%\System32\dism.exe</c> (ou <c>Sysnative</c> pour un processus 32 bits sur Windows 64 bits).</summary>
    System,

    /// <summary>dism.exe des « Deployment Tools » de l'ADK, plus récent que celui du système.</summary>
    Adk,

    /// <summary>Nom seul (<c>dism.exe</c>), résolu par le PATH : hôte inconnu ou hors Windows.</summary>
    SearchPath,
}

/// <summary>
/// Outils Windows retenus pour la construction (instantané) : dism.exe, reg.exe, Windows PowerShell 5.1, djoin.exe,
/// expand.exe, icacls.exe, oscdimg.exe et module WinPE de l'ADK. Produit par <see cref="Resolve"/>, sans effet de bord, à
/// partir d'un <see cref="ToolProbe"/>.
/// </summary>
public sealed record WindowsToolSet
{
    /// <summary>dism.exe à utiliser.</summary>
    public required string DismPath { get; init; }

    /// <summary>Origine de <see cref="DismPath"/>.</summary>
    public DismSource DismSource { get; init; }

    /// <summary>Version de fichier du dism.exe retenu, si elle est connue.</summary>
    public Version? DismVersion { get; init; }

    /// <summary>dism.exe du système s'il existe.</summary>
    public string? SystemDismPath { get; init; }

    /// <summary>Version de fichier de <see cref="SystemDismPath"/>, si elle est connue.</summary>
    public Version? SystemDismVersion { get; init; }

    /// <summary>reg.exe du système (nom seul si le dossier système est inconnu).</summary>
    public required string RegPath { get; init; }

    /// <summary>Windows PowerShell 5.1 (nom seul si le dossier système est inconnu).</summary>
    public required string PowerShellPath { get; init; }

    /// <summary>djoin.exe du système (nom seul si le dossier système est inconnu).</summary>
    public string DjoinPath { get; init; } = "djoin.exe";

    /// <summary>expand.exe du système (nom seul si le dossier système est inconnu).</summary>
    public string ExpandPath { get; init; } = "expand.exe";

    /// <summary>icacls.exe du système (nom seul si le dossier système est inconnu).</summary>
    public string IcaclsPath { get; init; } = "icacls.exe";

    /// <summary>takeown.exe du système (nom seul si le dossier système est inconnu).</summary>
    public string TakeownPath { get; init; } = "takeown.exe";

    /// <summary>cmd.exe du système (nom seul si le dossier système est inconnu).</summary>
    public string CommandProcessorPath { get; init; } = "cmd.exe";

    /// <summary>oscdimg.exe de l'ADK ou null (repli IMAPI2).</summary>
    public string? OscdimgPath { get; init; }

    /// <summary>Dossier « Windows Preinstallation Environment » de l'ADK ou null.</summary>
    public string? WinPEAddonPath { get; init; }

    /// <summary>État de l'ADK.</summary>
    public required AdkInfo Adk { get; init; }

    /// <summary>Vrai si le dism.exe de l'ADK est retenu.</summary>
    public bool UsesAdkDism => DismSource == DismSource.Adk;

    /// <summary>
    /// Dossier des outils système : <c>%SystemRoot%\System32</c>, ou <c>%SystemRoot%\Sysnative</c> pour un processus
    /// 32 bits sur un Windows 64 bits (pour atteindre les outils natifs) ; null si <c>%SystemRoot%</c> est inconnu.
    /// </summary>
    public static string? SystemToolsDirectory(ToolProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (string.IsNullOrWhiteSpace(probe.SystemRoot))
        {
            return null;
        }

        return WinPath.Combine(WinPath.Normalize(probe.SystemRoot.Trim()), probe.IsWow64Process ? "Sysnative" : "System32");
    }

    /// <summary>
    /// Résout les outils. dism.exe : celui de l'ADK (architecture de l'hôte) n'est retenu que si sa version de fichier
    /// est strictement plus récente que celle du système, ou si le système n'en a pas ; à versions inconnues, le dism.exe
    /// du système l'emporte. reg.exe, powershell.exe, djoin.exe, expand.exe et icacls.exe viennent toujours du dossier
    /// système : un outil homonyme du PATH (Cygwin, Git…) ne peut pas les remplacer.
    /// </summary>
    public static WindowsToolSet Resolve(ToolProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var adk = AdkLocator.Locate(probe);
        var systemDirectory = SystemToolsDirectory(probe);

        string? systemDism = null;
        Version? systemDismVersion = null;
        if (systemDirectory is not null)
        {
            var candidate = WinPath.Combine(systemDirectory, "dism.exe");
            if (probe.FileExists(candidate))
            {
                systemDism = candidate;
                systemDismVersion = probe.GetFileVersion(candidate);
            }
        }

        string dismPath;
        DismSource dismSource;
        Version? dismVersion;
        if (adk.DismPath is not null && PreferAdkDism(adk.DismVersion, systemDism is not null, systemDismVersion))
        {
            dismPath = adk.DismPath;
            dismSource = DismSource.Adk;
            dismVersion = adk.DismVersion;
        }
        else if (systemDism is not null)
        {
            dismPath = systemDism;
            dismSource = DismSource.System;
            dismVersion = systemDismVersion;
        }
        else
        {
            dismPath = "dism.exe";
            dismSource = DismSource.SearchPath;
            dismVersion = null;
        }

        return new WindowsToolSet
        {
            DismPath = dismPath,
            DismSource = dismSource,
            DismVersion = dismVersion,
            SystemDismPath = systemDism,
            SystemDismVersion = systemDismVersion,
            RegPath = SystemTool(probe, systemDirectory, "reg.exe"),
            PowerShellPath = SystemTool(probe, systemDirectory, @"WindowsPowerShell\v1.0\powershell.exe", "powershell.exe"),
            DjoinPath = SystemTool(probe, systemDirectory, "djoin.exe"),
            ExpandPath = SystemTool(probe, systemDirectory, "expand.exe"),
            IcaclsPath = SystemTool(probe, systemDirectory, "icacls.exe"),
            TakeownPath = SystemTool(probe, systemDirectory, "takeown.exe"),
            CommandProcessorPath = SystemTool(probe, systemDirectory, "cmd.exe"),
            OscdimgPath = adk.OscdimgPath,
            WinPEAddonPath = adk.WinPEAddonPath,
            Adk = adk,
        };
    }

    /// <summary>
    /// Règle de choix du dism.exe de l'ADK : sans dism.exe système, l'ADK l'emporte ; sinon il faut que les deux versions
    /// soient connues et que celle de l'ADK soit strictement supérieure.
    /// </summary>
    public static bool PreferAdkDism(Version? adkVersion, bool systemDismExists, Version? systemVersion)
    {
        if (!systemDismExists)
        {
            return true;
        }

        return adkVersion is not null && systemVersion is not null && adkVersion > systemVersion;
    }

    /// <summary>Résumé en français (outil par ligne) pour l'interface et le diagnostic.</summary>
    public string Describe()
    {
        var builder = new StringBuilder();
        builder.Append("DISM : ").Append(DismPath);
        if (DismVersion is not null)
        {
            builder.Append(" (").Append(DismVersion).Append(')');
        }

        builder.Append(DismSource switch
        {
            DismSource.Adk => SystemDismVersion is null
                ? " ; ADK"
                : $" ; ADK, plus récent que celui du système ({SystemDismVersion})",
            DismSource.System => " ; système",
            _ => " ; recherché dans le PATH",
        }).AppendLine();
        builder.Append("reg.exe : ").Append(RegPath).AppendLine();
        builder.Append("Windows PowerShell : ").Append(PowerShellPath).AppendLine();
        builder.Append("oscdimg : ").Append(OscdimgPath ?? "absent (l'ISO sera créé avec IMAPI2)").AppendLine();
        builder.Append(Adk.Describe());
        return builder.ToString();
    }

    private static string SystemTool(ToolProbe probe, string? systemDirectory, string relativePath, string? fallbackName = null)
    {
        var name = fallbackName ?? relativePath;
        if (systemDirectory is null)
        {
            return name;
        }

        var candidate = WinPath.Combine(systemDirectory, relativePath);
        return probe.FileExists(candidate) ? candidate : name;
    }
}
