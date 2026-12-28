using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>
/// Script <c>report.sh</c> du snapin FOG d'une image Linux : le même rapport que sous Windows, fait à la demande de FOG d'après
/// <c>/etc/ntlike-build</c>, <c>/var/log/ntlike/results.json</c> et le noyau. Il ne contient aucun secret.
/// </summary>
internal static class LinuxReportScript
{
    public static string Generate(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var domain = preset.Linux?.Domain is { Enabled: true } options ? options : null;
        var name = preset.Linux?.Identity?.HostName?.Trim() ?? string.Empty;
        var fog = preset.Deployment.Fog;
        return LinuxShell.Template("report.sh")
            .Replace("@@PRESET@@", preset.Name.ReplaceLineEndings(" "), StringComparison.Ordinal)
            .Replace("@@PRESET_VALUE@@", LinuxShell.Quote(preset.Name.ReplaceLineEndings(" ")), StringComparison.Ordinal)

            // Un modèle ({SERIAL:n}) donne un nom à chaque ordinateur : seul un nom fixe se compare.
            .Replace("@@NAME@@", LinuxShell.Quote(name.Contains('{', StringComparison.Ordinal) ? string.Empty : name), StringComparison.Ordinal)
            .Replace("@@DOMAIN@@", LinuxShell.Quote(domain?.Domain.Trim()), StringComparison.Ordinal)
            .Replace("@@UNIT@@", LinuxShell.Quote(domain?.OrganizationalUnit?.Trim()), StringComparison.Ordinal)
            .Replace("@@FOG@@", fog is { Enabled: true, InstallClient: true } ? "1" : "0", StringComparison.Ordinal);
    }
}
