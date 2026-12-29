using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>
/// Script <c>report.sh</c> du snapin FOG d'une image Linux : le même rapport que sous Windows, fait à la demande de FOG d'après
/// <c>/etc/ntlike-build</c>, les <c>results.json</c> de l'installation et du premier démarrage, et le noyau. Il ne contient aucun secret.
/// </summary>
internal static class LinuxReportScript
{
    public static string Generate(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var domain = preset.Linux?.Domain is { Enabled: true } options ? options : null;
        var name = preset.Linux?.Identity?.HostName?.Trim() ?? string.Empty;
        return LinuxShell.Template("report.sh")
            .Replace("@@PRESET@@", preset.Name.ReplaceLineEndings(" "), StringComparison.Ordinal)
            .Replace("@@PRESET_VALUE@@", LinuxShell.Quote(preset.Name.ReplaceLineEndings(" ")), StringComparison.Ordinal)

            // Un modèle ({SERIAL:n}) donne un nom à chaque ordinateur : seul un nom fixe se compare.
            .Replace("@@NAME@@", LinuxShell.Quote(name.Contains('{', StringComparison.Ordinal) ? string.Empty : name), StringComparison.Ordinal)
            .Replace("@@DOMAIN@@", LinuxShell.Quote(domain?.Domain.Trim()), StringComparison.Ordinal)
            .Replace("@@UNIT@@", LinuxShell.Quote(domain?.OrganizationalUnit?.Trim()), StringComparison.Ordinal)
            .Replace("@@IGNORED@@", string.Join(' ', (preset.PostSetup.Report.IgnoredDevices ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => LinuxShell.Quote(Pattern(p.Trim())))), StringComparison.Ordinal);
    }

    /// <summary>Motif de bash : seuls <c>*</c> et <c>?</c> y gardent un sens.</summary>
    private static string Pattern(string text) => string.Concat(text.ReplaceLineEndings(" ").Select(c => char.IsLetterOrDigit(c) || c is '*' or '?' ? c.ToString() : @"\" + c));
}
