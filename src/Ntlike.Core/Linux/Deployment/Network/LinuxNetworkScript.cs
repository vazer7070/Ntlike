using System.Globalization;
using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Script iPXE qui démarre une image Linux ; le menu de FOG, un serveur DHCP ou une clé iPXE l'enchaînent.</summary>
public static class LinuxNetworkScript
{
    /// <summary>Nom du script à l'adresse servie.</summary>
    public const string FileName = "boot.ipxe";

    /// <summary>Paramètre du noyau qui donne son nom au poste.</summary>
    public const string NameParameter = "ntlike.name";

    /// <summary>Paramètre du noyau : adresse de FOG, à qui demander le nom du poste.</summary>
    public const string FogParameter = "ntlike.fog";

    /// <param name="title">Nom de l'image.</param>
    /// <param name="url">Adresse servie, sans barre finale.</param>
    /// <param name="entries">Entrées, l'une par défaut.</param>
    /// <param name="shim">Chargeur signé de l'image, pour Secure Boot ; null s'il n'y en a pas.</param>
    /// <param name="options">Choix de <c>deployment.pxe.linux</c>.</param>
    public static string Write(string title, string url, IReadOnlyList<LinuxNetworkEntry> entries, string? shim, LinuxNetworkOptions options)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(options);
        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append('\n');
        var labels = entries.Select((_, i) => "e" + (i + 1).ToString(CultureInfo.InvariantCulture)).ToList();
        var start = labels[Math.Max(0, entries.ToList().FindIndex(e => e.IsDefault))];

        Line("#!ipxe");
        Line("# " + Ascii(title));
        Line("set ntl-url " + url);
        Line("clear ntl-args");
        Line("clear ntl-name");
        Line("set ntl-entry " + start);
        var machines = Machines(options);
        for (var i = 0; i < machines.Count; i++)
        {
            Line($"iseq ${{netX/mac}} {machines[i].Mac} && goto m{i + 1} ||");
        }

        if (options.MenuSeconds is { } seconds)
        {
            Line("menu " + Ascii(title));
            for (var i = 0; i < entries.Count; i++)
            {
                Line($"item {labels[i]} {Ascii(entries[i].Title)}");
            }

            Line($"choose --default {start}{(seconds > 0 ? $" --timeout {(seconds * 1000).ToString(CultureInfo.InvariantCulture)}" : string.Empty)} ntl-entry || exit");
        }

        Line("goto name");
        for (var i = 0; i < machines.Count; i++)
        {
            var machine = machines[i].Machine;
            Line($":m{i + 1}");
            if (!string.IsNullOrWhiteSpace(machine.Name))
            {
                Line("set ntl-name " + machine.Name.Trim());
            }

            if (machine.KernelParameters.Count > 0)
            {
                Line("set ntl-args " + string.Join(' ', machine.KernelParameters));
            }

            if (!string.IsNullOrWhiteSpace(machine.Entry) && entries.ToList().FindIndex(e => Wildcard.IsMatch(e.Title, machine.Entry.Trim())) is >= 0 and var index)
            {
                Line("set ntl-entry " + labels[index]);
            }

            Line("goto name");
        }

        Line(":name");
        Line($"isset ${{ntl-name}} && set ntl-args ${{ntl-args}} {NameParameter}=${{ntl-name}} ||");
        if (options.FogHostName)
        {
            // Posée par l'entrée du menu de FOG.
            Line($"isset ${{ntl-fog}} && set ntl-args ${{ntl-args}} {FogParameter}=${{ntl-fog}} ||");
        }

        Line("goto ${ntl-entry}");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            Line($":{labels[i]}");
            Line("imgfree");
            var names = entry.Initrds.Select((_, n) => "initrd" + n.ToString(CultureInfo.InvariantCulture)).ToList();
            Line(string.Join(' ', [
                $"kernel {LinuxNetworkBoot.Url}/{Escape(entry.Kernel)}", .. names.Select(n => "initrd=" + n), .. entry.Arguments, "${ntl-args}",
                .. entry.Installed.Count > 0 ? ["---", .. entry.Installed] : Array.Empty<string>()]) + " || goto failed");
            for (var n = 0; n < names.Count; n++)
            {
                Line($"initrd --name {names[n]} {LinuxNetworkBoot.Url}/{Escape(entry.Initrds[n])} || goto failed");
            }

            if (shim is not null)
            {
                // Secure Boot : le noyau est signé par la distribution, que seul le chargeur de l'image fait reconnaître.
                Line($"iseq ${{platform}} efi && shim {LinuxNetworkBoot.Url}/{Escape(shim)} ||");
            }

            Line("boot || goto failed");
        }

        Line(":failed");
        Line("echo NTLike : echec du demarrage");
        Line("prompt --timeout 30000 || exit 1");
        Line("exit 1");
        return text.ToString();
    }

    /// <summary>Postes reconnus, avec leur adresse MAC ; le premier compte quand deux ont la même.</summary>
    internal static IReadOnlyList<(LinuxNetworkMachine Machine, string Mac)> Machines(LinuxNetworkOptions options) =>
        [.. options.Machines.Select(m => (Machine: m, Mac: Mac(m.Mac)!)).Where(m => m.Mac is not null).DistinctBy(m => m.Mac)];

    /// <summary>Entrée du menu de FOG : le script servi, puis le menu s'il échoue.</summary>
    public static string FogEntry(string url) =>
        $"set ntl-fog ${{boot-url}}\nchain {url.TrimEnd('/')}/{FileName} || goto MENU\n{Core.Deployment.Fog.FogIpxe.BootOrMenu}\n";

    /// <summary>Adresse MAC comme iPXE l'écrit (<c>52:54:00:77:00:01</c>), ou null.</summary>
    public static string? Mac(string? text)
    {
        var digits = new string((text ?? string.Empty).Where(c => c is not (':' or '-' or '.' or ' ')).ToArray());
        return digits.Length == 12 && digits.All(char.IsAsciiHexDigit) ? string.Join(':', digits.ToLowerInvariant().Chunk(2).Select(c => new string(c))) : null;
    }

    /// <summary>Chemin dans une adresse.</summary>
    internal static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>La console d'iPXE n'affiche pas les accents.</summary>
    internal static string Ascii(string text) => new(text.Normalize(NormalizationForm.FormD).Where(c => c is >= ' ' and <= '~').ToArray());
}
