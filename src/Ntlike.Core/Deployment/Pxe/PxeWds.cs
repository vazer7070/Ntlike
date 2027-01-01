using System.Globalization;
using System.Text;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>iPXE servi par WDS, déduit du preset.</summary>
/// <param name="Options">Choix de <c>deployment.pxe.wds</c>.</param>
/// <param name="Title">Nom de l'entrée du menu qui enchaîne le script.</param>
public sealed record PxeWdsSettings(PxeWdsOptions Options, string Title)
{
    /// <summary>Adresse complète du script iPXE enchaîné ; null s'il est lu sur le serveur TFTP du preset, ou absent.</summary>
    public string? Script { get; init; }

    /// <summary>Script lu sur le serveur TFTP du preset, ou null.</summary>
    public string? ScriptFile { get; init; }

    /// <summary>Vrai si un script est enchaîné.</summary>
    public bool HasScript => Script is not null || ScriptFile is not null;

    /// <summary>Origine des programmes iPXE (dossier, archive ou adresse) ; null = ceux que FOG publie.</summary>
    public string? Source { get; init; }

    /// <summary>Adresse web à publier par IIS ; null si rien ne passe par le web.</summary>
    public string? WebUrl { get; init; }

    /// <summary>Dossier à publier : chemin du serveur, ou relatif au script.</summary>
    public string WebFolder { get; init; } = "web";

    internal static PxeWdsSettings FromPreset(Preset preset, PxeSettings settings)
    {
        var (options, fog) = (preset.Deployment.Pxe.Wds, preset.Deployment.Fog);
        var file = settings.BootFiles.Ipxe;
        var isWeb = file is not null && PxeSettings.IsHttpUrl(file);
        var isAddress = file?.Contains("://", StringComparison.Ordinal) == true;
        var linux = LinuxNetworkSettings.IsRequested(preset) ? LinuxNetworkSettings.FromPreset(preset, string.Empty, p => p) : null;
        return new PxeWdsSettings(options, isWeb || !fog.Enabled ? preset.Name : "FOG")
        {
            Script = isAddress ? file : null,
            ScriptFile = isAddress ? null : file?.Replace('\\', '/').TrimStart('/'),
            Source = Clean(options.BootFiles) ?? (fog.Enabled ? $"tftp://{settings.Server}" : null),
            WebUrl = linux is { Ssh: null } ? linux.Url : isWeb && linux is null ? file![..file!.LastIndexOf('/')] : null,

            // Un jeton ne vaut que sur l'ordinateur de construction.
            WebFolder = Clean(options.WebFolder) ?? (linux is null ? "web" : Clean(linux.Options.Folder) is { } folder && !folder.Contains('{', StringComparison.Ordinal) ? folder : linux.Name),
        };
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>Script du serveur WDS, et script qu'iPXE lit une fois démarré.</summary>
internal static class PxeWds
{
    /// <summary>Architectures de WDS par type de poste. Un poste BIOS s'annonce toujours en x86 ; WDS lui donne parfois le programme x64.</summary>
    private static readonly IReadOnlyDictionary<PxeClientKind, string[]> Architectures = new Dictionary<PxeClientKind, string[]>
    {
        [PxeClientKind.Bios] = ["x86", "x64"],
        [PxeClientKind.UefiX86] = ["x86uefi"],
        [PxeClientKind.UefiX64] = ["x64uefi"],
        [PxeClientKind.UefiArm64] = ["arm64"],
    };

    /// <summary>Script Windows PowerShell 5.1 du serveur WDS.</summary>
    public static string ServerScript(PxeSettings settings, PxeWdsSettings wds)
    {
        var programs = new StringBuilder();
        foreach (var type in PxeClientType.All)
        {
            if (IpxePrograms.Clean(settings.BootFiles.For(type.Kind)) is not { } file)
            {
                continue;
            }

            var next = IpxePrograms.Next(file);
            foreach (var architecture in Architectures[type.Kind])
            {
                programs.Append(CultureInfo.InvariantCulture, $"    @{{ Architecture = '{architecture}'; File = {ScriptText.PsQuote(file)}; Next = {List(next, optional: false)}; Optional = {List(next, optional: true)} }}\n");
            }
        }

        return ScriptText.Crlf(ScriptText.Render("Pxe-WdsBoot.ps1", new Dictionary<string, string>
        {
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["IIS"] = ScriptText.PsBool(wds.Options.Iis && wds.WebUrl is not null),
            ["WEBURL"] = ScriptText.PsQuote(wds.WebUrl),
            ["WEBFOLDER"] = IsRooted(wds.WebFolder) ? ScriptText.PsQuote(wds.WebFolder) : $"(Join-Path $PSScriptRoot {ScriptText.PsQuote(wds.WebFolder)})",
            ["PROGRAMS"] = programs.ToString().TrimEnd('\n'),
        }));

        static string List(IReadOnlyList<IpxeFile> files, bool optional) => "@(" + string.Join(", ", files.Where(f => f.IsOptional == optional).Select(f => ScriptText.PsQuote(f.Path))) + ")";
    }

    /// <summary>
    /// Script qu'iPXE lit à côté de lui (UEFI) ou à la racine du serveur (iPXE de FOG en BIOS) : il enchaîne le script du preset au lieu de
    /// redemander à WDS le programme qui l'a démarré.
    /// </summary>
    public static string Autoexec(PxeSettings settings, PxeWdsSettings wds)
    {
        var options = wds.Options;
        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append('\n');
        var start = options.DefaultEntry switch { PxeWdsEntry.Windows => "windows", PxeWdsEntry.Disk => "disk", _ => wds.HasScript ? "script" : "windows" };

        Line("#!ipxe");
        Line("# " + LinuxNetworkScript.Ascii(ScriptText.GeneratedHeader()));
        if (wds.HasScript)
        {
            Line("set ntl-script " + (wds.Script ?? $"tftp://{settings.ServerText}/{wds.ScriptFile}"));
        }

        // Le script du serveur remplace ces quatre programmes par ceux que WDS donnait. En UEFI, wdsmgfw.efi redemanderait le sien à WDS, qui
        // rendrait iPXE ; WDS lui-même donne ensuite bootmgfw.efi.
        Line(@"set ntl-wds-bios Boot\x64\pxeboot.n12");
        Line(@"set ntl-wds-i386 Boot\x86\bootmgfw.efi");
        Line(@"set ntl-wds-x86_64 Boot\x64\bootmgfw.efi");
        Line(@"set ntl-wds-arm64 Boot\arm64\bootmgfw.efi");

        // « dhcp » seul attend aussi IPv6 depuis iPXE 2, et s'en contente.
        Line("ifconf -c dhcp netX || ifconf -c dhcp || goto failed");
        Line("set ntl-wds ${next-server}");
        Line("isset ${proxydhcp/next-server} && set ntl-wds ${proxydhcp/next-server} ||");
        Line("isset ${pxebs/next-server} && set ntl-wds ${pxebs/next-server} ||");
        Line("iseq ${platform} pcbios && set ntl-arch bios || set ntl-arch ${buildarch}");
        Line("set ntl-entry " + start);
        Line(":menu");
        if (options.MenuSeconds is { } seconds)
        {
            Line("menu NTLike");
            if (wds.HasScript)
            {
                Line("item script " + LinuxNetworkScript.Ascii(wds.Title));
            }

            if (options.WindowsEntry || start == "windows")
            {
                Line("item windows Windows (WDS)");
            }

            if (options.DiskEntry || start == "disk")
            {
                Line("item disk Disque local");
            }

            Line($"choose --default {start}{(seconds > 0 ? $" --timeout {(seconds * 1000).ToString(CultureInfo.InvariantCulture)}" : string.Empty)} ntl-entry || goto disk");
        }

        Line("goto ${ntl-entry}");
        if (wds.HasScript)
        {
            Line(":script");
            if (wds.ScriptFile is not null)
            {
                Line("set next-server " + settings.ServerText);
            }

            Line("chain ${ntl-script} || goto failed");
            Line("exit");
        }

        Line(":windows");
        Line("isset ${ntl-wds-${ntl-arch}} || goto failed");
        Line("set ntl-program ${ntl-wds-${ntl-arch}}");

        // Le programme de WDS lit le serveur et le fichier dans les réponses DHCP qu'iPXE lui rend.
        Line("set netX/next-server ${ntl-wds}");
        Line("set netX/filename ${ntl-program}");
        foreach (var scope in new[] { "proxydhcp", "pxebs" })
        {
            Line($"isset ${{{scope}/next-server}} && set {scope}/filename ${{ntl-program}} ||");
        }

        Line("chain tftp://${ntl-wds}/${ntl-program} || goto failed");
        Line("exit");
        Line(":disk");
        Line("exit");
        Line(":failed");
        Line("echo NTLike : echec du demarrage");
        Line(options.MenuSeconds is null ? "prompt --timeout 30000 || exit 1" : "prompt --timeout 30000 && goto menu || exit 1");
        Line("exit 1");
        return text.ToString();
    }

    private static bool IsRooted(string path) => path.StartsWith('\\') || path.StartsWith('/') || path is [_, ':', ..] || path.StartsWith('%');
}
